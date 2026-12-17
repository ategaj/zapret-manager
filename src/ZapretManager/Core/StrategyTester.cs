using System.Diagnostics;
using System.Text;

namespace ZapretManager.Core;

public sealed class StrategyTestResult
{
    public string Name { get; init; } = "";
    public int Passed { get; init; }
    public int Total { get; init; }
    public int WeightedScore { get; init; }
    public int MaxWeightedScore { get; init; }
    public bool CriticalPassed { get; init; }
    public double AvgMs { get; init; }
    public string? StartError { get; init; }
    public List<string> FailedTargets { get; init; } = new();
    public List<DiagResult> Details { get; init; } = new();
}

public sealed record StrategyTestProgress(int Index, int Total, string StrategyName, StrategyTestResult? Result = null);

public sealed class AutoTestOutcome
{
    public List<StrategyTestResult> Results { get; } = new();
    public StrategyTestResult? Best { get; set; }
    public bool Cancelled { get; set; }
    public string? ReportPath { get; set; }
}

public static class StrategyTester
{
    public static async Task<AutoTestOutcome> RunAsync(
        IProgress<StrategyTestProgress>? progress,
        CancellationToken ct,
        IReadOnlyList<string>? onlyStrategies = null)
    {
        var outcome = new AutoTestOutcome();
        var candidates = onlyStrategies?.ToList() ?? EngineManager.ListStrategies();
        if (candidates.Count == 0)
            throw new InvalidOperationException("Не найдено ни одной стратегии (.bat) в папке движка.");

        ServiceManager.KillWinwsProcesses();
        ServiceManager.WaitUntil(() => ServiceManager.CountWinwsProcesses() == 0, 4000);

        try
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string name = candidates[i];
                progress?.Report(new StrategyTestProgress(i + 1, candidates.Count, name));

                StrategyTestResult result = await TestStrategyAsync(name, ct).ConfigureAwait(false);
                outcome.Results.Add(result);

                string details = result.StartError != null
                    ? $"не запустилась: {result.StartError}"
                    : $"{result.Passed}/{result.Total}, вес {result.WeightedScore}/{result.MaxWeightedScore}, " +
                      $"{(result.CriticalPassed ? "ключевые OK" : "ключевые FAIL")}, ср. {result.AvgMs:F0} мс";
                Logger.Info($"  [{i + 1}/{candidates.Count}] {name}: {details}");

                progress?.Report(new StrategyTestProgress(i + 1, candidates.Count, name, result));
            }
        }
        catch (OperationCanceledException)
        {
            outcome.Cancelled = true;
        }
        finally
        {
            ServiceManager.KillWinwsProcesses();
        }

        outcome.Best = PickBest(outcome.Results);
        try
        {
            outcome.ReportPath = WriteReport(outcome);
        }
        catch (Exception ex)
        {
            Logger.Warn("Не удалось сохранить отчёт автотеста: " + ex.Message);
        }

        return outcome;
    }

    private static StrategyTestResult? PickBest(List<StrategyTestResult> results)
    {
        StrategyTestResult? best = null;
        foreach (var r in results)
        {
            if (r.Passed <= 0) continue;
            if (best == null || IsBetter(r, best)) best = r;
        }

        if (best != null && !best.CriticalPassed)
        {
            // A strategy that fails YouTube/Discord core checks is not considered a success.
            bool anyCritical = results.Any(r => r.CriticalPassed);
            if (anyCritical) return results.First(r => r.CriticalPassed);
        }

        return best;
    }

    private static bool IsBetter(StrategyTestResult a, StrategyTestResult b)
    {
        if (a.CriticalPassed != b.CriticalPassed) return a.CriticalPassed;
        if (a.WeightedScore != b.WeightedScore) return a.WeightedScore > b.WeightedScore;
        if (a.Passed != b.Passed) return a.Passed > b.Passed;
        return a.AvgMs < b.AvgMs;
    }

    private static async Task<StrategyTestResult> TestStrategyAsync(string name, CancellationToken ct)
    {
        var result = await RunStrategyOnceAsync(name, ct).ConfigureAwait(false);
        if (result.StartError != null && !ct.IsCancellationRequested)
        {
            // winws2 can occasionally fail to initialize on the first try (e.g. 0xC0000142) right after
            // the previous instance was killed, so give a flaky strategy one more chance.
            Logger.Warn($"Стратегия «{name}» не запустилась с первого раза ({result.StartError}) — повторяем…");
            await Task.Delay(700, ct).ConfigureAwait(false);
            result = await RunStrategyOnceAsync(name, ct).ConfigureAwait(false);
        }

        return result;
    }

    private static async Task<StrategyTestResult> RunStrategyOnceAsync(string name, CancellationToken ct)
    {
        string exe = AppPaths.EngineExePath;
        string args;
        try
        {
            args = BatParser.BuildArguments(AppPaths.EngineDir, name);
        }
        catch (Exception ex)
        {
            return StartErrorResult(name, ex.Message);
        }

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = args,
            WorkingDirectory = Path.Combine(AppPaths.EngineDir, "bin"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        Process? proc = null;
        var output = new StringBuilder();
        try
        {
            proc = new Process { StartInfo = psi };
            proc.OutputDataReceived += (_, e) =>
            {
                if (e.Data != null) lock (output) output.AppendLine(e.Data);
            };
            proc.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null) lock (output) output.AppendLine(e.Data);
            };
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            await Task.Delay(1100, ct).ConfigureAwait(false);

            if (proc.HasExited)
            {
                await Task.Delay(120, CancellationToken.None).ConfigureAwait(false);
                string tail = TailText(output.ToString(), 300);
                return StartErrorResult(name, $"winws2 завершился (код {proc.ExitCode}){(tail.Length > 0 ? ": " + tail : "")}");
            }

            DiagResult[] results = await Diagnostics.RunAsync(Diagnostics.AutoTestTargets, ct).ConfigureAwait(false);

            int passed = results.Count(r => r.Success);
            int weighted = results.Where(r => r.Success).Sum(r => r.Target.Weight);
            int maxWeighted = Diagnostics.AutoTestTargets.Sum(t => t.Weight);
            bool critical = results.Where(r => r.Target.Critical).All(r => r.Success);
            double avgMs = results.Where(r => r.Success).Select(r => (double)r.ElapsedMs).DefaultIfEmpty(0).Average();

            return new StrategyTestResult
            {
                Name = name,
                Passed = passed,
                Total = results.Length,
                WeightedScore = weighted,
                MaxWeightedScore = maxWeighted,
                CriticalPassed = critical,
                AvgMs = avgMs,
                FailedTargets = results.Where(r => !r.Success).Select(r => r.Target.Name).ToList(),
                Details = results.ToList(),
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return StartErrorResult(name, ex.Message);
        }
        finally
        {
            if (proc != null)
            {
                try
                {
                    if (!proc.HasExited)
                    {
                        proc.Kill(entireProcessTree: true);
                        proc.WaitForExit(2500);
                    }
                }
                catch { }
                try { proc.Dispose(); } catch { }
            }

            // Give WinDivert a moment to release handles before the next instance starts.
            await Task.Delay(400, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static StrategyTestResult StartErrorResult(string name, string error) => new()
    {
        Name = name,
        Passed = 0,
        Total = Diagnostics.AutoTestTargets.Count,
        WeightedScore = 0,
        MaxWeightedScore = Diagnostics.AutoTestTargets.Sum(t => t.Weight),
        CriticalPassed = false,
        AvgMs = 0,
        StartError = error,
    };

    private static string TailText(string text, int maxLen)
    {
        text = text.Replace("\r", " ").Replace("\n", " ").Trim();
        if (text.Length == 0) return "";
        return text.Length <= maxLen ? text : "…" + text[^maxLen..];
    }

    private static string WriteReport(AutoTestOutcome outcome)
    {
        Directory.CreateDirectory(AppPaths.LogDir);
        string path = Path.Combine(AppPaths.LogDir, $"autotest_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
        var lines = new List<string>
        {
            "=== Автотест стратегий Zapret Manager ===",
            "Дата: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            "Движок: " + EngineManager.InstalledEngineVersion,
            outcome.Cancelled ? "Тест прерван пользователем" : "Тест завершён",
            outcome.Best != null ? $"Лучшая стратегия: {outcome.Best.Name}" : "Лучшая стратегия: не найдена",
            "",
        };

        foreach (var r in outcome.Results)
        {
            lines.Add($"Стратегия: {r.Name}");
            lines.Add($"  Итог: {r.Passed}/{r.Total}, вес {r.WeightedScore}/{r.MaxWeightedScore}, ключевые: {(r.CriticalPassed ? "OK" : "FAIL")}, ср. {r.AvgMs:F0} мс");
            if (r.StartError != null) lines.Add("  Ошибка запуска: " + r.StartError);
            foreach (var d in r.Details)
            {
                lines.Add($"    {(d.Success ? "OK  " : "FAIL")} {d.Target.Name,-18} {(d.StatusCode?.ToString() ?? "—"),-4} {d.ElapsedMs,5} мс {(d.Error != null ? " (" + d.Error + ")" : "")}");
            }
            lines.Add("");
        }

        File.WriteAllLines(path, lines, new UTF8Encoding(false));
        return path;
    }
}
