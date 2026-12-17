using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ZapretManager.Core;

namespace ZapretManager;

public partial class MainWindow : Window
{
    private readonly AppController _controller = new();
    private readonly DispatcherTimer _toastTimer = new();
    private readonly List<DiagRow> _diagRows = new();
    private readonly List<StrategyRow> _strategyRows = new();

    private Overview? _overview;
    private bool _busy;
    private bool _enabled;
    private bool _diagBusy;
    private bool _cancellable;
    private bool _testing;
    private bool _domainsLoaded;
    private bool _closing;
    private CancellationTokenSource? _opCts;

    public MainWindow()
    {
        InitializeComponent();

        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastBorder.Visibility = Visibility.Collapsed;
        };
        Logger.LineAdded += OnLogLine;
        Loaded += Window_Loaded;
        Closing += Window_Closing;
        Closed += (_, _) =>
        {
            _closing = true;
            Logger.LineAdded -= OnLogLine;
        };

        foreach (var t in Diagnostics.FullTargets) _diagRows.Add(new DiagRow(t));
        DiagItems.ItemsSource = _diagRows;
    }

    // ================= Lifecycle =================

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        HomeNav.IsChecked = true;
        string tail = string.Join(Environment.NewLine, Logger.ReadTail(80));
        AppendLogText(tail);
        LoadStrategies();

        await RefreshOverviewAsync();
        await RunDiagnosticsAsync(quiet: true);
        LoadUserDomainsIfNeeded();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_busy)
        {
            e.Cancel = true;
            ShowToast("Дождитесь завершения операции или нажмите «Отменить».");
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        try { DragMove(); } catch { /* ignore */ }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    // ================= Navigation =================

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (HomePage == null) return; // during InitializeComponent
        string name = (sender as FrameworkElement)?.Name ?? nameof(HomeNav);
        ShowPage(name);
    }

    private void ShowPage(string navName)
    {
        HomePage.Visibility = navName == nameof(HomeNav) ? Visibility.Visible : Visibility.Collapsed;
        DiagPage.Visibility = navName == nameof(DiagNav) ? Visibility.Visible : Visibility.Collapsed;
        StrategiesPage.Visibility = navName == nameof(StrategiesNav) ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = navName == nameof(SettingsNav) ? Visibility.Visible : Visibility.Collapsed;

        PageTitleText.Text = navName switch
        {
            nameof(HomeNav) => "Главная",
            nameof(DiagNav) => "Проверка связи",
            nameof(StrategiesNav) => "Стратегии",
            nameof(SettingsNav) => "Настройки",
            _ => "Zapret Manager",
        };

        if (navName == nameof(SettingsNav))
        {
            LoadUserDomainsIfNeeded();
            LogBox.ScrollToEnd();
        }
    }

    // ================= Overview =================

    private async Task RefreshOverviewAsync()
    {
        try
        {
            var o = await Task.Run(() => _controller.GetOverview());
            ApplyOverview(o);
        }
        catch (Exception ex)
        {
            Logger.Error("Не удалось получить состояние: " + ex.Message);
        }
    }

    private void ApplyOverview(Overview o)
    {
        _overview = o;
        _enabled = o.IsEnabled;

        string? strat = o.CurrentStrategy;
        bool svcOn = o.Service.IsRunning;
        bool dnsOn = o.Dns.Applied && o.Dns.YoutubeResolvesCorrectly;

        // ----- Hero card -----
        if (_enabled)
        {
            HeroDot.Fill = UiBrushes.Green;
            HeroBadge.Text = "ОБХОД ВКЛЮЧЁН";
            HeroBadge.Foreground = UiBrushes.GreenFg;
            HeroTitle.Text = "YouTube и Discord открыты";
            HeroSubtitle.Text = $"Активная стратегия: «{strat ?? "—"}». Шифрованный DNS и обход DPI работают в фоне и запустятся автоматически после перезагрузки Windows.";
            PowerText.Text = "Выключить обход";
            PowerIcon.Text = "\uE7E8";
            PowerButton.Style = (Style)FindResource("BtnSecondary");
        }
        else
        {
            bool partial = o.Service.IsRunning || o.Dns.Applied;
            HeroDot.Fill = partial ? UiBrushes.Amber : UiBrushes.Muted;
            HeroBadge.Text = partial ? "ВКЛЮЧЕНО ЧАСТИЧНО" : "ОБХОД ВЫКЛЮЧЕН";
            HeroBadge.Foreground = partial ? UiBrushes.AmberFg : UiBrushes.MutedFg;
            HeroTitle.Text = partial ? "Обход работает не полностью" : "Обход блокировок выключен";
            HeroSubtitle.Text = partial
                ? "Часть настроек уже применена, но доступ к сервисам не подтверждён. Нажмите «Включить обход», чтобы завершить настройку и проверить доступ."
                : "Нажмите «Включить обход» — приложение переключит DNS на шифрованный, подберёт рабочую стратегию обхода DPI и проверит доступ к YouTube и Discord.";
            PowerText.Text = "Включить обход";
            PowerIcon.Text = "\uE768";
            PowerButton.Style = (Style)FindResource("BtnPrimary");
        }

        // ----- Mini card: service -----
        if (svcOn)
        {
            CardServiceStatus.Text = "Работает";
            CardServiceStatus.Foreground = UiBrushes.GreenFg;
            CardServiceSub.Text = $"Служба zapret · стратегия «{o.Service.StrategyName ?? "—"}»";
        }
        else if (o.Service.Installed)
        {
            CardServiceStatus.Text = "Остановлена";
            CardServiceStatus.Foreground = UiBrushes.AmberFg;
            CardServiceSub.Text = "Служба zapret установлена, но не запущена";
        }
        else
        {
            CardServiceStatus.Text = "Не установлена";
            CardServiceStatus.Foreground = UiBrushes.MutedFg;
            CardServiceSub.Text = "Служба zapret будет установлена при включении";
        }

        // ----- Mini card: DNS -----
        if (dnsOn)
        {
            CardDnsStatus.Text = "DoH активен";
            CardDnsStatus.Foreground = UiBrushes.GreenFg;
            CardDnsSub.Text = $"{o.Dns.ActiveAdapterName ?? "Сеть"}: 1.1.1.1, 8.8.8.8 · YouTube определяется верно";
        }
        else if (o.Dns.Applied)
        {
            CardDnsStatus.Text = "DoH применён";
            CardDnsStatus.Foreground = UiBrushes.AmberFg;
            CardDnsSub.Text = "www.youtube.com определяется некорректно — обновите DNS или проверьте сеть";
        }
        else
        {
            CardDnsStatus.Text = "Не настроен";
            CardDnsStatus.Foreground = UiBrushes.MutedFg;
            string cur = o.Dns.Adapters.Count > 0
                ? string.Join("; ", o.Dns.Adapters.Select(a => $"{a.Name}: {(a.Servers.Count > 0 ? string.Join(", ", a.Servers) : "авто")}"))
                : "нет данных";
            CardDnsSub.Text = $"Текущий DNS — {cur}";
        }

        // ----- Mini card: autostart -----
        if (o.Service.Installed && o.Service.AutoStart)
        {
            CardAutoStatus.Text = "Включён";
            CardAutoStatus.Foreground = UiBrushes.GreenFg;
            CardAutoSub.Text = "Обход стартует вместе с Windows";
        }
        else if (o.Service.Installed)
        {
            CardAutoStatus.Text = "Выключен";
            CardAutoStatus.Foreground = UiBrushes.AmberFg;
            CardAutoSub.Text = "Служба запускается только вручную";
        }
        else
        {
            CardAutoStatus.Text = "—";
            CardAutoStatus.Foreground = UiBrushes.MutedFg;
            CardAutoSub.Text = "Появится после первого включения";
        }

        // ----- Strategies header -----
        if (svcOn && o.Service.StrategyName != null)
        {
            CurrentStrategyName.Text = $"Активная стратегия: «{o.Service.StrategyName}»";
            CurrentStrategySub.Text = $"Служба zapret работает · автозапуск {(o.Service.AutoStart ? "включён" : "выключен")}" +
                                      (o.LastTestSummary != null ? $" · последний автотест: {o.LastTestSummary}" : "");
        }
        else if (strat != null)
        {
            CurrentStrategyName.Text = $"Сохранённая стратегия: «{strat}»";
            CurrentStrategySub.Text = "Служба zapret сейчас не запущена. Включите обход на главной странице или примените стратегию из списка.";
        }
        else
        {
            CurrentStrategyName.Text = "Стратегия ещё не выбрана";
            CurrentStrategySub.Text = "Нажмите «Подобрать автоматически» — приложение проверит все стратегии и применит лучшую.";
        }

        // ----- Settings: DNS -----
        if (o.Dns.Applied && o.Dns.YoutubeResolvesCorrectly)
        {
            SettingsDnsStatus.Text = "DoH активен — 1.1.1.1 / 8.8.8.8";
            SettingsDnsStatus.Foreground = UiBrushes.GreenFg;
        }
        else if (o.Dns.Applied)
        {
            SettingsDnsStatus.Text = "DoH применён, но www.youtube.com определяется некорректно";
            SettingsDnsStatus.Foreground = UiBrushes.AmberFg;
        }
        else
        {
            SettingsDnsStatus.Text = "DoH не настроен — используется системный DNS";
            SettingsDnsStatus.Foreground = UiBrushes.MutedFg;
        }

        string adapterText = o.Dns.Adapters.Count == 0
            ? (o.Dns.Error != null ? "Не удалось получить данные: " + o.Dns.Error : "Активные адаптеры не найдены")
            : string.Join("   ·   ", o.Dns.Adapters.Select(x => $"{x.Name}: {(x.Servers.Count > 0 ? string.Join(", ", x.Servers) : "авто")}"));
        if (o.Dns.YoutubeIps.Count > 0)
            adapterText += $"   ·   www.youtube.com → {string.Join(", ", o.Dns.YoutubeIps.Take(3))}";
        SettingsDnsServers.Text = adapterText;

        VersionText.Text = $"Версия {AppPaths.AppVersion} · движок zapret {(string.IsNullOrEmpty(o.InstalledEngineVersion) || o.InstalledEngineVersion == "—" ? o.SourceEngineVersion : o.InstalledEngineVersion)}";

        UpdateCurrentBadges();
        UpdateButtons();
    }

    // ================= Busy state / buttons =================

    private void SetBusy(bool busy)
    {
        _busy = busy;
        if (!busy)
        {
            HeroProgressPanel.Visibility = Visibility.Collapsed;
            TestProgressPanel.Visibility = Visibility.Collapsed;
            HeroProgress.Value = 0;
            TestProgressBar.Value = 0;
        }
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        PowerButton.IsEnabled = !_busy;
        HeroCancelButton.IsEnabled = _cancellable;
        HeroCancelButton.Visibility = _busy && _cancellable ? Visibility.Visible : Visibility.Collapsed;
        CancelTestButton.IsEnabled = _cancellable;
        CancelTestButton.Visibility = _busy && _cancellable && _testing ? Visibility.Visible : Visibility.Collapsed;
        DiagRunButton.IsEnabled = !_busy && !_diagBusy;
        DiagFixButton.IsEnabled = !_busy && !_diagBusy;
        AutoTestButton.IsEnabled = !_busy;
        ApplyStrategyButton.IsEnabled = !_busy && StrategyList.SelectedItem is StrategyRow;
        ReinstallButton.IsEnabled = !_busy && GetCurrentStrategyName() != null;
        UninstallButton.IsEnabled = !_busy;
        DnsRefreshButton.IsEnabled = !_busy && !_diagBusy;
        SaveDomainsButton.IsEnabled = !_busy;
    }

    private string? GetCurrentStrategyName() => _overview?.CurrentStrategy;

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_opCts == null || !_cancellable) return;
        _opCts.Cancel();
        ShowToast("Отменяем операцию…");
        UpdateButtons();
    }

    // ================= Hero progress =================

    private void SetHeroProgress(string text, double? percent = null)
    {
        HeroProgressText.Text = text;
        if (percent.HasValue) HeroProgress.Value = Math.Clamp(percent.Value, 0, 100);
    }

    private void HandleTestProgress(StrategyTestProgress p, bool hero)
    {
        int total = Math.Max(1, p.Total);
        double step = 100.0 / total;
        double after = p.Index * step;
        double before = Math.Max(0, after - step);

        if (p.Result == null)
        {
            string text = $"Проверяем стратегию {p.Index} из {p.Total}: {p.StrategyName}";
            if (hero) SetHeroProgress(text, before);
            TestProgressText.Text = text;
            TestProgressSub.Text = $"{p.Index} из {p.Total}";
            TestProgressBar.Value = before;
            var row = FindRow(p.StrategyName);
            if (row != null)
            {
                row.SetPending(p.Index, p.Total);
                if (_testing) StrategyList.ScrollIntoView(row);
            }
        }
        else
        {
            var row = FindRow(p.StrategyName);
            row?.SetResult(p.Result);

            string verdict = p.Result.StartError != null
                ? $"не запустилась ({p.Result.StartError})"
                : p.Result.CriticalPassed
                    ? $"ключевые проверки OK · {p.Result.Passed}/{p.Result.Total}"
                    : $"не подходит · {p.Result.Passed}/{p.Result.Total}";
            string line = $"{p.StrategyName}: {verdict}";
            if (hero) SetHeroProgress(line, after);
            TestProgressText.Text = line;
            TestProgressSub.Text = $"{p.Index} из {p.Total}";
            TestProgressBar.Value = after;
        }
    }

    // ================= Power: enable / disable =================

    private async void PowerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_enabled) await DoDisableAsync();
        else await DoEnableAsync();
    }

    private async Task DoEnableAsync()
    {
        if (_busy) return;
        var cts = new CancellationTokenSource();
        _opCts = cts;
        _cancellable = true;
        _testing = false;
        SetBusy(true);
        HeroProgressPanel.Visibility = Visibility.Visible;
        SetHeroProgress("Подготовка…", 0);

        var status = new Progress<UiProgress>(p =>
        {
            HeroProgressText.Text = p.Text;
            if (p.Percent.HasValue) HeroProgress.Value = Math.Clamp(p.Percent.Value, 0, 100);
        });
        var test = new Progress<StrategyTestProgress>(p => HandleTestProgress(p, hero: true));

        try
        {
            var res = await _controller.EnableAsync(status, test, cts.Token);
            if (res.Cancelled) ShowToast("Операция отменена.");
            else if (res.Success) ShowToast($"Обход включён. Стратегия «{res.Strategy}»: {res.Passed} из {res.Total} проверок пройдено.");
            else ShowToast(res.Message, error: true);
        }
        catch (OperationCanceledException)
        {
            ShowToast("Операция отменена.");
        }
        catch (Exception ex)
        {
            Logger.Error("Не удалось включить обход: " + ex.Message);
            ShowToast("Не удалось включить обход: " + ex.Message, error: true);
        }
        finally
        {
            _opCts = null;
            _cancellable = false;
            cts.Dispose();
            SetBusy(false);
        }

        await RefreshOverviewAsync();
        await RunDiagnosticsAsync(quiet: true);
        LoadUserDomainsIfNeeded();
    }

    private async Task DoDisableAsync()
    {
        if (_busy) return;
        var cts = new CancellationTokenSource();
        _opCts = cts;
        _cancellable = false;
        _testing = false;
        SetBusy(true);
        HeroProgressPanel.Visibility = Visibility.Visible;
        SetHeroProgress("Отключаем обход…", 0);

        var status = new Progress<UiProgress>(p =>
        {
            HeroProgressText.Text = p.Text;
            if (p.Percent.HasValue) HeroProgress.Value = Math.Clamp(p.Percent.Value, 0, 100);
        });

        try
        {
            string msg = await _controller.DisableAsync(status);
            ShowToast(msg);
        }
        catch (Exception ex)
        {
            Logger.Error("Не удалось выключить обход: " + ex.Message);
            ShowToast("Не удалось выключить обход: " + ex.Message, error: true);
        }
        finally
        {
            _opCts = null;
            cts.Dispose();
            SetBusy(false);
        }

        await RefreshOverviewAsync();
        await RunDiagnosticsAsync(quiet: true);
    }

    // ================= Auto test =================

    private async void AutoTestButton_Click(object sender, RoutedEventArgs e)
    {
        await DoAutoTestAsync();
    }

    private async Task DoAutoTestAsync()
    {
        if (_busy) return;
        var cts = new CancellationTokenSource();
        _opCts = cts;
        _cancellable = true;
        _testing = true;
        foreach (var row in _strategyRows) row.ClearResult();
        SetBusy(true);
        TestProgressPanel.Visibility = Visibility.Visible;
        TestProgressText.Text = "Подготовка к автотесту…";
        TestProgressSub.Text = "";
        TestProgressBar.Value = 0;

        var status = new Progress<UiProgress>(p =>
        {
            TestProgressText.Text = p.Text;
            if (p.Percent.HasValue) TestProgressBar.Value = Math.Clamp(p.Percent.Value, 0, 100);
        });
        var test = new Progress<StrategyTestProgress>(p => HandleTestProgress(p, hero: false));

        try
        {
            var outcome = await _controller.AutoTestAsync(status, test, cts.Token);
            if (outcome.Cancelled)
                ShowToast("Автотест отменён. Возвращена прежняя стратегия.");
            else if (outcome.Best == null)
                ShowToast("Рабочая стратегия не найдена. Проверьте подключение к интернету и попробуйте снова.", error: true);
            else
                ShowToast($"Лучшая стратегия — «{outcome.Best.Name}» ({outcome.Best.Passed} из {outcome.Best.Total}, вес {outcome.Best.WeightedScore} из {outcome.Best.MaxWeightedScore}). Служба запущена.");
        }
        catch (OperationCanceledException)
        {
            ShowToast("Автотест отменён.");
        }
        catch (Exception ex)
        {
            Logger.Error("Ошибка автотеста: " + ex.Message);
            ShowToast("Ошибка автотеста: " + ex.Message, error: true);
        }
        finally
        {
            _testing = false;
            _opCts = null;
            _cancellable = false;
            cts.Dispose();
            SetBusy(false);
        }

        await RefreshOverviewAsync();
        await RunDiagnosticsAsync(quiet: true);
    }

    // ================= Strategies list =================

    private void LoadStrategies()
    {
        _strategyRows.Clear();
        var names = EngineManager.ListStrategies(AppPaths.EngineDir);
        if (names.Count == 0) names = EngineManager.ListStrategies(AppPaths.SourceEngineDir);
        foreach (string n in names) _strategyRows.Add(new StrategyRow(n));
        StrategyList.ItemsSource = _strategyRows;
        StrategyCountText.Text = $"Стратегии обхода — {names.Count} шт.";
        UpdateCurrentBadges();
    }

    private StrategyRow? FindRow(string name) =>
        _strategyRows.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));

    private void UpdateCurrentBadges()
    {
        string? current = _overview?.CurrentStrategy;
        foreach (var row in _strategyRows)
            row.IsCurrent = current != null && string.Equals(row.Name, current, StringComparison.OrdinalIgnoreCase);
    }

    private void StrategyList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateButtons();
    }

    private async void StrategyList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_busy) return;
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not StrategyRow row) return;
        e.Handled = true;
        StrategyList.SelectedItem = row;
        await DoApplyStrategyAsync(row.Name);
    }

    private async void ApplyStrategyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (StrategyList.SelectedItem is not StrategyRow row)
        {
            ShowToast("Выберите стратегию в списке.");
            return;
        }
        await DoApplyStrategyAsync(row.Name);
    }

    private async Task DoApplyStrategyAsync(string name)
    {
        if (_busy) return;
        var cts = new CancellationTokenSource();
        _opCts = cts;
        _cancellable = false;
        _testing = false;
        SetBusy(true);
        TestProgressPanel.Visibility = Visibility.Visible;
        TestProgressText.Text = $"Применяем стратегию «{name}»…";
        TestProgressSub.Text = "";
        TestProgressBar.Value = 0;

        var status = new Progress<UiProgress>(p => TestProgressText.Text = p.Text);

        try
        {
            var res = await _controller.ApplyStrategyAsync(name, status, cts.Token);
            ShowToast(res.Message, error: !res.Success);
        }
        catch (OperationCanceledException)
        {
            ShowToast("Операция отменена.");
        }
        catch (Exception ex)
        {
            Logger.Error("Не удалось применить стратегию: " + ex.Message);
            ShowToast("Не удалось применить стратегию: " + ex.Message, error: true);
        }
        finally
        {
            _opCts = null;
            cts.Dispose();
            SetBusy(false);
        }

        await RefreshOverviewAsync();
        await RunDiagnosticsAsync(quiet: true);
    }

    // ================= Diagnostics =================

    private async void DiagRunButton_Click(object sender, RoutedEventArgs e)
    {
        await RunDiagnosticsAsync(quiet: false);
    }

    private async void DiagFixButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        StrategiesNav.IsChecked = true;
        await DoAutoTestAsync();
    }

    private async Task RunDiagnosticsAsync(bool quiet)
    {
        if (_diagBusy) return;
        _diagBusy = true;
        UpdateButtons();

        if (!quiet)
        {
            DiagSummary.Text = "Проверяем доступность сервисов…";
            DiagSummary.Foreground = UiBrushes.Primary;
            DiagSummarySub.Text = "Обычно занимает несколько секунд";
            DiagProblemBanner.Visibility = Visibility.Collapsed;
            foreach (var row in _diagRows) row.ResetPending();
        }

        try
        {
            var results = await _controller.RunDiagnosticsAsync(r =>
            {
                if (_closing || Dispatcher.HasShutdownStarted) return;
                try { Dispatcher.BeginInvoke(new Action(() => UpdateDiagRow(r))); } catch { }
            });
            if (!_closing) ApplyDiagSummary(results);
        }
        catch (Exception ex)
        {
            Logger.Warn("Диагностика не выполнена: " + ex.Message);
            if (!quiet && !_closing)
            {
                DiagSummary.Text = "Не удалось выполнить проверку";
                DiagSummary.Foreground = UiBrushes.AmberFg;
                DiagSummarySub.Text = ex.Message;
            }
        }
        finally
        {
            _diagBusy = false;
            if (!_closing) UpdateButtons();
        }
    }

    private void UpdateDiagRow(DiagResult r)
    {
        if (_closing) return;
        var row = _diagRows.FirstOrDefault(x => x.Id == r.Target.Id);
        row?.ApplyResult(r);
    }

    private void ApplyDiagSummary(List<DiagResult> results)
    {
        int passed = results.Count(r => r.Success);
        int total = results.Count;
        bool crit = Diagnostics.AllCriticalPass(results);
        var failed = results.Where(r => !r.Success).ToList();
        string stamp = DateTime.Now.ToString("HH:mm:ss");

        if (crit)
        {
            DiagSummary.Text = $"Сервисы доступны: {passed} из {total} проверок";
            DiagSummary.Foreground = UiBrushes.GreenFg;
            DiagSummarySub.Text = failed.Count == 0
                ? $"Все проверки пройдены · {stamp}"
                : $"Ключевые сервисы работают, но не отвечают: {string.Join(", ", failed.Select(f => f.Target.Name))} · {stamp}";
            DiagProblemBanner.Visibility = Visibility.Collapsed;
            return;
        }

        DiagSummary.Text = $"Есть проблемы с доступом: пройдено {passed} из {total}";
        DiagSummary.Foreground = UiBrushes.AmberFg;
        DiagSummarySub.Text = $"Ключевые сервисы (YouTube, Discord) не отвечают · {stamp}";

        bool svcRunning = _overview?.Service.IsRunning ?? false;
        bool dnsApplied = _overview?.Dns.Applied ?? false;
        string advice = (!svcRunning && !dnsApplied)
            ? "Обход сейчас выключен — включите его на главной странице."
            : !svcRunning
                ? "Служба обхода не запущена — включите обход на главной странице."
                : !dnsApplied
                    ? "Шифрованный DNS не применён — включите обход заново."
                    : "Служба запущена, но доступ не работает. Подберите другую стратегию.";

        DiagProblemText.Text = $"Не отвечают: {string.Join(", ", failed.Select(f => f.Target.Name))}. {advice}";
        DiagProblemBanner.Visibility = Visibility.Visible;
    }

    // ================= Quick actions =================

    private void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowToast("Не удалось открыть ссылку: " + ex.Message, error: true);
        }
    }

    private void OpenYoutubeButton_Click(object sender, RoutedEventArgs e) => OpenUrl("https://www.youtube.com/");

    private void OpenDiscordButton_Click(object sender, RoutedEventArgs e) => OpenUrl("https://discord.com/app");

    private void GoDiagButton_Click(object sender, RoutedEventArgs e) => DiagNav.IsChecked = true;

    private async void QuickAutoTestButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        StrategiesNav.IsChecked = true;
        await DoAutoTestAsync();
    }

    // ================= Settings =================

    private void LoadUserDomainsIfNeeded()
    {
        if (_domainsLoaded) return;
        try
        {
            bool engineThere = _overview?.EngineReady ?? EngineManager.IsReady;
            UserDomainsBox.Text = engineThere
                ? _controller.GetUserDomains()
                : "# Never leave this file empty" + Environment.NewLine + "domain.example.abc";
            _domainsLoaded = true;
        }
        catch (Exception ex)
        {
            Logger.Warn("Не удалось загрузить список доменов: " + ex.Message);
        }
    }

    private async void SaveDomainsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var cts = new CancellationTokenSource();
        _opCts = cts;
        _cancellable = false;
        _testing = false;
        SetBusy(true);
        ShowToast("Сохраняем список доменов…");

        try
        {
            string text = UserDomainsBox.Text;
            var res = await _controller.SaveUserDomainsAsync(text, null, cts.Token);
            ShowToast(res.Message, error: !res.Success);
        }
        catch (OperationCanceledException)
        {
            ShowToast("Операция отменена.");
        }
        catch (Exception ex)
        {
            Logger.Error("Не удалось сохранить домены: " + ex.Message);
            ShowToast("Не удалось сохранить домены: " + ex.Message, error: true);
        }
        finally
        {
            _opCts = null;
            cts.Dispose();
            SetBusy(false);
        }

        await RefreshOverviewAsync();
        await RunDiagnosticsAsync(quiet: true);
    }

    private async void DnsRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        await RefreshOverviewAsync();
        await RunDiagnosticsAsync(quiet: true);
        ShowToast("Состояние обновлено.");
    }

    private async void ReinstallButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        string? current = GetCurrentStrategyName();
        if (current == null)
        {
            ShowToast("Стратегия ещё не выбрана — сначала подберите её автоматически или примените из списка.", error: true);
            return;
        }
        ShowToast($"Переустанавливаем службу со стратегией «{current}»…");
        await DoApplyStrategyAsync(current);
    }

    private async void UninstallButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var confirm = MessageBox.Show(this,
            "Удалить службу zapret, файлы движка и вернуть исходные настройки DNS?\n\nСамо приложение останется на месте — обход можно включить заново.",
            "Zapret Manager", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        var cts = new CancellationTokenSource();
        _opCts = cts;
        _cancellable = false;
        _testing = false;
        SetBusy(true);
        HeroProgressPanel.Visibility = Visibility.Visible;
        SetHeroProgress("Удаление…", 0);

        var status = new Progress<UiProgress>(p =>
        {
            HeroProgressText.Text = p.Text;
            if (p.Percent.HasValue) HeroProgress.Value = Math.Clamp(p.Percent.Value, 0, 100);
        });

        try
        {
            string msg = await _controller.UninstallAsync(status);
            ShowToast(msg);
            _domainsLoaded = false;
        }
        catch (Exception ex)
        {
            Logger.Error("Не удалось удалить компоненты: " + ex.Message);
            ShowToast("Не удалось удалить компоненты: " + ex.Message, error: true);
        }
        finally
        {
            _opCts = null;
            cts.Dispose();
            SetBusy(false);
        }

        await RefreshOverviewAsync();
        await RunDiagnosticsAsync(quiet: true);
        LoadUserDomainsIfNeeded();
    }

    private void OpenLogsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.LogDir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowToast("Не удалось открыть папку журналов: " + ex.Message, error: true);
        }
    }

    // ================= Log =================

    private void OnLogLine(string line)
    {
        if (_closing) return;
        try
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_closing) AppendLogText(line);
            }));
        }
        catch { /* window is closing */ }
    }

    private void AppendLogText(string text)
    {
        if (LogBox == null || string.IsNullOrEmpty(text)) return;
        if (LogBox.Text.Length > 0) LogBox.AppendText(Environment.NewLine);
        LogBox.AppendText(text);
        if (LogBox.Text.Length > 45000) LogBox.Text = LogBox.Text[^26000..];
        LogBox.ScrollToEnd();
    }

    // ================= Toast =================

    private void ShowToast(string text, bool error = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (_closing) return;
        ToastText.Text = text;
        ToastText.Foreground = error ? UiBrushes.RedFg : UiBrushes.Primary;
        ToastBorder.Background = error ? UiBrushes.RedBg : UiBrushes.ToastBg;
        ToastBorder.BorderBrush = error ? UiBrushes.ToastErrBorder : UiBrushes.ToastBorder;
        ToastBorder.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(error ? 7 : 4.5);
        _toastTimer.Start();
    }
}

// ================= Palette for code-behind =================

internal static class UiBrushes
{
    public static SolidColorBrush Hex(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    public static readonly Brush Primary = Hex("#F3F5FA");
    public static readonly Brush Muted = Hex("#6C768D");
    public static readonly Brush MutedFg = Hex("#9AA4BA");
    public static readonly Brush MutedBg = Hex("#232A3D");
    public static readonly Brush Green = Hex("#34D399");
    public static readonly Brush GreenFg = Hex("#6EE7B7");
    public static readonly Brush GreenBg = Hex("#173A30");
    public static readonly Brush Red = Hex("#F87171");
    public static readonly Brush RedFg = Hex("#FCA5A5");
    public static readonly Brush RedBg = Hex("#3A1D25");
    public static readonly Brush Amber = Hex("#FBBF24");
    public static readonly Brush AmberFg = Hex("#FCD34D");
    public static readonly Brush AmberBg = Hex("#3A2F17");
    public static readonly Brush ToastBg = Hex("#232A3D");
    public static readonly Brush ToastBorder = Hex("#3B4670");
    public static readonly Brush ToastErrBorder = Hex("#6B2C39");
}

// ================= Diagnostics row view-model =================

public sealed class DiagRow : INotifyPropertyChanged
{
    private readonly string _baseDescription;
    private string _glyph = "\uE823";
    private Brush _glyphBrush = UiBrushes.Muted;
    private string _description;
    private string _timeText = "";
    private string _statusText = "ожидание";
    private Brush _pillBackground = UiBrushes.MutedBg;
    private Brush _pillForeground = UiBrushes.MutedFg;

    public event PropertyChangedEventHandler? PropertyChanged;

    public DiagRow(DiagTarget target)
    {
        Id = target.Id;
        Name = target.Name;
        _baseDescription = target.Description;
        _description = target.Description;
    }

    public string Id { get; }
    public string Name { get; }

    public string Glyph { get => _glyph; private set { _glyph = value; OnChanged(); } }
    public Brush GlyphBrush { get => _glyphBrush; private set { _glyphBrush = value; OnChanged(); } }
    public string Description { get => _description; private set { _description = value; OnChanged(); } }
    public string TimeText { get => _timeText; private set { _timeText = value; OnChanged(); } }
    public string StatusText { get => _statusText; private set { _statusText = value; OnChanged(); } }
    public Brush PillBackground { get => _pillBackground; private set { _pillBackground = value; OnChanged(); } }
    public Brush PillForeground { get => _pillForeground; private set { _pillForeground = value; OnChanged(); } }

    public void ResetPending()
    {
        Glyph = "\uE823";
        GlyphBrush = UiBrushes.Muted;
        Description = _baseDescription;
        TimeText = "";
        StatusText = "проверка…";
        PillBackground = UiBrushes.MutedBg;
        PillForeground = UiBrushes.MutedFg;
    }

    public void ApplyResult(DiagResult r)
    {
        TimeText = r.ElapsedMs + " мс";
        if (r.Success)
        {
            Glyph = "\uE73E";
            GlyphBrush = UiBrushes.Green;
            Description = _baseDescription;
            StatusText = r.StatusCode != null ? $"Работает · {r.StatusCode}" : "Работает";
            PillBackground = UiBrushes.GreenBg;
            PillForeground = UiBrushes.GreenFg;
        }
        else
        {
            Glyph = "\uE711";
            GlyphBrush = UiBrushes.Red;
            Description = string.IsNullOrWhiteSpace(r.Error) ? _baseDescription : $"{_baseDescription} — {r.Error}";
            StatusText = "Недоступно";
            PillBackground = UiBrushes.RedBg;
            PillForeground = UiBrushes.RedFg;
        }
    }

    private void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

// ================= Strategy row view-model =================

public sealed class StrategyRow : INotifyPropertyChanged
{
    private bool _isCurrent;
    private bool _hasScore;
    private string _scoreText = "";
    private Brush _scoreBackground = UiBrushes.MutedBg;
    private Brush _scoreForeground = UiBrushes.MutedFg;
    private string _resultText = "";
    private Brush _resultBrush = UiBrushes.MutedFg;

    public event PropertyChangedEventHandler? PropertyChanged;

    public StrategyRow(string name) => Name = name;

    public string Name { get; }

    public bool IsCurrent { get => _isCurrent; set { if (_isCurrent == value) return; _isCurrent = value; OnChanged(); } }
    public bool HasScore { get => _hasScore; private set { if (_hasScore == value) return; _hasScore = value; OnChanged(); } }
    public string ScoreText { get => _scoreText; private set { if (_scoreText == value) return; _scoreText = value; OnChanged(); } }
    public Brush ScoreBackground { get => _scoreBackground; private set { if (Equals(_scoreBackground, value)) return; _scoreBackground = value; OnChanged(); } }
    public Brush ScoreForeground { get => _scoreForeground; private set { if (Equals(_scoreForeground, value)) return; _scoreForeground = value; OnChanged(); } }
    public string ResultText { get => _resultText; private set { if (_resultText == value) return; _resultText = value; OnChanged(); } }
    public Brush ResultBrush { get => _resultBrush; private set { if (Equals(_resultBrush, value)) return; _resultBrush = value; OnChanged(); } }

    public void ClearResult()
    {
        HasScore = false;
        ScoreText = "";
        ResultText = "";
        ResultBrush = UiBrushes.MutedFg;
    }

    public void SetPending(int index, int total)
    {
        HasScore = false;
        ResultText = $"проверяется… ({index}/{total})";
        ResultBrush = UiBrushes.AmberFg;
    }

    public void SetResult(StrategyTestResult r)
    {
        if (r.StartError != null)
        {
            HasScore = false;
            ResultText = "не запустилась: " + Shorten(r.StartError, 64);
            ResultBrush = UiBrushes.RedFg;
            return;
        }

        HasScore = true;
        ScoreText = $"{r.Passed}/{r.Total} · {r.WeightedScore} из {r.MaxWeightedScore} б.";

        if (r.CriticalPassed && r.Passed == r.Total)
        {
            ScoreBackground = UiBrushes.GreenBg;
            ScoreForeground = UiBrushes.GreenFg;
            ResultText = $"все проверки · ср. {r.AvgMs:F0} мс";
            ResultBrush = UiBrushes.GreenFg;
        }
        else if (r.CriticalPassed)
        {
            ScoreBackground = UiBrushes.AmberBg;
            ScoreForeground = UiBrushes.AmberFg;
            ResultText = Shorten("не прошли: " + string.Join(", ", r.FailedTargets) + $" · ср. {r.AvgMs:F0} мс", 84);
            ResultBrush = UiBrushes.AmberFg;
        }
        else
        {
            ScoreBackground = UiBrushes.RedBg;
            ScoreForeground = UiBrushes.RedFg;
            ResultText = Shorten(r.FailedTargets.Count > 0
                ? "не прошли: " + string.Join(", ", r.FailedTargets)
                : "ключевые проверки не пройдены", 84);
            ResultBrush = UiBrushes.RedFg;
        }
    }

    private static string Shorten(string text, int max)
    {
        text = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length <= max ? text : text[..(max - 1)] + "…";
    }

    private void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
