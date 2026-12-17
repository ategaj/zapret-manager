using System.Text;

namespace ZapretManager.Core;

public sealed record UiProgress(string Text, double? Percent = null);

public sealed class Overview
{
    public ServiceStatus Service { get; init; } = null!;
    public DnsStatusInfo Dns { get; init; } = null!;
    public bool EngineReady { get; init; }
    public string InstalledEngineVersion { get; init; } = "";
    public string SourceEngineVersion { get; init; } = "";
    public string? StateStrategy { get; init; }
    public bool HasWorkingStrategy { get; init; }
    public string? LastTestSummary { get; init; }

    public bool IsEnabled => Service.IsRunning && Dns.Applied && Dns.YoutubeResolvesCorrectly;
    public string? CurrentStrategy => Service.StrategyName ?? StateStrategy;
}

public sealed class EnableResult
{
    public bool Success { get; init; }
    public bool Cancelled { get; init; }
    public string Message { get; init; } = "";
    public string? Strategy { get; init; }
    public int Passed { get; init; }
    public int Total { get; init; }
    public bool UsedAutoTest { get; init; }
}

public sealed class AppController
{
    // ---------- Overview ----------

    public Overview GetOverview()
    {
        var state = StateStore.Load();
        return new Overview
        {
            Service = ServiceManager.GetStatus(),
            Dns = DnsManager.GetStatus(),
            EngineReady = EngineManager.IsReady,
            InstalledEngineVersion = EngineManager.InstalledEngineVersion,
            SourceEngineVersion = EngineManager.SourceEngineVersion,
            StateStrategy = state.Strategy,
            HasWorkingStrategy = state.HasWorkingStrategy,
            LastTestSummary = state.LastTestSummary,
        };
    }

    // ---------- Diagnostics ----------

    public async Task<List<DiagResult>> RunDiagnosticsAsync(Action<DiagResult>? onResult = null, CancellationToken ct = default)
    {
        var tasks = Diagnostics.FullTargets.Select(async t =>
        {
            var r = await Diagnostics.CheckAsync(t, ct).ConfigureAwait(false);
            onResult?.Invoke(r);
            return r;
        }).ToList();

        var all = await Task.WhenAll(tasks).ConfigureAwait(false);
        return all.ToList();
    }

    // ---------- Enable / disable ----------

    public Task<EnableResult> EnableAsync(
        IProgress<UiProgress>? status = null,
        IProgress<StrategyTestProgress>? testProgress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() => EnableCore(status, testProgress, ct), ct);
    }

    private EnableResult EnableCore(
        IProgress<UiProgress>? status,
        IProgress<StrategyTestProgress>? testProgress,
        CancellationToken ct)
    {
        var state = StateStore.Load();

        status?.Report(new UiProgress("Готовим движок zapret…"));
        EngineManager.EnsureEngine();
        ct.ThrowIfCancellationRequested();

        status?.Report(new UiProgress("Настраиваем шифрованный DNS…"));
        DnsManager.ApplyDoH(state);
        if (!DnsManager.VerifyYoutubeResolution(out _, out var dnsErr))
            throw new InvalidOperationException("Не удалось переключить DNS: " + dnsErr);
        ct.ThrowIfCancellationRequested();

        var svc = ServiceManager.GetStatus();
        string? strategy = ResolveStateStrategy(state);

        bool alreadyGood = svc.IsRunning && svc.PointsToOurEngine && svc.AutoStart && strategy != null &&
                           string.Equals(svc.StrategyName, strategy, StringComparison.OrdinalIgnoreCase) &&
                           state.HasWorkingStrategy;

        bool usedAutoTest = false;

        if (!alreadyGood)
        {
            bool started = false;

            if (strategy != null && state.HasWorkingStrategy)
            {
                status?.Report(new UiProgress($"Запускаем обход: {strategy}…"));
                try
                {
                    ServiceManager.ReinstallAndStart(strategy);
                    if (VerifyCritical(ct))
                    {
                        started = true;
                        Logger.Info($"Сохранённая стратегия «{strategy}» работает.");
                    }
                    else
                    {
                        Logger.Warn("Сохранённая стратегия не прошла проверку — запускаем автоподбор.");
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    Logger.Warn("Не удалось запустить сохранённую стратегию: " + ex.Message);
                }
            }

            if (!started)
            {
                var outcome = RunAutoTestCore(status, testProgress, ct, enginePrepared: true);
                usedAutoTest = true;
                if (outcome.Cancelled)
                {
                    return new EnableResult { Cancelled = true, Message = "Операция отменена." };
                }

                if (outcome.Best == null)
                {
                    string fallback = strategy ?? "general";
                    status?.Report(new UiProgress($"Рабочая стратегия не найдена, запускаем «{fallback}»…"));
                    try
                    {
                        if (EngineManager.IsStrategyFile(AppPaths.EngineDir, fallback))
                            ServiceManager.ReinstallAndStart(fallback);
                    }
                    catch (Exception ex)
                    {
                        Logger.Error("Не удалось запустить запасную стратегию: " + ex.Message);
                    }
                }
            }
        }

        status?.Report(new UiProgress("Проверяем доступ к сервисам…"));
        var diag = Diagnostics.RunFullAsync(ct).GetAwaiter().GetResult();
        bool ok = Diagnostics.AllCriticalPass(diag);
        int passed = diag.Count(r => r.Success);

        var after = ServiceManager.GetStatus();
        state = StateStore.Load();
        state.Strategy = after.StrategyName ?? state.Strategy;
        state.HasWorkingStrategy = ok;
        state.DnsEnabled = true;
        StateStore.Save(state);

        bool serviceOk = after.IsRunning && after.AutoStart;
        bool dnsOk = DnsManager.VerifyYoutubeResolution(out _, out _);
        bool success = serviceOk && dnsOk && ok;

        string message;
        if (ok && serviceOk)
            message = $"Доступ включён. Стратегия «{state.Strategy}»: {passed} из {diag.Length} проверок пройдено.";
        else if (serviceOk)
            message = $"Обход запущен, но ключевые проверки не пройдены ({passed} из {diag.Length}). Откройте «Стратегии» и попробуйте подобрать заново.";
        else
            message = "Не удалось запустить обход. Подробности — в журнале.";

        Logger.Info(message);
        return new EnableResult
        {
            Success = success,
            Message = message,
            Strategy = state.Strategy,
            Passed = passed,
            Total = diag.Length,
            UsedAutoTest = usedAutoTest,
        };
    }

    public Task<string> DisableAsync(IProgress<UiProgress>? status = null)
    {
        return Task.Run(() =>
        {
            var state = StateStore.Load();
            status?.Report(new UiProgress("Останавливаем обход…"));
            ServiceManager.StopAndKill();
            ServiceManager.DisableAutoStart();

            status?.Report(new UiProgress("Возвращаем настройки DNS…"));
            DnsManager.RestoreOriginal(state);

            state = StateStore.Load();
            state.DnsEnabled = false;
            state.DnsBackupCaptured = false;
            state.DnsBackup.Clear();
            StateStore.Save(state);

            const string msg = "Обход выключен, настройки DNS возвращены к исходным.";
            Logger.Info(msg);
            return msg;
        });
    }

    // ---------- Strategies ----------

    public Task<AutoTestOutcome> AutoTestAsync(
        IProgress<UiProgress>? status = null,
        IProgress<StrategyTestProgress>? testProgress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() => RunAutoTestCore(status, testProgress, ct), ct);
    }

    private AutoTestOutcome RunAutoTestCore(
        IProgress<UiProgress>? status,
        IProgress<StrategyTestProgress>? testProgress,
        CancellationToken ct,
        bool enginePrepared = false)
    {
        var state = StateStore.Load();

        if (!enginePrepared)
        {
            status?.Report(new UiProgress("Готовим движок zapret…"));
            EngineManager.EnsureEngine();
        }

        status?.Report(new UiProgress("Проверяем шифрованный DNS…"));
        DnsManager.ApplyDoH(state);
        if (!DnsManager.VerifyYoutubeResolution(out _, out var dnsErr))
            throw new InvalidOperationException("DNS не работает: " + dnsErr);
        ct.ThrowIfCancellationRequested();

        var svc = ServiceManager.GetStatus();
        string? previousStrategy = svc.StrategyName ?? ResolveStateStrategy(state);
        if (previousStrategy != null && !EngineManager.IsStrategyFile(AppPaths.EngineDir, previousStrategy))
            previousStrategy = null;

        status?.Report(new UiProgress("Останавливаем обход на время проверки…"));
        ServiceManager.StopAndKill();

        AutoTestOutcome outcome;
        try
        {
            Logger.Info("Запуск автотеста стратегий…");
            outcome = StrategyTester.RunAsync(testProgress, ct).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Logger.Error("Автотест завершился с ошибкой: " + ex.Message);
            RestorePrevious(previousStrategy);
            throw;
        }

        if (outcome.Cancelled)
        {
            Logger.Info("Автотест отменён пользователем.");
            status?.Report(new UiProgress("Возвращаем прежнюю стратегию…"));
            RestorePrevious(previousStrategy);
            return outcome;
        }

        if (outcome.Best == null)
        {
            Logger.Warn("Автотест: ни одна стратегия не прошла проверку.");
            status?.Report(new UiProgress("Рабочая стратегия не найдена, возвращаем прежнюю…"));
            RestorePrevious(previousStrategy);
            return outcome;
        }

        string bestName = outcome.Best.Name;
        status?.Report(new UiProgress($"Применяем лучшую стратегию: {bestName}…"));
        ServiceManager.ReinstallAndStart(bestName);

        state = StateStore.Load();
        state.Strategy = bestName;
        state.HasWorkingStrategy = outcome.Best.CriticalPassed;
        state.LastTestSummary = $"{bestName}: {outcome.Best.Passed}/{outcome.Best.Total}";
        state.LastTestUtc = DateTime.UtcNow;
        state.DnsEnabled = true;
        StateStore.Save(state);

        Logger.Info($"Автотест завершён. Лучшая стратегия: «{bestName}» ({outcome.Best.Passed}/{outcome.Best.Total}).");
        return outcome;
    }

    private void RestorePrevious(string? previousStrategy)
    {
        if (previousStrategy == null) return;
        try
        {
            if (EngineManager.IsStrategyFile(AppPaths.EngineDir, previousStrategy))
            {
                Logger.Info($"Возвращаем стратегию «{previousStrategy}»…");
                ServiceManager.ReinstallAndStart(previousStrategy);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Не удалось вернуть прежнюю стратегию: " + ex.Message);
        }
    }

    public Task<EnableResult> ApplyStrategyAsync(
        string strategyName,
        IProgress<UiProgress>? status = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            strategyName = EngineManager.NormalizeStrategyName(strategyName);
            var state = StateStore.Load();

            status?.Report(new UiProgress("Готовим движок zapret…"));
            EngineManager.EnsureEngine();
            ct.ThrowIfCancellationRequested();

            status?.Report(new UiProgress("Настраиваем шифрованный DNS…"));
            DnsManager.ApplyDoH(state);
            ct.ThrowIfCancellationRequested();

            status?.Report(new UiProgress($"Применяем стратегию «{strategyName}»…"));
            ServiceManager.ReinstallAndStart(strategyName);

            status?.Report(new UiProgress("Проверяем доступ к сервисам…"));
            var diag = Diagnostics.RunFullAsync(ct).GetAwaiter().GetResult();
            bool ok = Diagnostics.AllCriticalPass(diag);
            int passed = diag.Count(r => r.Success);

            state = StateStore.Load();
            state.Strategy = strategyName;
            state.HasWorkingStrategy = ok;
            state.DnsEnabled = true;
            state.LastTestSummary = $"{strategyName}: {passed}/{diag.Length}";
            state.LastTestUtc = DateTime.UtcNow;
            StateStore.Save(state);

            string msg = ok
                ? $"Стратегия «{strategyName}» применена: {passed} из {diag.Length} проверок пройдено."
                : $"Стратегия «{strategyName}» запущена, но ключевые проверки не пройдены ({passed} из {diag.Length}). Попробуйте «Подобрать автоматически».";
            Logger.Info(msg);

            return new EnableResult
            {
                Success = ok,
                Message = msg,
                Strategy = strategyName,
                Passed = passed,
                Total = diag.Length,
            };
        }, ct);
    }

    // ---------- User domains ----------

    public string GetUserDomains()
    {
        try
        {
            EngineManager.EnsureEngine();
            if (File.Exists(AppPaths.UserDomainsPath))
                return File.ReadAllText(AppPaths.UserDomainsPath, Encoding.UTF8).Trim();
        }
        catch (Exception ex)
        {
            Logger.Warn("Не удалось прочитать список доменов: " + ex.Message);
        }

        return "# Never leave this file empty" + Environment.NewLine + "domain.example.abc";
    }

    public async Task<EnableResult> SaveUserDomainsAsync(
        string text,
        IProgress<UiProgress>? status = null,
        CancellationToken ct = default)
    {
        EngineManager.EnsureEngine();

        var lines = (text ?? "").Replace("\r", "").Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();
        if (lines.Count == 0)
            lines = new List<string> { "# Never leave this file empty", "domain.example.abc" };

        File.WriteAllLines(AppPaths.UserDomainsPath, lines, new UTF8Encoding(false));
        Logger.Info($"Список дополнительных доменов сохранён ({lines.Count} строк).");

        var svc = ServiceManager.GetStatus();
        string? strategy = svc.StrategyName ?? ResolveStateStrategy(StateStore.Load());
        if (svc.IsRunning && strategy != null && EngineManager.IsStrategyFile(AppPaths.EngineDir, strategy))
        {
            return await ApplyStrategyAsync(strategy, status, ct).ConfigureAwait(false);
        }

        return new EnableResult
        {
            Success = true,
            Message = "Список доменов сохранён. Он применится при следующем включении обхода.",
        };
    }

    // ---------- Maintenance ----------

    public Task<string> UninstallAsync(IProgress<UiProgress>? status = null)
    {
        return Task.Run(() =>
        {
            status?.Report(new UiProgress("Останавливаем и удаляем службу…"));
            ServiceManager.StopAndKill();
            ServiceManager.DeleteService();

            status?.Report(new UiProgress("Возвращаем настройки DNS…"));
            var state = StateStore.Load();
            DnsManager.RestoreOriginal(state);

            state = StateStore.Load();
            state.DnsEnabled = false;
            state.DnsBackupCaptured = false;
            state.DnsBackup.Clear();
            state.HasWorkingStrategy = false;
            StateStore.Save(state);

            status?.Report(new UiProgress("Удаляем файлы движка…"));
            // The WinDivert driver keeps its .sys file locked until the driver is stopped.
            ServiceManager.StopWinDivert();
            try
            {
                if (Directory.Exists(AppPaths.EngineDir))
                    Directory.Delete(AppPaths.EngineDir, recursive: true);
            }
            catch (Exception ex)
            {
                Logger.Warn("Не удалось удалить часть файлов движка (они будут перезаписаны при следующем включении): " + ex.Message);
            }

            // The unpacked copy of the embedded engine is only a cache: it will be created again on demand.
            try
            {
                if (Directory.Exists(EngineBundle.BundleRoot))
                    Directory.Delete(EngineBundle.BundleRoot, recursive: true);
            }
            catch (Exception ex)
            {
                Logger.Warn("Не удалось удалить кэш встроенного движка: " + ex.Message);
            }

            const string msg = "Служба «zapret» удалена, настройки DNS восстановлены.";
            Logger.Info(msg);
            return msg;
        });
    }

    // ---------- Helpers ----------

    private static string? ResolveStateStrategy(AppState state)
    {
        if (string.IsNullOrWhiteSpace(state.Strategy)) return null;
        string name = EngineManager.NormalizeStrategyName(state.Strategy);
        return EngineManager.IsStrategyFile(AppPaths.EngineDir, name) ? name : null;
    }

    private static bool VerifyCritical(CancellationToken ct = default)
    {
        var diag = Diagnostics.RunFullAsync(ct).GetAwaiter().GetResult();
        return Diagnostics.AllCriticalPass(diag);
    }
}
