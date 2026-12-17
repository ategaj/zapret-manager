using System.Text;
using ZapretManager.Core;

namespace ZapretManager;

public static class CliRunner
{
    public static int Run(string[] args)
    {
        try { NativeMethods.AttachConsole(NativeMethods.AttachParentProcess); } catch { }
        try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }

        var output = new List<string>();
        void Out(string text = "")
        {
            output.Add(text);
            try { Console.WriteLine(text); } catch { }
        }

        int exitCode = 0;
        try
        {
            string cmd = (args.Length > 0 ? args[0] : "status").ToLowerInvariant();
            var controller = new AppController();

            switch (cmd)
            {
                case "status":
                {
                    var o = controller.GetOverview();
                    Out("=== Zapret Manager: статус ===");
                    Out($"Состояние: {(o.IsEnabled ? "ВКЛЮЧЕНО" : "выключено")}");
                    Out($"Служба: {(o.Service.Installed ? "установлена" : "не установлена")}, состояние: {o.Service.State}, автозапуск: {(o.Service.AutoStart ? "да" : "нет")}, процессов winws: {o.Service.WinwsProcessCount}");
                    Out($"Стратегия службы: {o.Service.StrategyName ?? "—"} | сохранённая: {o.StateStrategy ?? "—"} | наша установка: {(o.Service.PointsToOurEngine ? "да" : "нет")} | проверенная: {(o.HasWorkingStrategy ? "да" : "нет")}");
                    Out($"DNS: {(o.Dns.Applied ? "применён" : "не применён")} | DoH-шаблоны: {(o.Dns.DohConfigured ? "да" : "нет")} | YouTube DNS: {(o.Dns.YoutubeResolvesCorrectly ? "OK" : "FAIL")} [{string.Join(", ", o.Dns.YoutubeIps)}]");
                    foreach (var a in o.Dns.Adapters)
                        Out($"  адаптер {a.Index} «{a.Name}»: DNS = {(a.Servers.Count > 0 ? string.Join(", ", a.Servers) : "авто")}");
                    Out($"Движок: установлен {o.InstalledEngineVersion} (готов: {(o.EngineReady ? "да" : "нет")}), в комплекте {o.SourceEngineVersion}");
                    if (o.LastTestSummary != null) Out($"Последний автотест: {o.LastTestSummary}");
                    break;
                }
                case "enable":
                {
                    var status = new InlineProgress<UiProgress>(p => Out("STATUS: " + p.Text + (p.Percent.HasValue ? $" ({p.Percent:F0}%)" : "")));
                    var test = new InlineProgress<StrategyTestProgress>(p =>
                    {
                        if (p.Result != null)
                            Out($"TEST {p.Index}/{p.Total} {p.Result.Name}: {p.Result.Passed}/{p.Result.Total} вес {p.Result.WeightedScore}/{p.Result.MaxWeightedScore} критич.={(p.Result.CriticalPassed ? "OK" : "FAIL")} ср.{p.Result.AvgMs:F0}мс{(p.Result.StartError != null ? " ошибка: " + p.Result.StartError : "")}");
                    });
                    var res = controller.EnableAsync(status, test).GetAwaiter().GetResult();
                    Out("RESULT: " + res.Message);
                    Out($"RESULT: success={res.Success} cancelled={res.Cancelled} strategy={res.Strategy} {res.Passed}/{res.Total} autotest={res.UsedAutoTest}");
                    exitCode = res.Cancelled ? 3 : res.Success ? 0 : 2;
                    break;
                }
                case "disable":
                {
                    var msg = controller.DisableAsync().GetAwaiter().GetResult();
                    Out("RESULT: " + msg);
                    break;
                }
                case "diagnose":
                {
                    var results = controller.RunDiagnosticsAsync().GetAwaiter().GetResult();
                    Out("=== Диагностика ===");
                    foreach (var r in results.OrderBy(r => Diagnostics.FullTargets.ToList().FindIndex(t => t.Id == r.Target.Id)))
                        Out($"{(r.Success ? "OK  " : "FAIL")} {r.Target.Name,-18} {r.StatusCode?.ToString() ?? "—",-4} {r.ElapsedMs,5} мс {(r.Error != null ? "(" + r.Error + ")" : "")}");
                    int passed = results.Count(r => r.Success);
                    bool crit = Diagnostics.AllCriticalPass(results);
                    Out($"Итог: {passed}/{results.Count}, ключевые: {(crit ? "OK" : "FAIL")}");
                    exitCode = crit ? 0 : 1;
                    break;
                }
                case "autotest":
                {
                    var status = new InlineProgress<UiProgress>(p => Out("STATUS: " + p.Text));
                    var test = new InlineProgress<StrategyTestProgress>(p =>
                    {
                        if (p.Result != null)
                            Out($"TEST {p.Index}/{p.Total} {p.Result.Name}: {p.Result.Passed}/{p.Result.Total} вес {p.Result.WeightedScore}/{p.Result.MaxWeightedScore} критич.={(p.Result.CriticalPassed ? "OK" : "FAIL")} ср.{p.Result.AvgMs:F0}мс{(p.Result.StartError != null ? " ошибка: " + p.Result.StartError : "")}");
                    });
                    var outcome = controller.AutoTestAsync(status, test).GetAwaiter().GetResult();
                    Out("=== Итоги автотеста ===");
                    foreach (var r in outcome.Results)
                        Out($"{(r.CriticalPassed ? "*" : " ")} {r.Name,-32} {r.Passed}/{r.Total} вес {r.WeightedScore}/{r.MaxWeightedScore} ср.{r.AvgMs:F0}мс {(r.StartError != null ? "ОШИБКА: " + r.StartError : string.Join(", ", r.FailedTargets))}");
                    Out("Лучшая: " + (outcome.Best?.Name ?? "не найдена") + (outcome.Cancelled ? " (тест отменён)" : ""));
                    if (outcome.ReportPath != null) Out("Отчёт: " + outcome.ReportPath);
                    exitCode = outcome.Best != null && !outcome.Cancelled ? 0 : 1;
                    break;
                }
                case "apply":
                {
                    if (args.Length < 2) { Out("Использование: apply <название стратегии>"); exitCode = 64; break; }
                    var res = controller.ApplyStrategyAsync(args[1]).GetAwaiter().GetResult();
                    Out("RESULT: " + res.Message);
                    exitCode = res.Success ? 0 : 2;
                    break;
                }
                case "dump-args":
                {
                    if (args.Length < 2) { Out("Использование: dump-args <название стратегии>"); exitCode = 64; break; }
                    string dir = Directory.Exists(AppPaths.EngineDir) ? AppPaths.EngineDir : AppPaths.SourceEngineDir;
                    Out(BatParser.BuildArguments(dir, args[1]));
                    break;
                }
                case "strategies":
                {
                    string dir = Directory.Exists(Path.Combine(AppPaths.EngineDir, "bin")) ? AppPaths.EngineDir : AppPaths.SourceEngineDir;
                    foreach (var s in EngineManager.ListStrategies(dir)) Out(s);
                    break;
                }
                case "uninstall":
                {
                    var msg = controller.UninstallAsync().GetAwaiter().GetResult();
                    Out("RESULT: " + msg);
                    break;
                }
                default:
                    Out("Неизвестная команда: " + cmd);
                    Out("Команды: status | enable | disable | diagnose | autotest | apply <name> | dump-args <name> | strategies | uninstall");
                    exitCode = 64;
                    break;
            }
        }
        catch (Exception ex)
        {
            Out("ОШИБКА: " + ex.Message);
            Logger.Error("CLI: " + ex);
            exitCode = 1;
        }

        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.WriteAllLines(Path.Combine(AppPaths.DataDir, "cli-last.txt"),
                output.Prepend($"--- {DateTime.Now:yyyy-MM-dd HH:mm:ss} [{string.Join(" ", args)}] ---"), new UTF8Encoding(false));
        }
        catch { }

        return exitCode;
    }

    private sealed class InlineProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;
        public InlineProgress(Action<T> handler) => _handler = handler;
        public void Report(T value) => _handler(value);
    }
}
