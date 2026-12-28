using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Navigation;
using System.Windows.Threading;
using DreddZapret.Core;
using Forms = System.Windows.Forms;
using MediaBrush = System.Windows.Media.Brush;

namespace DreddZapret;

public partial class MainWindow : Window
{
    private readonly AppConfig _cfg = AppConfig.Load();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private Forms.NotifyIcon? _tray;
    private Forms.ToolStripMenuItem? _trayToggle;
    private System.Drawing.Icon? _iconOn, _iconOff;
    private bool _busy, _loading, _exiting;
    private RunState _lastState = (RunState)(-1);
    private ReleaseInfo? _pendingUpdate;
    private CancellationTokenSource? _autoPickCts;
    private readonly DispatcherTimer _watchTimer = new();
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromHours(1) };
    private bool _checking;
    private TestResult? _lastCheck;
    private DateTime _lastCheckAt;
    private List<Issue> _issues = new();
    private int _watchFails;

    // Подписи для выпадающих списков настроек (индексы совпадают с ZapretSettings.*Modes)
    private static readonly string[] GameLabels = { "выкл", "TCP + UDP", "только TCP", "только UDP" };
    private static readonly string[] YtLabels = { "выкл", "ws-fake", "ws-disorder (по умолчанию)", "ws-disorder2" };
    private static readonly string[] IpsetLabels = { "по списку (рекомендуется)", "выкл", "все IP" };

    private readonly IProgress<string> _log;
    private readonly IProgress<string> _status;

    public MainWindow()
    {
        InitializeComponent();
        DnsFix.UsePerevalV4(_cfg.PerevalV4); // «Перевал» включён — проверяем ровно те адреса, что стоят на адаптере
        _log = new Progress<string>(Log);
        _status = new Progress<string>(t => { if (_busy) StateText.Text = t; });
        Loaded += OnLoaded;
        Closing += OnClosing;
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) HideToTray(); };
        _timer.Tick += (_, _) => RefreshState();
        _updateTimer.Tick += async (_, _) => await DailyUpdateCheckAsync();
        _watchTimer.Interval = TimeSpan.FromMinutes(Math.Max(1, _cfg.WatchdogMinutes));
        _watchTimer.Tick += async (_, _) => await WatchdogTickAsync();
        if (string.IsNullOrEmpty(AppInfo.DonateUrl))
            CoffeeBtn.Visibility = DonateBtn.Visibility = Visibility.Collapsed;
        if (string.IsNullOrEmpty(AppInfo.GitHubUrl))
            GitHubBtn.Visibility = Visibility.Collapsed;
        SetupTray();
        ListenForSecondInstance();
    }

    /// <summary>Повторный запуск exe не ругается «уже запущен», а просто показывает это окно.</summary>
    private void ListenForSecondInstance()
    {
#if !UITEST
        var ev = new EventWaitHandle(false, EventResetMode.AutoReset, App.ShowEventName);
        ThreadPool.RegisterWaitForSingleObject(ev, (_, _) => Dispatcher.BeginInvoke(ShowFromTray), null, -1, false);
#endif
    }

    // =============== Инициализация ===============

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        Log($"DreddZapret {Updater.AppVersion} запущен");
        if (App.JustUpdated)
            _tray?.ShowBalloonTip(4000, "DreddZapret", $"Обновлено до версии {Updater.AppVersion} ✓", Forms.ToolTipIcon.Info);

        if (!Paths.CoreInstalled)
        {
            Log("zapret не найден рядом с программой — скачиваю последнюю версию");
            await InstallCoreAsync();
        }

        LoadAll();
        _timer.Start();
        _watchTimer.Start();
        _updateTimer.Start();

        if (!_cfg.FirstRunDone && Paths.CoreInstalled)
        {
            WizServiceSwitch.IsChecked = true;
            WizardOverlay.Visibility = Visibility.Visible;
        }
        else if (_cfg.StartBypassOnLaunch && ZapretRunner.GetState() == RunState.Stopped && Paths.CoreInstalled)
            await StartAsync();
        else if (ZapretRunner.GetState() != RunState.Stopped)
            _ = CheckConnectionAsync();

        if (_cfg.CheckUpdatesOnLaunch && Paths.CoreInstalled)
            _ = CheckUpdatesAsync(silent: true);

        _ = RunDiagnosticsAsync(userAsked: false);
        _ = EnsureTelegramAsync();
        _ = AutoUpdateIpsetAsync();
#if !UITEST
        try { AppShell.EnsureStartMenuLink(); }
        catch (Exception ex) { Log("Не удалось создать ярлык в «Пуске»: " + ex.Message); }
#endif
#if UITEST
        if (Demo) await CheckConnectionAsync();
        if (Environment.GetEnvironmentVariable("ZD_DEMO_SITE") is { Length: > 0 } demoSite)
            ShowSiteResult(demoSite, "Ok");
        if (Environment.GetEnvironmentVariable("ZD_DEMO_DONATE") == "1")
            ShowDonate(DonateReason.Healed);
        if (double.TryParse(Environment.GetEnvironmentVariable("ZD_SCROLL"), out var off))
        {
            await Task.Delay(1500);
            MainScroll.ScrollToVerticalOffset(off);
        }
#endif
    }

    private void LoadAll()
    {
        _loading = true;
        try
        {
            VersionText.Text = $"v{Updater.AppVersion} · zapret {Updater.LocalVersion() ?? "—"}";

            var svcStrategy = ZapretRunner.InstalledServiceStrategy();
            var want = ZapretRunner.ServiceInstalled() && svcStrategy != null ? svcStrategy : _cfg.Strategy;
            RefreshStrategyItems(want);

            GameBox.ItemsSource = GameLabels;
            GameBox.SelectedIndex = Array.IndexOf(ZapretSettings.GameModes, ZapretSettings.ReadGameFilter().Mode);
            GameSwitch.IsChecked = ZapretSettings.ReadGameFilter().Mode != "disabled";

            YtBox.ItemsSource = YtLabels;
            YtBox.SelectedIndex = Array.IndexOf(ZapretSettings.YoutubeWsModes, ZapretSettings.ReadYoutubeWs());

            IpsetBox.ItemsSource = IpsetLabels;
            IpsetBox.SelectedIndex = Array.IndexOf(ZapretSettings.IpsetModes, ZapretSettings.ReadIpset());

            ServiceSwitch.IsChecked = ZapretRunner.ServiceInstalled();
            LaunchSwitch.IsChecked = _cfg.StartBypassOnLaunch;
            RefreshSites();
            WatchSwitch.IsChecked = _cfg.WatchdogEnabled;
            HealSwitch.IsChecked = _cfg.SelfHealEnabled;
        }
        finally { _loading = false; }
        RefreshTg();
        RefreshState(force: true);
    }

    /// <summary>Первая установка: качаем с GitHub, при неудаче предлагаем выбрать архив вручную.</summary>
    private async Task InstallCoreAsync()
    {
        var ok = false;
        await RunBusy("Скачиваю zapret…", async () =>
        {
            try
            {
                var rel = await Updater.GetLatestZapretAsync();
                await Updater.InstallAsync(rel, _log, _status);
                ok = true;
            }
            catch (Exception ex) { Log("Ошибка: " + ex.Message); }
        });
        if (ok) return;

        var answer = MessageBox.Show(this,
            "Не получилось скачать zapret с GitHub (подробности в логе).\n\n" +
            "Если у тебя уже есть архив zapret-discord-youtube (.zip) или распакованная папка — выбери его.\n" +
            "Скачать вручную: github.com/Flowseal/zapret-discord-youtube/releases\n\nВыбрать файл?",
            "DreddZapret", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer == MessageBoxResult.Yes) await InstallFromFileAsync();
    }

    private async Task InstallFromFileAsync()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Архив zapret (.zip) или service.bat из распакованной папки",
            Filter = "zapret (*.zip; service.bat)|*.zip;service.bat|Все файлы|*.*",
        };
        if (dlg.ShowDialog(this) != true) return;
        var path = dlg.FileName;

        var hadService = ZapretRunner.ServiceInstalled();
        await RunBusy("Устанавливаю zapret…", async () =>
        {
            if (hadService) await ZapretRunner.RemoveServicesAsync();
            else await ZapretRunner.StopAllAsync();
            if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                await Updater.InstallFromZipAsync(path, _log);
            else
                await Updater.InstallFromFolderAsync(System.IO.Path.GetDirectoryName(path)!, _log);
        });
        LoadAll();
    }

    private async void InstallFromFile_Click(object sender, RoutedEventArgs e) => await InstallFromFileAsync();

    private string? SelectedStrategy => (StrategyBox.SelectedItem as StrategyItem)?.Name;

    /// <summary>Пересобрать список стратегий со значками последних проверок.</summary>
    private void RefreshStrategyItems(string? select = null)
    {
        select ??= SelectedStrategy;
        var wasLoading = _loading;
        _loading = true;
        try
        {
            var items = Strategies.List().Select(n => StrategyItem.Create(n, _cfg.Scores.GetValueOrDefault(n), this)).ToList();
            StrategyBox.ItemsSource = items;
            StrategyBox.SelectedItem = items.FirstOrDefault(i => i.Name == select) ?? items.FirstOrDefault();
        }
        finally { _loading = wasLoading; }
    }

    /// <summary>Стратегия, которая реально работает сейчас (служба может стоять с другой).</summary>
    private string? RunningStrategy() => ZapretRunner.GetState() switch
    {
        RunState.RunningService => ZapretRunner.InstalledServiceStrategy() ?? SelectedStrategy,
        RunState.RunningProcess => SelectedStrategy,
        _ => null,
    };

    // =============== Состояние ===============

    private void RefreshState(bool force = false)
    {
        if (_busy && !force) return;
        var st = Paths.CoreInstalled ? ZapretRunner.GetState() : RunState.Stopped;
#if UITEST
        if (Demo) st = RunState.RunningProcess;
#endif
        if (st == _lastState && !force) return;
        _lastState = st;

        var on = st != RunState.Stopped;
        SetPowerVisual(on);
        StateText.Text = on ? "Обход работает" : "Выключено";
        StateSubText.Text = st switch
        {
            RunState.RunningService => $"служба · {ZapretRunner.InstalledServiceStrategy() ?? SelectedStrategy}",
            RunState.RunningProcess => SelectedStrategy ?? "",
            _ => "Нажми, чтобы включить",
        };

        if (_tray != null)
        {
            _tray.Icon = on ? _iconOn : _iconOff;
            _tray.Text = on ? "DreddZapret — работает" : "DreddZapret — выключено";
            if (_trayToggle != null) _trayToggle.Text = on ? "Выключить" : "Включить";
        }
    }

    private void SetBusy(bool busy, string? text = null)
    {
        _busy = busy;
        foreach (var c in new Control[] { PowerBtn, StrategyBox, AutoPickBtn, FullPickBtn, ServiceSwitch, LaunchSwitch,
                     GameBox, GameSwitch, YtBox, IpsetBox, CheckUpdBtn, IpsetUpdBtn, RemoveBtn, UpdateNowBtn, AppUpdateNowBtn, FromFileBtn, CheckConnBtn, DiagBtn, SiteCheckBtn, SiteAddBtn, DiscordCacheBtn, TgSwitch, TgConnectBtn, UninstallBtn })
            c.IsEnabled = !busy;
        if (busy)
        {
            StateText.Text = text ?? "Подождите…";
            StateSubText.Text = "";
            Progress.Visibility = Visibility.Visible;
            Progress.IsIndeterminate = true;
        }
        else
        {
            Progress.Visibility = Visibility.Collapsed;
            RefreshState(force: true);
        }
    }

    private async Task<bool> RunBusy(string text, Func<Task> action)
    {
        if (_busy) return false;
        SetBusy(true, text);
        try { await action(); return true; }
        catch (Exception ex)
        {
            Log("Ошибка: " + ex.Message);
            // RunBusy ещё занят — диалог с переустановкой покажем, когда освободится
            if (CoreIntegrity.LooksLikeAvDamage(ex) && CoreIntegrity.Damaged)
                _ = Dispatcher.BeginInvoke(new Action(() => _ = OfferReinstallAsync()));
            else
                MessageBox.Show(this, ex.Message, "DreddZapret", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        finally { SetBusy(false); }
    }

    // =============== Старт / стоп ===============

    private async Task StartAsync()
    {
        var s = SelectedStrategy;
        if (s == null) { Log("Нет стратегий — zapret не установлен?"); return; }
        var asService = ServiceSwitch.IsChecked == true;
        var ok = await RunBusy("Запускаю…", async () =>
        {
            await ZapretRunner.StopAllAsync();
            await Task.Run(() =>
            {
                if (asService) ZapretRunner.InstallService(s);
                else ZapretRunner.StartProcess(s);
            });
            Log($"Включено: {s}" + (asService ? " (служба)" : ""));
        });
        if (ok && !_exiting)
        {
            _watchFails = 0;
            await Task.Delay(2000);
            await CheckConnectionAsync();
        }
    }

    private async Task StopAsync()
    {
        await RunBusy("Останавливаю…", async () =>
        {
            await ZapretRunner.StopAllAsync();
            Log("Выключено");
        });
        SetDots(null, null);
        ConnText.Text = "обход выключен";
    }

    private async Task RestartIfRunningAsync()
    {
        if (ZapretRunner.GetState() != RunState.Stopped)
        {
            Log("Перезапуск с новыми параметрами…");
            await StartAsync();
        }
    }

    private async void Power_Click(object sender, RoutedEventArgs e) => await ToggleAsync();

    private async Task ToggleAsync()
    {
        if (ZapretRunner.GetState() == RunState.Stopped) await StartAsync();
        else await StopAsync();
    }

    private async void Strategy_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || SelectedStrategy == null) return;
        _cfg.Strategy = SelectedStrategy;
        _cfg.Save();
        await RestartIfRunningAsync();
    }

    private async void Service_Click(object sender, RoutedEventArgs e)
    {
        if (ServiceSwitch.IsChecked == true)
        {
            await StartAsync(); // StartAsync ставит службу, раз переключатель включён
            if (!ZapretRunner.ServiceInstalled()) ServiceSwitch.IsChecked = false;
        }
        else
        {
            var wasOn = ZapretRunner.GetState() != RunState.Stopped;
            await RunBusy("Удаляю службу…", async () =>
            {
                await ZapretRunner.RemoveServicesAsync();
                Log("Служба удалена");
            });
            if (wasOn) await StartAsync(); // продолжаем работать обычным процессом
        }
    }

    private void Launch_Click(object sender, RoutedEventArgs e)
    {
        _cfg.StartBypassOnLaunch = LaunchSwitch.IsChecked == true;
        _cfg.Save();
    }

    private void Watch_Click(object sender, RoutedEventArgs e)
    {
        _cfg.WatchdogEnabled = WatchSwitch.IsChecked == true;
        _cfg.Save();
        _watchFails = 0;
    }

    private void Heal_Click(object sender, RoutedEventArgs e)
    {
        _cfg.SelfHealEnabled = HealSwitch.IsChecked == true;
        _cfg.Save();
    }

    private async void Setting_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        try
        {
            if (sender == GameBox && GameBox.SelectedIndex >= 0)
            {
                ZapretSettings.WriteGameMode(ZapretSettings.GameModes[GameBox.SelectedIndex]);
                GameSwitch.IsChecked = GameBox.SelectedIndex > 0;
            }
            else if (sender == YtBox && YtBox.SelectedIndex >= 0)
                ZapretSettings.WriteYoutubeWs(ZapretSettings.YoutubeWsModes[YtBox.SelectedIndex]);
            else if (sender == IpsetBox && IpsetBox.SelectedIndex >= 0)
            {
                var target = ZapretSettings.IpsetModes[IpsetBox.SelectedIndex];
                if (target == "loaded" && !ZapretSettings.IpsetBackupExists && ZapretSettings.ReadIpset() != "loaded")
                {
                    // списка нет — просто скачиваем свежий, это и есть режим «по списку»
                    await RunBusy("Скачиваю список IP…", async () =>
                    {
                        await Updater.UpdateIpsetAsync();
                        Log("ipset-all.txt скачан, IPSet: по списку");
                    });
                    _loading = true;
                    IpsetBox.SelectedIndex = Array.IndexOf(ZapretSettings.IpsetModes, ZapretSettings.ReadIpset());
                    _loading = false;
                    await RestartIfRunningAsync();
                    return;
                }
                var err = ZapretSettings.WriteIpset(target);
                if (err != null)
                {
                    Log(err);
                    _loading = true;
                    IpsetBox.SelectedIndex = Array.IndexOf(ZapretSettings.IpsetModes, ZapretSettings.ReadIpset());
                    _loading = false;
                    return;
                }
            }
        }
        catch (Exception ex) { Log("Ошибка: " + ex.Message); return; }
        await RestartIfRunningAsync();
    }

    // =============== Автоподбор ===============

    private async void AutoPick_Click(object sender, RoutedEventArgs e)
    {
        // во время автоподбора кнопка работает как «Остановить»
        if (_autoPickCts is { IsCancellationRequested: false } && _busy)
        {
            _autoPickCts.Cancel();
            AutoPickBtn.IsEnabled = false;
            AutoPickBtn.Content = "Останавливаю…";
            return;
        }
        await AutoPickAsync(ask: true);
    }

    private async void FullPick_Click(object sender, RoutedEventArgs e) => await AutoPickAsync(ask: true, full: true);

    /// <summary>Quick — до первой рабочей, Full — все и лучшая, Heal — то же, что Quick, но без вопросов и только «работает всё».</summary>
    private enum PickMode { Quick, Full, Heal }

    /// <summary>Текущий подбор: при выходе ждём, пока он вернёт службу на место.</summary>
    private Task? _pickTask;

    /// <summary>Подобрать стратегию по кнопке: предупредить, перебрать, включить, объяснить неудачу.</summary>
    private async Task<TestResult?> AutoPickAsync(bool ask, bool full = false)
    {
        var all = Strategies.List();
        if (all.Count == 0 || _busy) return null;
        var minutes = all.Count * 9 / 60 + 1;
        if (ask && MessageBox.Show(this,
                (full
                    ? $"Проверю все {all.Count} стратегий по очереди и выберу лучшую (≈{minutes} мин).\n"
                    : $"Начну с тех, что уже работали, и остановлюсь на первой рабочей. В худшем случае проверю все {all.Count} (≈{minutes} мин).\n") +
                "Интернет в это время будет «моргать». Поехали?",
                "Автоподбор", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return null;

        // VPN делает результаты автоподбора бессмысленными — предупреждаем заранее
        await RunDiagnosticsAsync(userAsked: false);
        var vpn = _issues.FirstOrDefault(i => i.IsVpn);
        if (vpn != null && MessageBox.Show(this,
                $"{vpn.Title}.\n\n{vpn.Hint}\n\nВсё равно запустить автоподбор?",
                "Автоподбор", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return null;
        if (_busy) return null; // пока шла диагностика, мог начаться другой подбор

        var pick = PickAsync(full ? all : SelfHeal.Order(all, _cfg.Scores), full ? PickMode.Full : PickMode.Quick);
        _pickTask = pick;
        var (best, cancelled) = await pick;
        if (cancelled) return null;

        if (best == null)
        {
            MessageBox.Show(this,
                "Ни одна стратегия не открыла Discord и YouTube.\n\n" +
                "Что можно попробовать:\n" +
                "• выключить VPN / прокси, если он запущен\n" +
                "• нажать «Обновить списки IP» и повторить\n" +
                "• в настройках поставить IPSet → «все IP»\n" +
                "• проверить, не запущен ли другой обход (GoodbyeDPI и т.п.)",
                "Автоподбор", MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }

        return best;
    }

    /// <summary>
    /// Проверить стратегии и включить найденную. Не нашлась или остановили — вернуть всё как было.
    /// Вопросов не задаёт: их задаёт тот, кто вызвал.
    /// </summary>
    private async Task<(TestResult? Best, bool Cancelled)> PickAsync(IReadOnlyList<string> list, PickMode mode)
    {
        var prevState = ZapretRunner.GetState();
        var hadService = ZapretRunner.ServiceInstalled();
        var prevStrategy = (hadService ? ZapretRunner.InstalledServiceStrategy() : null) ?? SelectedStrategy;

        _autoPickCts = new CancellationTokenSource();
        SetBusy(true, mode == PickMode.Heal ? "Чиню связь…" : "Подбираю стратегию…");
        AutoPickBtn.Content = "■ Остановить";
        AutoPickBtn.IsEnabled = true;
        Progress.IsIndeterminate = false;
        SetDots(null, null);
        ConnText.Text = mode == PickMode.Heal ? "связь отвалилась — ищу рабочую стратегию…" : "идёт автоподбор…";
        var progress = new Progress<double>(v =>
        {
            if (!_busy) return; // последний отчёт может прийти, когда всё уже закончилось
            Progress.Value = v * 100;
            StateSubText.Text = $"{Math.Min(list.Count, (int)Math.Round(v * list.Count) + 1)} из {list.Count}";
        });
        TestResult? best = null;
        var cancelled = false;
        try
        {
            if (hadService) await ZapretRunner.RemoveServicesAsync(); // служба мешает тестам
            var results = await Tester.RunAllAsync(list, _log, progress, _autoPickCts.Token, stopAtFirst: mode != PickMode.Full);

            best = results.FirstOrDefault();
            if (best != null && (mode == PickMode.Heal ? !best.AllWork : best.Ok == 0)) best = null;

            // с подключённым VPN замеры неверные — не портим ими сохранённые результаты
            if (VpnOn) Log("Включён VPN — результаты этого прогона не сохраняю");
            // самолечение не помогло — возможно, лежит сам Discord или YouTube: стратегии в этом не виноваты
            else if (mode != PickMode.Heal || best != null)
                foreach (var r in results) _cfg.Remember(r);

            if (mode == PickMode.Full)
            {
                Log("—— Топ-5 ——");
                foreach (var r in results.Take(5))
                    Log($"  {r.Ok}/{r.Total}  {r.AvgMs,5:0} мс  {r.Strategy}");
            }

            if (best == null)
            {
                Log("Ни одна стратегия не прошла проверку.");
                if (mode != PickMode.Heal && results.All(r => r.StartFailed) && CoreIntegrity.Damaged)
                    _ = Dispatcher.BeginInvoke(new Action(() => _ = OfferReinstallAsync()));
            }
            else
            {
                Log($"Выбрана: {best.Strategy}");
                _cfg.Strategy = best.Strategy;
            }
            _cfg.Save();
            RefreshStrategyItems(best?.Strategy);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            Log("Подбор остановлен");
            await ZapretRunner.StopAllAsync(); // гасим стратегию, которая тестировалась в момент отмены
        }
        catch (Exception ex) { best = null; Log("Ошибка подбора: " + ex.Message); }
        finally
        {
            _autoPickCts = null;
            AutoPickBtn.Content = "⚡ Автоподбор";
            SetBusy(false);
        }

        if (best != null && !cancelled)
        {
            await StartAsync();
            return (best, false);
        }
        if (cancelled) ConnText.Text = "подбор остановлен";
        await RestoreBeforeAutoPickAsync(prevState, hadService, prevStrategy);
        return (null, cancelled);
    }

    /// <summary>Подбор не удался или остановлен: вернуть прежнюю стратегию, службу и состояние «вкл/выкл».</summary>
    private async Task RestoreBeforeAutoPickAsync(RunState prevState, bool hadService, string? prevStrategy)
    {
        if (prevState == RunState.Stopped && !hadService) return;
        if (_exiting && !hadService) return; // выходим — обычный процесс всё равно пришлось бы гасить
        RefreshStrategyItems(prevStrategy);
        ServiceSwitch.IsChecked = hadService;
        Log($"Возвращаю как было: {prevStrategy}" + (hadService ? " (служба)" : ""));
        await StartAsync();
        if (prevState == RunState.Stopped) await StopAsync(); // служба стояла, но обход был выключен
    }

    // =============== Игры ===============

    private async void GameSwitch_Click(object sender, RoutedEventArgs e)
    {
        var mode = GameSwitch.IsChecked == true ? "all" : "disabled";
        try { ZapretSettings.WriteGameMode(mode); }
        catch (Exception ex) { Log("Не удалось сохранить: " + ex.Message); return; }
        _loading = true;
        GameBox.SelectedIndex = Array.IndexOf(ZapretSettings.GameModes, mode);
        _loading = false;
        Log(mode == "all" ? "Обход для игр включён" : "Обход для игр выключен");
        await RestartIfRunningAsync();
    }

    // =============== «Поддержать» — редко и только когда программа помогла ===============

    /// <summary>Самолечение сработало, но человек ещё не открывал окно.</summary>
    private bool _healedUnseen;

    /// <summary>Показать плашку, если пора. Только в открытом окне и только когда всё работает.</summary>
    private void MaybeShowDonate()
    {
        if (string.IsNullOrEmpty(AppInfo.DonateUrl) || !IsVisible || WindowState == WindowState.Minimized) return;
        if (_busy || VpnOn || _lastCheck is not { Strategy.Length: > 0, AllWork: true }) return;
        if (WizardOverlay.Visibility == Visibility.Visible || DonateBanner.Visibility == Visibility.Visible) return;

        var reason = DonatePrompt.Pick(_cfg, _healedUnseen, DateTime.Now);
        _healedUnseen = false;
        if (reason == DonateReason.None) return;
        _cfg.DonateShownAt = DateTime.Now;
        _cfg.Save();
        ShowDonate(reason);
    }

    private void ShowDonate(DonateReason reason)
    {
        (DonateIcon.Text, DonateTitle.Text, DonateText.Text) = reason == DonateReason.Healed
            ? ("🔧", "Связь починена", "Стратегия перестала работать, и я сам нашёл другую. ")
            : ("🎉", "Мы уже давно вместе", "DreddZapret помогает тебе больше двух недель. ");
        DonateText.Text += "Программа бесплатная и без рекламы, я делаю её один по вечерам. Если выручила — можно угостить кофе, это помогает выпускать обновления ♥";
        DonateBanner.Visibility = Visibility.Visible;
    }

    private void DonateAlready_Click(object sender, RoutedEventArgs e)
    {
        _cfg.Donated = true;
        _cfg.Save();
        DonateBanner.Visibility = Visibility.Collapsed;
        Log("Спасибо за поддержку ♥ Больше не напоминаю");
    }

    private void DonateBanner_Click(object sender, RoutedEventArgs e)
    {
        DonateBanner.Visibility = Visibility.Collapsed;
        OpenUrl(AppInfo.DonateUrl);
    }

    private void DonateBannerClose_Click(object sender, RoutedEventArgs e) => DonateBanner.Visibility = Visibility.Collapsed;

    // =============== Мастер первого запуска ===============

    private async void WizardGo_Click(object sender, RoutedEventArgs e)
    {
        WizardOverlay.Visibility = Visibility.Collapsed;
        ServiceSwitch.IsChecked = WizServiceSwitch.IsChecked == true;
        _cfg.FirstRunDone = true;
        _cfg.WatchdogEnabled = true;
        WatchSwitch.IsChecked = true;
        _cfg.Save();

        var best = await AutoPickAsync(ask: false);
        if (best != null)
        {
            var (d, dt) = best.Group(Tester.Discord);
            var (y, yt) = best.Group(Tester.YouTube);
            MessageBox.Show(this,
                $"Готово! Обход включён.\n\nСтратегия: {best.Strategy}\n" +
                $"Discord: {d}/{dt}   YouTube: {y}/{yt}\n\n" +
                (ServiceSwitch.IsChecked == true ? "Обход будет запускаться вместе с Windows. " : "") +
                "Окно можно закрыть — я останусь в трее.",
                "DreddZapret", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void WizardSkip_Click(object sender, RoutedEventArgs e)
    {
        WizardOverlay.Visibility = Visibility.Collapsed;
        _cfg.FirstRunDone = true;
        _cfg.Save();
    }

    // =============== Проверка связи и сторож ===============

    private async void CheckConn_Click(object sender, RoutedEventArgs e) => await CheckConnectionAsync();

    private async Task<TestResult?> CheckConnectionAsync()
    {
        if (_checking || _busy) return null;
#if UITEST
        if (Demo)
        {
            SetDots(true, true);
            ConnText.Text = "проверено в 21:40 · 142 мс · всё работает";
            return null;
        }
#endif
        _checking = true;
        CheckConnBtn.IsEnabled = false;
        ConnText.Text = "проверяю…";
        DiscordDot.Fill = YouTubeDot.Fill = (MediaBrush)FindResource("Muted");
        try
        {
            var running = RunningStrategy();
            var r = await Tester.TestOnceAsync(running ?? "");
            _lastCheck = r;
            _lastCheckAt = DateTime.Now;
            SetDots(r.Works(Tester.Discord), r.Works(Tester.YouTube));

            var down = new[] { Tester.Discord, Tester.YouTube }.Where(g => !r.Works(g)).ToList();
            ConnText.Text = (running == null ? "без обхода · " : "") +
                            $"проверено в {DateTime.Now:HH:mm}" +
                            (r.Ok > 0 ? $" · {r.AvgMs:0} мс" : "") +
                            (down.Count == 0 ? " · всё работает" : $" · не работает: {string.Join(", ", down)}");
            ConnText.ToolTip = string.Join(Environment.NewLine, r.Targets.Select(t => $"{(t.Ok ? "✓" : "✗")}  {t.Name}" + (t.Ok ? $" — {t.Ms:0} мс" : t.Error != null ? $" — {t.Error}" : "")));
            if (VpnOn) ConnText.Text += " · включён VPN — результат неточный";
            else if (down.Count > 0 && running != null)
                ConnText.Text += " — попробуй «Автоподбор»";

            if (running != null && !VpnOn)
            {
                _cfg.Remember(r);
                _cfg.Save();
                if (!StrategyBox.IsDropDownOpen) RefreshStrategyItems();
                if (r.AllWork && _cfg.WorkingSince == default) { _cfg.WorkingSince = DateTime.Now; _cfg.Save(); }
                MaybeShowDonate();
            }
            return r;
        }
        finally
        {
            _checking = false;
            CheckConnBtn.IsEnabled = !_busy;
        }
    }

    /// <summary>Зелёный — работает, красный — нет, серый — не проверяли.</summary>
    private void SetDots(bool? discord, bool? youtube)
    {
        MediaBrush Pick(bool? works) =>
            works == null ? (MediaBrush)FindResource("Off")
            : works.Value ? (MediaBrush)FindResource("Ok")
            : (MediaBrush)FindResource("Bad");
        DiscordDot.Fill = Pick(discord);
        YouTubeDot.Fill = Pick(youtube);
    }

    private async Task WatchdogTickAsync()
    {
        if (!_cfg.WatchdogEnabled || _busy || ZapretRunner.GetState() == RunState.Stopped) return;
        var r = await CheckConnectionAsync();
        if (r == null) return;

        if (r.AllWork) { _watchFails = 0; SetWatchInterval(); return; }

        _watchFails++;
        SetWatchInterval();
        Log($"Сторож: связь не в порядке ({r.Failed})");
        // две неудачи подряд, чтобы не дёргать из-за разового сбоя сети
        if (_watchFails < 2) return;
        if (_cfg.SelfHealEnabled) await HealAsync();
        else if (_watchFails == 2) NotifyBroken();
    }

    /// <summary>После первого сбоя перепроверяем через минуту, а не через полный интервал.</summary>
    private void SetWatchInterval()
    {
        var want = TimeSpan.FromMinutes(_watchFails == 1 ? 1 : Math.Max(1, _cfg.WatchdogMinutes));
        if (_watchTimer.Interval != want) _watchTimer.Interval = want;
    }

    /// <summary>Не раньше этого времени можно лечить снова: неудачное лечение не должно моргать связью по кругу.</summary>
    private DateTime _healAfter;

    /// <summary>Связь отвалилась: тихо найти рабочую стратегию среди тех, что работали раньше или ещё не проверялись.</summary>
    private async Task HealAsync()
    {
        if (DateTime.Now < _healAfter) return;
        if (SelfHeal.FullscreenBusy()) { Log("Самолечение: на экране игра или видео — подожду"); return; }
        if (!await SelfHeal.InternetAliveAsync()) { Log("Самолечение: нет интернета, стратегия ни при чём"); return; }
        await RunDiagnosticsAsync(userAsked: false);
        if (_issues.Any(i => i.IsVpn)) { Log("Самолечение: включён VPN, проверка неточная — ничего не трогаю"); return; }
        // пока проверяли, человек мог сам что-то нажать или запустить игру
        if (_busy || _exiting || !_cfg.SelfHealEnabled || SelfHeal.FullscreenBusy()
            || ZapretRunner.GetState() == RunState.Stopped) return;

        _healAfter = DateTime.Now.AddHours(3);
        var candidates = SelfHeal.Candidates(Strategies.List(), _cfg.Scores, RunningStrategy());
        if (candidates.Count == 0) { NotifyBroken(); return; }

        Log($"Самолечение: пробую {candidates.Count} стратегий");
        var pick = PickAsync(candidates, PickMode.Heal);
        _pickTask = pick;
        var (best, cancelled) = await pick;
        if (cancelled || _exiting) return;
        if (best == null) { NotifyBroken(); return; }

        _healAfter = default;
        _healedUnseen = true;
        MaybeShowDonate();
        _tray?.ShowBalloonTip(8000, "DreddZapret — связь починена",
            $"Прежняя стратегия перестала работать, я переключил на «{best.Strategy}».", Forms.ToolTipIcon.Info);
    }

    private void NotifyBroken()
    {
        _tray?.ShowBalloonTip(8000, "DreddZapret — что-то отвалилось",
                "Discord или YouTube перестали открываться. Нажми, чтобы открыть программу и запустить «Автоподбор».",
                Forms.ToolTipIcon.Warning);
    }

#if UITEST
    /// <summary>Демо-режим для скриншотов README (только тестовая сборка).</summary>
    private static bool Demo => Environment.GetEnvironmentVariable("ZD_DEMO") == "1";
#endif

    // =============== Анимация кнопки ===============

    private bool? _powerOn;

    /// <summary>Плавная смена цвета и «дыхание» вокруг кнопки, пока обход работает.</summary>
    private void SetPowerVisual(bool on)
    {
        if (_powerOn == on) return;
        _powerOn = on;
        var target = ((SolidColorBrush)FindResource(on ? "Ok" : "Off")).Color;
        var from = (PowerBtn.Background as SolidColorBrush)?.Color ?? target;
        var brush = new SolidColorBrush(from);
        PowerBtn.Background = brush;
        brush.BeginAnimation(SolidColorBrush.ColorProperty,
            new System.Windows.Media.Animation.ColorAnimation(target, TimeSpan.FromMilliseconds(350)));

        if (on)
        {
            var dur = TimeSpan.FromSeconds(2.2);
            var ease = new System.Windows.Media.Animation.SineEase();
            PowerPulse.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.35, 0, dur)
                { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever, EasingFunction = ease });
            var scale = new System.Windows.Media.Animation.DoubleAnimation(1.0, 1.28, dur)
                { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever, EasingFunction = ease };
            PulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, scale);
            PulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, scale);
        }
        else
        {
            PowerPulse.BeginAnimation(OpacityProperty, null);
            PowerPulse.Opacity = 0;
            PulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            PulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        }
    }

    // =============== Мои сайты ===============

    private void RefreshSites()
    {
        var sites = Paths.CoreInstalled ? UserSites.Read() : new List<string>();
        SiteList.ItemsSource = sites;
        SiteEmpty.Visibility = sites.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowSiteResult(string text, string brushKey)
    {
        SiteResult.Text = text;
        SiteResult.Foreground = (MediaBrush)FindResource(brushKey);
        SiteResult.Visibility = Visibility.Visible;
    }

    private string? ReadSiteInput()
    {
        var domain = UserSites.Normalize(SiteInput.Text);
        if (domain == null)
            ShowSiteResult("Это не похоже на адрес сайта. Пример: rutracker.org", "Warn");
        return domain;
    }

    private async void SiteInput_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter) await CheckSiteAsync();
    }

    private async void SiteCheck_Click(object sender, RoutedEventArgs e) => await CheckSiteAsync();

    private async Task CheckSiteAsync()
    {
        var domain = ReadSiteInput();
        if (domain == null) return;
        SiteCheckBtn.IsEnabled = false;
        ShowSiteResult($"Проверяю {domain}…", "Muted");
        try
        {
            var on = ZapretRunner.GetState() != RunState.Stopped;
            var inLists = UserSites.Read().Contains(domain) || UserSites.InGeneralList(domain);
            var (ok, ms, detail) = await UserSites.CheckAsync(domain);
            if (ok)
                ShowSiteResult($"✓ {domain} открывается ({ms:0} мс)" + (inLists ? " · уже в обходе" : ""), "Ok");
            else if (!on)
                ShowSiteResult($"✗ {domain} не открывается ({detail}). Обход сейчас выключен — включи его и проверь ещё раз.", "Bad");
            else if (!inLists)
                ShowSiteResult($"✗ {domain} не открывается ({detail}). Нажми «Добавить» — включу обход и для него.", "Bad");
            else
                ShowSiteResult($"✗ {domain} не открывается ({detail}), хотя он уже в обходе. Попробуй «Автоподбор» или IPSet → «все IP».", "Bad");
            if (VpnOn) SiteResult.Text += Environment.NewLine + "⚠ Включён VPN — результат неточный, проверь без него.";
            Log($"Сайт {domain}: {(ok ? "открывается" : "не открывается — " + detail)}");
        }
        finally { SiteCheckBtn.IsEnabled = !_busy; }
    }

    private bool VpnOn => _issues.Any(i => i.Id == "vpn-fakeip");

    private async void SiteAdd_Click(object sender, RoutedEventArgs e)
    {
        var domain = ReadSiteInput();
        if (domain == null) return;
        if (UserSites.Read().Contains(domain)) { ShowSiteResult($"{domain} уже в твоём списке", "Muted"); return; }
        if (UserSites.InGeneralList(domain))
        {
            ShowSiteResult($"{domain} уже есть в общем списке zapret — добавлять не нужно", "Muted");
            return;
        }

        try { UserSites.Add(domain); }
        catch (Exception ex) { ShowSiteResult("Не удалось сохранить: " + ex.Message, "Bad"); return; }
        Log($"Добавлен сайт: {domain}");
        SiteInput.Text = "";
        RefreshSites();

        if (ZapretRunner.GetState() == RunState.Stopped)
        {
            ShowSiteResult($"{domain} добавлен. Включи обход, чтобы он заработал.", "Ok");
            return;
        }
        ShowSiteResult($"{domain} добавлен, перезапускаю обход…", "Muted");
        await StartAsync(); // списки читаются при старте winws
        var (ok, ms, detail) = await UserSites.CheckAsync(domain);
        ShowSiteResult(ok
            ? $"✓ {domain} добавлен и открывается ({ms:0} мс)"
            : $"{domain} добавлен, но пока не открывается ({detail}). Попробуй «Автоподбор» или IPSet → «все IP». " +
              "Если не поможет — сайт, скорее всего, заблокирован по IP, тут zapret бессилен.",
            ok ? "Ok" : "Warn");
        if (VpnOn) SiteResult.Text += Environment.NewLine + "⚠ Включён VPN — результат неточный, проверь без него.";
    }

    private async void SiteRemove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string domain) return;
        UserSites.Remove(domain);
        Log($"Убран сайт: {domain}");
        RefreshSites();
        SiteResult.Visibility = Visibility.Collapsed;
        await RestartIfRunningAsync();
    }

    // =============== Telegram (TG WS Proxy) ===============

    private void RefreshTg()
    {
        var installed = TelegramProxy.Installed;
        var running = installed && TelegramProxy.IsRunning();
        var wasLoading = _loading;
        _loading = true;
        TgSwitch.IsChecked = _cfg.TelegramEnabled;
        _loading = wasLoading;

        TgButtons.Visibility = _cfg.TelegramEnabled && installed ? Visibility.Visible : Visibility.Collapsed;
        if (!_cfg.TelegramEnabled)
        {
            TgStatus.Text = installed ? "Выключено" : "Скачаю TG WS Proxy (≈21 МБ) и подключу Telegram";
            TgStatus.Foreground = (MediaBrush)FindResource("Muted");
        }
        else if (running)
        {
            TgStatus.Text = $"Работает · {TelegramProxy.Address()} · TG WS Proxy {TelegramProxy.LocalVersion()}";
            TgStatus.Foreground = (MediaBrush)FindResource("Ok");
        }
        else
        {
            TgStatus.Text = TelegramProxy.ForeignRunning()
                ? "Запущен другой TG WS Proxy — закрой его, чтобы управлять отсюда"
                : "Не запущен — выключи и включи переключатель";
            TgStatus.Foreground = (MediaBrush)FindResource("Warn");
        }
    }

    /// <summary>При запуске программы: включённый Telegram должен работать.</summary>
    private async Task EnsureTelegramAsync()
    {
        if (!_cfg.TelegramEnabled || !TelegramProxy.Installed) { RefreshTg(); return; }
        try
        {
            if (!TelegramProxy.IsRunning() && !TelegramProxy.ForeignRunning())
            {
                await TelegramProxy.StartAsync();
                Log("TG WS Proxy запущен");
            }
        }
        catch (Exception ex) { Log("Telegram: " + ex.Message); }
        RefreshTg();
    }

    private async void TgSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (TgSwitch.IsChecked == true) await EnableTelegramAsync();
        else await DisableTelegramAsync();
        RefreshTg();
    }

    private async Task EnableTelegramAsync()
    {
        if (TelegramProxy.ForeignRunning())
        {
            MessageBox.Show(this,
                "У тебя уже запущен TG WS Proxy, скачанный отдельно, — значит, Telegram уже ускорен.\n\n" +
                "Если хочешь управлять им отсюда — закрой тот (правый клик по его значку в трее → «Выход») и включи переключатель ещё раз.",
                "Telegram", MessageBoxButton.OK, MessageBoxImage.Information);
            TgSwitch.IsChecked = false;
            return;
        }

        if (!TelegramProxy.Installed && MessageBox.Show(this,
                "Скачаю TG WS Proxy с GitHub (Flowseal/tg-ws-proxy, ≈21 МБ) — это бесплатный прокси с открытым кодом от автора zapret-discord-youtube.\n\n" +
                "Он поднимет на компьютере локальный прокси для Telegram Desktop и будет запускаться вместе с Windows. Сторонних серверов нет.\n\n" +
                "Некоторые антивирусы по ошибке ругаются на него (так бывает с программами на Python) — если удалит, добавь папку «tgws» в исключения.\n\nСкачать и включить?",
                "Telegram без VPN", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            TgSwitch.IsChecked = false;
            return;
        }

        var ok = await RunBusy("Включаю Telegram…", async () =>
        {
            if (!TelegramProxy.Installed) await TelegramProxy.InstallOrUpdateAsync(_log, _status);
            await TelegramProxy.StartAsync();
            TelegramProxy.SetAutostart(true);
            Log($"Telegram: TG WS Proxy работает на {TelegramProxy.Address()}");
        });
        if (!ok) { TgSwitch.IsChecked = false; return; }

        _cfg.TelegramEnabled = true;
        _cfg.Save();
        RefreshTg();
        if (OpenTelegramLink())
            MessageBox.Show(this,
                "Открыл Telegram — нажми в нём «Подключить прокси» (или «Включить»).\n\n" +
                "Это нужно один раз. Дальше прокси работает сам, в том числе после перезагрузки.\n\n" +
                "Если Telegram не открылся — нажми «Скопировать ссылку», отправь её себе в «Избранное» и нажми на неё.",
                "Telegram без VPN", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async Task DisableTelegramAsync()
    {
        var ok = await RunBusy("Выключаю Telegram-прокси…", async () =>
        {
            await TelegramProxy.StopAsync();
            TelegramProxy.SetAutostart(false);
            Log("Telegram: TG WS Proxy остановлен");
        });
        if (!ok) { TgSwitch.IsChecked = true; return; }
        _cfg.TelegramEnabled = false;
        _cfg.Save();
        MessageBox.Show(this,
            "Прокси для Telegram выключен.\n\n" +
            "Не забудь выключить его и в самом Telegram: Настройки → Продвинутые настройки → Тип соединения → «Без прокси». Иначе Telegram не подключится.",
            "Telegram", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>Открыть tg://proxy — Telegram сам предложит добавить прокси. false — если ссылку открыть некому.</summary>
    private bool OpenTelegramLink()
    {
        try
        {
            Process.Start(new ProcessStartInfo(TelegramProxy.Link()) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Log("Не удалось открыть Telegram: " + ex.Message);
            CopyTelegramLink();
            MessageBox.Show(this,
                "Не нашёл Telegram Desktop на этом компьютере.\n\nСсылка на прокси скопирована — отправь её себе в «Избранное» в Telegram и нажми на неё.",
                "Telegram", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
    }

    private void CopyTelegramLink()
    {
        try { Clipboard.SetText(TelegramProxy.Link()); Log("Ссылка на прокси Telegram скопирована"); }
        catch (Exception ex) { Log("Не удалось скопировать: " + ex.Message); }
    }

    private void TgConnect_Click(object sender, RoutedEventArgs e) => OpenTelegramLink();

    private async void TgCopy_Click(object sender, RoutedEventArgs e)
    {
        CopyTelegramLink();
        TgCopyBtn.Content = "Скопировано ✓";
        await Task.Delay(2000);
        TgCopyBtn.Content = "Скопировать ссылку";
    }

    // =============== Кэш Discord ===============

    private async void DiscordCache_Click(object sender, RoutedEventArgs e) => await ClearDiscordCacheAsync();

    private async Task ClearDiscordCacheAsync()
    {
        if (MessageBox.Show(this,
                "Закрою Discord и удалю его кэш (Cache, Code Cache, GPUCache).\n" +
                "Помогает, если Discord висит на загрузке или «Checking for updates…». Переписка и настройки не пострадают.\n\nПродолжить?",
                "Очистить кэш Discord", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var lines = await Task.Run(DiscordCache.Clear);
        if (lines.Count == 0) Log("Discord не найден");
        foreach (var l in lines) Log(l);
        if (lines.Count > 0) Log("Готово — запусти Discord заново");
    }

    // =============== Антивирус повредил zapret ===============

    private IEnumerable<Issue> CoreIssues()
    {
        var problems = CoreIntegrity.Problems();
        if (problems.Count == 0) yield break;
        yield return new Issue
        {
            Id = "core-damaged", Level = IssueLevel.Error,
            Title = "Антивирус повредил zapret",
            Hint = "Не хватает: " + string.Join(", ", problems) + ". " + CoreIntegrity.ExclusionHint.Replace("\n", " "),
            FixLabel = "Переустановить",
            Fix = ReinstallCoreCoreAsync,
        };
    }

    private bool _offeringReinstall;

    /// <summary>Понятное окно вместо «не удалось прочитать команду winws» + переустановка в один клик.</summary>
    private async Task OfferReinstallAsync()
    {
        if (_offeringReinstall || _busy) return;
        var problems = CoreIntegrity.Problems();
        if (problems.Count == 0) return;
        _offeringReinstall = true;
        try
        {
            if (MessageBox.Show(this,
                    "Похоже, антивирус повредил zapret: не хватает " + string.Join(", ", problems) + ".\n\n" +
                    "Антивирусы часто считают zapret «хакерской утилитой», хотя вирусов в нём нет (открытый код на GitHub).\n\n" +
                    CoreIntegrity.ExclusionHint + "\n\nПереустановить zapret сейчас?",
                    "Антивирус повредил zapret", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            if (await RunBusy("Переустанавливаю zapret…", ReinstallCoreCoreAsync))
                MessageBox.Show(this, "Готово, zapret переустановлен ✓", "DreddZapret", MessageBoxButton.OK, MessageBoxImage.Information);
            await RunDiagnosticsAsync(userAsked: false);
        }
        finally { _offeringReinstall = false; }
    }

    /// <summary>Скачать zapret заново (пользовательские списки сохраняются) и проверить, что антивирус не съел его снова.</summary>
    private async Task ReinstallCoreCoreAsync()
    {
        var wasOn = ZapretRunner.GetState() != RunState.Stopped;
        var hadService = ZapretRunner.ServiceInstalled();

        var rel = await Updater.GetLatestZapretAsync();
        await Updater.InstallAsync(rel, _log, _status, StopForInstallAsync);
        await Task.Delay(1500); // антивирус проверяет новые файлы не мгновенно
        LoadAll();

        var left = CoreIntegrity.Problems();
        if (left.Count > 0)
            throw new InvalidOperationException(
                "Антивирус снова удалил файлы: " + string.Join(", ", left) + ".\n\n" + CoreIntegrity.ExclusionHint);
        Log("zapret переустановлен, файлы целы");

        ServiceSwitch.IsChecked = hadService;
        if (wasOn || hadService) await StartCoreAfterReinstallAsync();
    }

    /// <summary>StartAsync сам вызывает RunBusy — а мы уже внутри него, поэтому запускаем после.</summary>
    private Task StartCoreAfterReinstallAsync()
    {
        _ = Dispatcher.BeginInvoke(new Action(() => _ = StartAsync()));
        return Task.CompletedTask;
    }

    // =============== IPv6 ===============

    private Ipv6State _ipv6 = Ipv6State.Off;

    private IEnumerable<Issue> Ipv6Issues()
    {
        const string fixHint = " Его можно выключить — интернет продолжит работать по IPv4, вернуть можно в блоке «DNS».";
        Issue Make(IssueLevel level, string title, string hint) => new()
        {
            Id = "ipv6", Level = level, Title = title, Hint = hint + fixHint,
            FixLabel = "Выключить IPv6", Fix = DisableIpv6CoreAsync,
        };

        if (_ipv6 == Ipv6State.Broken)
            yield return Make(IssueLevel.Warning, "IPv6 включён, но не работает",
                "Сайты могут долго открываться, а проверка связи — ошибаться.");
        else if (_ipv6 == Ipv6State.Works && _cfg.DnsMode == DnsMode.Ai)
            yield return Make(IssueLevel.Warning, "IPv6 мешает «Перевалу»",
                "У «Перевала» нет IPv6: нейросети могут пойти мимо него и написать «недоступно в вашей стране».");
        else if (_ipv6 == Ipv6State.Works && _lastCheck is { Strategy.Length: > 0 } c && !c.AllWork)
            yield return Make(IssueLevel.Warning, "Включён IPv6",
                "Если Discord или YouTube не работают ни на одной стратегии — дело может быть в нём: часть трафика идёт по IPv6 мимо обхода.");
    }

    private async Task DisableIpv6CoreAsync()
    {
        var names = await Ipv6.DisableAsync();
        _cfg.Ipv6DisabledAdapters = _cfg.Ipv6DisabledAdapters.Union(names, StringComparer.OrdinalIgnoreCase).ToList();
        _cfg.Save();
        _ipv6 = Ipv6State.Off;
        Log("IPv6 выключен: " + string.Join(", ", names));
        Dispatcher.Invoke(RefreshIpv6Ui);
    }

    private async void Ipv6Enable_Click(object sender, RoutedEventArgs e)
    {
        await RunBusy("Включаю IPv6…", async () =>
        {
            await Ipv6.EnableAsync(_cfg.Ipv6DisabledAdapters);
            Log("IPv6 включён обратно: " + string.Join(", ", _cfg.Ipv6DisabledAdapters));
            _cfg.Ipv6DisabledAdapters = new();
            _cfg.Save();
        });
        RefreshIpv6Ui();
        await RunDiagnosticsAsync(userAsked: false);
    }

    private void RefreshIpv6Ui()
    {
        var off = _cfg.Ipv6DisabledAdapters;
        Ipv6Panel.Visibility = off.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Ipv6Status.Text = $"IPv6 выключен DreddZapret ({string.Join(", ", off)}) — интернет работает по IPv4.";
    }

    // =============== DNS ===============

    private DnsCheck? _dnsCheck;
    private bool _dnsChecking;
    /// <summary>Включённый нами DNS-сервер отвечает? (null — не проверяли)</summary>
    private bool? _dnsServerAlive;

    private void RefreshDnsUi()
    {
        var mode = _cfg.DnsMode;
        var server = DnsFix.ServerByName(_cfg.DnsServer);
        AiSwitch.IsChecked = mode == DnsMode.Ai;
        DnsRevertBtn.Visibility = mode != DnsMode.None ? Visibility.Visible : Visibility.Collapsed;
        DnsFixBtn.Visibility = mode == DnsMode.None && _dnsCheck?.Spoofed == true && DnsFix.SystemDohSupported
            ? Visibility.Visible : Visibility.Collapsed;
        DnsCheckBtn.IsEnabled = !_dnsChecking;
        DnsStatus.Text = DnsSummary(server);
    }

    private string DnsSummary(DohServer? server = null)
    {
        server ??= DnsFix.ServerByName(_cfg.DnsServer);
#if UITEST
        if (Demo) return "DNS в порядке — провайдер адреса не подменяет.";
#endif
        if (_cfg.DnsMode != DnsMode.None && _dnsServerAlive == false)
            return $"DNS «{server?.Name}» не отвечает — сайты могут не открываться. Нажми «Вернуть как было».";
        if (_cfg.DnsMode == DnsMode.Ai)
            return "Включён DNS «Перевал»: нейросети идут через него, остальное — напрямую. Подменить адреса провайдер не может.";
        if (_cfg.DnsMode == DnsMode.Secure)
            return $"Включён зашифрованный DNS ({server?.Name}). Провайдер не может подменить адреса.";
        if (_dnsChecking) return "проверяю…";
        if (VpnOn) return "Включён VPN — проверить DNS нельзя, он сам выдаёт адреса.";
        if (_dnsCheck == null) return "не проверялось";
        if (_dnsCheck.Spoofed)
            return $"Провайдер подменяет адреса: {_dnsCheck.SpoofedHosts}. Из-за этого обход может не работать." +
                   (DnsFix.SystemDohSupported ? ""
                       : " В Windows 10 это исправляется в браузере: Настройки → Конфиденциальность → «Безопасный DNS» → Cloudflare.");
        if (_dnsCheck.Hosts.All(h => h.Verdict == DnsVerdict.Unknown))
            return "Не удалось проверить: Cloudflare, Google и AdGuard не отвечают.";
        return "DNS в порядке — провайдер адреса не подменяет.";
    }

    private async Task CheckDnsAsync()
    {
        if (_dnsChecking) return;
        _dnsChecking = true;
        RefreshDnsUi();
        try
        {
            if (_cfg.DnsMode == DnsMode.Ai)
                await UpdatePerevalAddressAsync();
            if (_cfg.DnsMode != DnsMode.None)
            {
                var server = DnsFix.ServerByName(_cfg.DnsServer);
                _dnsServerAlive = server != null && await DnsFix.ReachableAsync(server);
            }
            else if (!VpnOn)
            {
                _dnsCheck = await DnsFix.CheckAsync();
                foreach (var h in _dnsCheck.Hosts.Where(h => h.Verdict == DnsVerdict.Spoofed))
                    Log($"DNS: {h.Host} — подмена ({h.Detail})");
            }
        }
        catch (Exception ex) { Log("Проверка DNS не удалась: " + ex.Message); }
        finally
        {
            _dnsChecking = false;
            RefreshDnsUi();
        }
    }

    /// <summary>Проблемы DNS для карточки диагностики.</summary>
    private IEnumerable<Issue> DnsIssues()
    {
        if (_cfg.DnsMode != DnsMode.None && _dnsServerAlive == false)
            yield return new Issue
            {
                Id = "dns-down", Level = IssueLevel.Error,
                Title = $"DNS «{DnsFix.ServerByName(_cfg.DnsServer)?.Name}» не отвечает",
                Hint = "Его включил DreddZapret. Пока он не отвечает, сайты могут не открываться — верни DNS как было.",
                FixLabel = "Вернуть как было",
                Fix = RestoreDnsCoreAsync,
            };
        else if (_cfg.DnsMode == DnsMode.None && _dnsCheck?.Spoofed == true)
            yield return new Issue
            {
                Id = "dns-spoof", Level = IssueLevel.Error,
                Title = "Провайдер подменяет адреса: " + _dnsCheck.SpoofedHosts,
                Hint = DnsFix.SystemDohSupported
                    ? "Из-за этого не поможет ни одна стратегия. Исправить — включить зашифрованный DNS."
                    : "Из-за этого не поможет ни одна стратегия. В Windows 10 включи «Безопасный DNS» в браузере: Настройки → Конфиденциальность → Безопасный DNS → Cloudflare.",
                FixLabel = DnsFix.SystemDohSupported ? "Исправить DNS" : null,
                Fix = DnsFix.SystemDohSupported ? async () => { await EnableSecureDnsCoreAsync(); } : null,
            };
    }

    private async void DnsCheck_Click(object sender, RoutedEventArgs e)
    {
        await CheckDnsAsync();
        if (_cfg.DnsMode == DnsMode.None && _dnsCheck != null)
            foreach (var h in _dnsCheck.Hosts)
                Log($"DNS: {h.Host} — " + h.Verdict switch
                {
                    DnsVerdict.Ok => "в порядке",
                    DnsVerdict.Spoofed => "подмена: " + h.Detail,
                    _ => "не проверить: " + h.Detail,
                });
    }

    private async void DnsFix_Click(object sender, RoutedEventArgs e)
    {
        string? result = null;
        await RunBusy("Включаю зашифрованный DNS…", async () => result = await EnableSecureDnsCoreAsync());
        RefreshDnsUi();
        if (result != null)
            MessageBox.Show(this, result, "DNS", MessageBoxButton.OK, MessageBoxImage.Information);
        await RunDiagnosticsAsync(userAsked: false);
    }

    private async void DnsRevert_Click(object sender, RoutedEventArgs e)
    {
        await RunBusy("Возвращаю DNS…", RestoreDnsCoreAsync);
        await RunDiagnosticsAsync(userAsked: false);
    }

    private async void AiSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (AiSwitch.IsChecked != true)
        {
            await RunBusy("Возвращаю DNS…", RestoreDnsCoreAsync);
            await RunDiagnosticsAsync(userAsked: false);
            return;
        }

        AiSwitch.IsChecked = false;
        if (MessageBox.Show(this,
                "Включу бесплатный DNS «Перевал» (pereval.top). Он направляет ChatGPT, Claude, Gemini, Copilot, Cursor и ещё десятки сервисов " +
                "через свой узел за границей. Остальной интернет идёт как обычно, шифрование не вскрывается.\n\n" +
                "Учти:\n" +
                "• это сторонний сервис — он видит, на какие сайты ты заходишь;\n" +
                "• бесплатный тариф без гарантий: если «Перевал» перестанет работать, сайты могут не открываться — " +
                "я предупрежу, а галочка вернёт DNS как было;\n" +
                "• если нейросеть всё равно не открывается — выключи IPv6 или закрой VPN.\n\n" +
                "Включить?",
                "Нейросети через «Перевал»", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;

        string? warn = null;
        await RunBusy("Включаю «Перевал»…", async () =>
        {
            if (await DnsFix.RefreshPerevalAsync())
                Log($"DNS: у «Перевала» новый адрес — {string.Join(", ", DnsFix.Pereval.V4)}");
            var reach = await DnsFix.ProbeAsync(DnsFix.Pereval);
            if (reach == DnsReach.None)
                throw new InvalidOperationException(
                    $"До «Перевала» ({DnsFix.Pereval.V4[0]}) не достучаться. Не включаю — иначе могут перестать открываться сайты.\n\n" +
                    (VpnOn
                        ? "Включён VPN — с ним «Перевал» не нужен: нейросети и так идут через VPN."
                        : "Скорее всего, его адрес блокирует провайдер, или сервис временно лежит. Проверь pereval.top и попробуй позже."));
            if (reach == DnsReach.PlainOnly)
                Log("DNS: зашифрованный канал (DoH) у «Перевала» не отвечает — работаю через обычный DNS");
            await ApplyDnsCoreAsync(DnsFix.Pereval, DnsMode.Ai);
            await Task.Delay(1000);
            if (!await DnsFix.SystemUsesAsync(DnsFix.Pereval, DnsFix.AiProbeHost))
                warn = VpnOn || await SystemDnsFromVpnAsync(DnsFix.AiProbeHost)
                    ? "«Перевал» включён, но сейчас адреса выдаёт VPN — он перехватывает DNS. Пока VPN включён, нейросети идут через него, " +
                      "«Перевал» заработает, когда выключишь VPN."
                    : "DNS переключён, но Windows ещё отвечает по-старому. Перезапусти браузер; если не поможет — перезагрузи компьютер.";
            Log("DNS: включён «Перевал» для нейросетей");
        });
        RefreshDnsUi();
        MessageBox.Show(this,
            warn ?? "Готово. Перезапусти браузер (или приложение ChatGPT/Claude) — и нейросети должны открыться.",
            "Нейросети", MessageBoxButton.OK, warn == null ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    /// <summary>Включает Cloudflare/Google (какой ответит). Возвращает текст для человека.</summary>
    private async Task<string> EnableSecureDnsCoreAsync()
    {
        var server = await DnsFix.FirstReachableAsync(DnsFix.SecureServers)
                     ?? throw new InvalidOperationException("Cloudflare, Google и AdGuard не отвечают — включить зашифрованный DNS не получится.");
        await ApplyDnsCoreAsync(server, DnsMode.Secure);
        Log($"DNS: включён зашифрованный DNS ({server.Name})");
        await Task.Delay(1000);
        var check = await DnsFix.CheckAsync();
        if (check.Spoofed)
            return $"Включил зашифрованный DNS ({server.Name}), но подмена осталась: {check.SpoofedHosts}.\n\n" +
                   "Перезагрузи компьютер. Если не поможет — включи «Безопасный DNS» в браузере (Настройки → Конфиденциальность).";
        _dnsCheck = check;
        return $"Готово: включён зашифрованный DNS ({server.Name}). Провайдер больше не подменяет адреса.\n\nВернуть как было — кнопкой в блоке «DNS».";
    }

    private async Task ApplyDnsCoreAsync(DohServer server, DnsMode mode)
    {
        // снимок делаем только с «родных» настроек — при переключении Cloudflare → «Перевал» оригинал не теряем
        if (_cfg.DnsMode == DnsMode.None) _cfg.DnsBackup = DnsFix.Snapshot();
        _cfg.DnsMode = mode;
        _cfg.DnsServer = server.Name;
        _cfg.PerevalV4 = mode == DnsMode.Ai ? server.V4.ToList() : new();
        _cfg.Save();
        try { await DnsFix.ApplyAsync(server); }
        catch
        {
            await RestoreDnsCoreAsync();
            throw;
        }
        _dnsServerAlive = true;
    }

    /// <summary>Системный DNS отдаёт «fake-IP» VPN-клиента (198.18.0.0/15) — значит, DNS перехватывает VPN.</summary>
    private static async Task<bool> SystemDnsFromVpnAsync(string host)
    {
        try { return (await System.Net.Dns.GetHostAddressesAsync(host, System.Net.Sockets.AddressFamily.InterNetwork)).Any(DnsFix.IsFakeIp); }
        catch { return false; }
    }

    /// <summary>
    /// «Перевал» включён, а его IP сменился (смотрим его DNS-запись) — тихо переставляем адаптеры на новый адрес.
    /// </summary>
    private async Task UpdatePerevalAddressAsync()
    {
        var old = _cfg.PerevalV4.Count > 0 ? _cfg.PerevalV4.ToList() : DnsFix.PerevalDefaultV4.ToList();
        if (!await DnsFix.RefreshPerevalAsync()) return;
        if (await DnsFix.ProbeAsync(DnsFix.Pereval) == DnsReach.None) return; // новый адрес не отвечает — не трогаем
        try
        {
            await DnsFix.ApplyAsync(DnsFix.Pereval, staleDohIps: old);
            _cfg.PerevalV4 = DnsFix.Pereval.V4.ToList();
            _cfg.Save();
            Log($"DNS: у «Перевала» сменился адрес ({string.Join(", ", old)} → {string.Join(", ", DnsFix.Pereval.V4)}) — переключил");
        }
        catch (Exception ex)
        {
            DnsFix.UsePerevalV4(old);
            Log("DNS: не удалось перейти на новый адрес «Перевала»: " + ex.Message);
        }
    }

    private async Task RestoreDnsCoreAsync()
    {
        await DnsFix.RestoreAsync(_cfg.DnsBackup, _cfg.PerevalV4);
        _cfg.DnsMode = DnsMode.None;
        _cfg.DnsServer = null;
        _cfg.DnsBackup = new();
        _cfg.PerevalV4 = new();
        _cfg.Save();
        _dnsServerAlive = null;
        _dnsCheck = null;
        Log("DNS: возвращён как был");
        Dispatcher.Invoke(RefreshDnsUi);
    }

    // =============== Диагностика ===============

    private sealed class IssueView
    {
        public Issue Issue { get; init; } = null!;
        public string Title => Issue.Title;
        public string Hint => Issue.Hint;
        public string? FixLabel => Issue.FixLabel;
        public Visibility FixVisibility => Issue.Fix != null ? Visibility.Visible : Visibility.Collapsed;
        public MediaBrush? LevelBrush { get; init; }
    }

    private async Task RunDiagnosticsAsync(bool userAsked)
    {
        try { _issues = await Diagnostics.RunAsync(); }
        catch (Exception ex) { Log("Диагностика не удалась: " + ex.Message); return; }
#if UITEST
        if (Demo) _issues = Environment.GetEnvironmentVariable("ZD_DEMO_DIAG") == "1"
            ? new List<Issue>
            {
                new() { Id = "dns-spoof", Level = IssueLevel.Error, Title = "Провайдер подменяет адреса: youtube.com, i.ytimg.com",
                        Hint = "Из-за этого не поможет ни одна стратегия. Исправить — включить зашифрованный DNS.", FixLabel = "Исправить DNS", Fix = () => Task.CompletedTask },
                new() { Id = "core-damaged", Level = IssueLevel.Error, Title = "Антивирус повредил zapret",
                        Hint = "Не хватает: winws.exe, WinDivert64.sys. Добавь папку с DreddZapret в исключения антивируса.", FixLabel = "Переустановить", Fix = () => Task.CompletedTask },
                new() { Id = "other-shell", Level = IssueLevel.Error, Title = "Работает другая программа обхода: Zapret-Zen",
                        Hint = "Две программы обхода мешают друг другу — оставь одну. Я закрою её и выключу её автозапуск, ничего не удаляя.", FixLabel = "Выключить", Fix = () => Task.CompletedTask },
            }
            : new List<Issue>();
#endif
        await CheckDnsAsync();
        _issues.AddRange(CoreIssues());
        _issues.AddRange(DnsIssues());
        try { _ipv6 = await Ipv6.CheckAsync(); } catch { _ipv6 = Ipv6State.Off; }
        _issues.AddRange(Ipv6Issues());
        RefreshIpv6Ui();
        _issues = _issues.OrderByDescending(i => i.Level).ToList();

        DiagList.ItemsSource = _issues.Select(i => new IssueView
        {
            Issue = i,
            LevelBrush = (MediaBrush)FindResource(i.Level == IssueLevel.Error ? "Bad" : "Warn"),
        }).ToList();
        DiagTitle.Text = _issues.Count == 1 ? "Найдена проблема" : $"Найдены проблемы: {_issues.Count}";
        DiagCard.Visibility = _issues.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (_issues.Count > 0)
        {
            Log("Диагностика: " + string.Join("; ", _issues.Select(i => i.Title)));
            if (userAsked) MainScroll.ScrollToTop();
        }
        else if (userAsked)
        {
            Log("Диагностика: проблем не найдено");
            MessageBox.Show(this, "Проблем не найдено 👍", "Диагностика", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private async void DiagRecheck_Click(object sender, RoutedEventArgs e) => await RunDiagnosticsAsync(userAsked: true);

    private void DiagHide_Click(object sender, RoutedEventArgs e) => DiagCard.Visibility = Visibility.Collapsed;

    private async void DiagFix_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not IssueView v || v.Issue.Fix == null) return;
        var wasOn = ZapretRunner.GetState() != RunState.Stopped;
        await RunBusy("Исправляю…", async () =>
        {
            await v.Issue.Fix();
            Log($"Исправлено: {v.Issue.Title}");
        });
        await RunDiagnosticsAsync(userAsked: false);
        // чужой zapret мог быть «нашим» обходом — если выключился, поднимем свой
        if (wasOn && ZapretRunner.GetState() == RunState.Stopped) await StartAsync();
    }

    // =============== Отчёт для поддержки ===============

    private async void CopyReport_Click(object sender, RoutedEventArgs e)
    {
        ReportBtn.IsEnabled = false;
        try
        {
            await RunDiagnosticsAsync(userAsked: false);
            var text = Diagnostics.Anonymize(BuildReport());
            for (int i = 0; ; i++)
            {
                try { Clipboard.SetText(text); break; }
                catch when (i < 5) { await Task.Delay(100); } // буфер может быть занят другой программой
            }
            Log("Отчёт скопирован — вставь его в чат (Ctrl+V)");
            ReportBtn.Content = "Скопировано ✓";
            await Task.Delay(2500);
            ReportBtn.Content = "Скопировать отчёт";
        }
        catch (Exception ex) { Log("Не удалось скопировать отчёт: " + ex.Message); }
        finally { ReportBtn.IsEnabled = true; }
    }

    private string BuildReport()
    {
        var sb = new System.Text.StringBuilder();
        var st = ZapretRunner.GetState();
        sb.AppendLine($"=== DreddZapret отчёт · {DateTime.Now:dd.MM.yyyy HH:mm} ===");
        sb.AppendLine($"GUI {Updater.AppVersion} · zapret {Updater.LocalVersion() ?? "не установлен"} · Windows {Environment.OSVersion.Version}");
        sb.AppendLine($"Папка: {Paths.AppDir}");
        sb.AppendLine($"Состояние: {st switch { RunState.RunningService => "работает (служба)", RunState.RunningProcess => "работает (процесс)", _ => "выключен" }}" +
                      $" · стратегия: {RunningStrategy() ?? SelectedStrategy ?? "—"}");
        sb.AppendLine($"Служба zapret: {(ZapretRunner.ServiceInstalled() ? "установлена (" + (ZapretRunner.InstalledServiceStrategy() ?? "?") + ")" : "нет")}");
        var gf = ZapretSettings.ReadGameFilter();
        sb.AppendLine($"Telegram: {(_cfg.TelegramEnabled ? (TelegramProxy.IsRunning() ? "TG WS Proxy работает " + TelegramProxy.LocalVersion() : "включён, но не запущен") : "выкл")}");
        sb.AppendLine($"Настройки: игры={gf.Mode} · YouTube WS={ZapretSettings.ReadYoutubeWs()} · IPSet={ZapretSettings.ReadIpset()} · сторож={(_cfg.WatchdogEnabled ? "вкл" : "выкл")} · самолечение={(_cfg.SelfHealEnabled ? "вкл" : "выкл")}");

        sb.AppendLine();
        if (_lastCheck != null)
        {
            sb.AppendLine($"Проверка связи ({_lastCheckAt:HH:mm}, стратегия: {(_lastCheck.Strategy == "" ? "без обхода" : _lastCheck.Strategy)}):");
            foreach (var t in _lastCheck.Targets)
                sb.AppendLine($"  {(t.Ok ? "OK  " : "FAIL")} {t.Name}" + (t.Ok ? $" {t.Ms:0} мс" : t.Error != null ? $" ({t.Error})" : ""));
        }
        else sb.AppendLine("Проверка связи: не проводилась");
        sb.AppendLine("DNS: " + DnsSummary());
        sb.AppendLine("IPv6: " + _ipv6 switch { Ipv6State.Works => "работает", Ipv6State.Broken => "есть адрес, но не работает", _ => "нет" } +
                      (_cfg.Ipv6DisabledAdapters.Count > 0 ? " (выключен DreddZapret)" : ""));

        sb.AppendLine();
        sb.AppendLine(_issues.Count == 0 ? "Диагностика: проблем нет" : "Диагностика:");
        foreach (var i in _issues)
            sb.AppendLine($"  [{(i.Level == IssueLevel.Error ? "!" : "?")}] {i.Title} — {i.Hint}");

        var top = _cfg.Scores.OrderByDescending(kv => kv.Value.Ok).ThenBy(kv => kv.Value.AvgMs).Take(5).ToList();
        if (top.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Лучшие стратегии (последние проверки):");
            foreach (var (name, sc) in top)
                sb.AppendLine($"  {sc.Ok}/{sc.Total} · {sc.AvgMs:0} мс · {name} ({sc.At:dd.MM HH:mm})");
        }

        var lines = LogBox.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        sb.AppendLine();
        sb.AppendLine("Лог (последние строки):");
        foreach (var l in lines.Skip(Math.Max(0, lines.Length - 30))) sb.AppendLine("  " + l.TrimEnd());
        return sb.ToString();
    }

    // =============== Обновления ===============

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e) => await CheckUpdatesAsync(silent: false);

    private ReleaseInfo? _pendingAppUpdate;

    /// <summary>Последняя удачная проверка обновлений и версии, о которых уже сказали: об одной и той же не напоминаем каждый день.</summary>
    private DateTime _updatesCheckedAt;
    private string? _notifiedApp, _notifiedZapret;

    /// <summary>
    /// Программа неделями живёт в трее, поэтому проверяем обновления раз в сутки, а не только при запуске.
    /// Таймер тикает каждый час: так переживаем сон компьютера, а неудачную проверку повторяем через час.
    /// </summary>
    private async Task DailyUpdateCheckAsync()
    {
        if (!_cfg.CheckUpdatesOnLaunch || !Paths.CoreInstalled || _busy || _exiting) return;
        if (DateTime.Now - _updatesCheckedAt < TimeSpan.FromHours(24) || SelfHeal.FullscreenBusy()) return;
        await CheckUpdatesAsync(silent: true);
    }

    private async Task CheckUpdatesAsync(bool silent)
    {
        // 1) сам GUI
        if (!string.IsNullOrEmpty(Updater.AppRepo))
        {
            try
            {
                var app = await Updater.GetLatestAsync(Updater.AppRepo);
                _updatesCheckedAt = DateTime.Now;
                if (Updater.IsNewer(app.Version, Updater.AppVersion) && !string.IsNullOrEmpty(app.ExeUrl))
                {
                    _pendingAppUpdate = app;
                    AppUpdateBannerText.Text = $"Вышла DreddZapret {app.Version} (у тебя {Updater.AppVersion})";
                    AppUpdateBanner.ToolTip = string.IsNullOrWhiteSpace(app.Notes) ? null : app.Notes.Trim();
                    AppUpdateBanner.Visibility = Visibility.Visible;
                    Log($"Доступна новая версия DreddZapret {app.Version}");
                    if (silent && _notifiedApp != app.Version)
                        _tray?.ShowBalloonTip(5000, "DreddZapret", $"Вышла DreddZapret {app.Version}. Нажми, чтобы открыть и обновить.", Forms.ToolTipIcon.Info);
                    _notifiedApp = app.Version;
                }
                else if (!silent) Log($"DreddZapret {Updater.AppVersion} — последняя версия");
            }
            catch (Exception ex)
            {
                if (!silent) Log("Не удалось проверить обновления программы: " + ex.Message);
            }
        }

        // 2) движок zapret
        try
        {
            var rel = await Updater.GetLatestZapretAsync();
            var local = Updater.LocalVersion();
            if (Updater.IsNewer(rel.Version, local))
            {
                _pendingUpdate = rel;
                UpdateBannerText.Text = $"Вышел zapret {rel.Version} (у тебя {local ?? "—"})";
                UpdateBanner.Visibility = Visibility.Visible;
                Log($"Доступно обновление zapret {rel.Version}");
                if (silent && _notifiedZapret != rel.Version)
                    _tray?.ShowBalloonTip(5000, "DreddZapret", $"Вышел zapret {rel.Version}", Forms.ToolTipIcon.Info);
                _notifiedZapret = rel.Version;
            }
            else if (!silent) Log($"zapret {local} — последняя версия");
        }
        catch (Exception ex)
        {
            if (!silent) Log("Не удалось проверить обновления zapret: " + ex.Message);
        }

        // 3) TG WS Proxy — обновляем тихо: он маленький, а старые версии чаще ломаются
        if (TelegramProxy.Installed && _cfg.TelegramEnabled && !_busy)
        {
            try
            {
                var latest = await TelegramProxy.LatestVersionAsync();
                if (latest != null && Updater.IsNewer(latest, TelegramProxy.LocalVersion()))
                {
                    await TelegramProxy.InstallOrUpdateAsync(_log, null);
                    RefreshTg();
                }
                else if (!silent) Log($"TG WS Proxy {TelegramProxy.LocalVersion()} — последняя версия");
            }
            catch (Exception ex) { Log("Не удалось обновить TG WS Proxy: " + ex.Message); }
        }
    }

    private async void AppUpdateNow_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingAppUpdate == null) return;
        var rel = _pendingAppUpdate;
        string? newExe = null;
        await RunBusy($"Обновляю DreddZapret до {rel.Version}…", async () =>
        {
            newExe = await Updater.DownloadSelfUpdateAsync(rel, _status);
            Log($"DreddZapret {rel.Version} скачана, перезапускаюсь…");
        });
        if (newExe == null) return;

        // Обход не трогаем: winws (процесс или служба) продолжает работать, новая версия его подхватит.
        Process.Start(new ProcessStartInfo(newExe, $"--after-update {Environment.ProcessId}") { UseShellExecute = true });
        _exiting = true;
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        Application.Current.Shutdown();
    }

    private async void UpdateNow_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate == null) return;
        var rel = _pendingUpdate;
        var prevState = ZapretRunner.GetState();
        var hadService = ZapretRunner.ServiceInstalled();

        var ok = await RunBusy($"Обновляю zapret до {rel.Version}…", async () =>
        {
            await Updater.InstallAsync(rel, _log, _status, StopForInstallAsync);
            _pendingUpdate = null;
            UpdateBanner.Visibility = Visibility.Collapsed;
        });

        LoadAll();
        // не скачалось — обход и не останавливали, перезапускать нечего
        if (!ok && ZapretRunner.GetState() == prevState && ZapretRunner.ServiceInstalled() == hadService) return;
        ServiceSwitch.IsChecked = hadService;
        if (prevState != RunState.Stopped || hadService) await StartAsync();
    }

    /// <summary>Остановить обход перед заменой файлов zapret (служба держит их открытыми).</summary>
    private static Task StopForInstallAsync() =>
        ZapretRunner.ServiceInstalled() ? ZapretRunner.RemoveServicesAsync() : ZapretRunner.StopAllAsync();

    /// <summary>Раз в неделю тихо освежаем список IP (Discord, Cloudflare…) — адреса у сервисов меняются.</summary>
    private async Task AutoUpdateIpsetAsync()
    {
        if (!Paths.CoreInstalled || ZapretSettings.ReadIpset() != "loaded") return;
        if (DateTime.Now - _cfg.IpsetUpdatedAt < TimeSpan.FromDays(7)) return;
        await Task.Delay(TimeSpan.FromSeconds(20)); // не мешаем запуску и первой проверке связи
        if (_busy) return;
        var file = System.IO.Path.Combine(Paths.ListsDir, "ipset-all.txt");
        try
        {
            var before = System.IO.File.Exists(file) ? await System.IO.File.ReadAllTextAsync(file) : "";
            await Updater.UpdateIpsetAsync();
            _cfg.IpsetUpdatedAt = DateTime.Now;
            _cfg.Save();
            if (await System.IO.File.ReadAllTextAsync(file) == before) return;
            Log("Список IP обновлён автоматически");
            // winws читает списки при старте — подхватим, но только когда ничего не происходит
            if (!_busy && ZapretRunner.GetState() != RunState.Stopped) await StartAsync();
        }
        catch (Exception ex) { Log("Не удалось обновить список IP: " + ex.Message); }
    }

    private async void UpdateIpset_Click(object sender, RoutedEventArgs e)
    {
        await RunBusy("Обновляю списки IP…", async () =>
        {
            await Updater.UpdateIpsetAsync();
            _cfg.IpsetUpdatedAt = DateTime.Now;
            _cfg.Save();
            Log("ipset-all.txt обновлён");
        });
        _loading = true;
        IpsetBox.SelectedIndex = Array.IndexOf(ZapretSettings.IpsetModes, ZapretSettings.ReadIpset());
        _loading = false;
        await RestartIfRunningAsync();
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Остановить обход и удалить службы zapret и WinDivert?", "DreddZapret",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await RunBusy("Удаляю службы…", async () =>
        {
            await ZapretRunner.RemoveServicesAsync();
            Log("Службы удалены");
        });
        ServiceSwitch.IsChecked = false;
    }

    private void OpenLists_Click(object sender, RoutedEventArgs e)
    {
        ZapretSettings.EnsureUserLists();
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Paths.ListsDir}\"") { UseShellExecute = true });
    }

    private void DesktopLink_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            AppShell.CreateDesktopLink();
            Log("Ярлык на рабочем столе создан");
            DesktopLinkBtn.Content = "Готово ✓";
        }
        catch (Exception ex) { Log("Не удалось создать ярлык: " + ex.Message); }
    }

    /// <summary>Вернуть DNS и IPv6, если их меняли мы.</summary>
    private async Task RestoreNetworkAsync()
    {
        if (_cfg.DnsMode != DnsMode.None) await RestoreDnsCoreAsync();
        if (_cfg.Ipv6DisabledAdapters.Count == 0) return;
        await Ipv6.EnableAsync(_cfg.Ipv6DisabledAdapters);
        Log("IPv6 включён обратно: " + string.Join(", ", _cfg.Ipv6DisabledAdapters));
        _cfg.Ipv6DisabledAdapters = new();
        _cfg.Save();
        RefreshIpv6Ui();
    }

    private async void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        var files = AppShell.UninstallItems()
            .Where(p => System.IO.File.Exists(p) || System.IO.Directory.Exists(p))
            .Select(p => "• " + System.IO.Path.GetFileName(p.TrimEnd('\\')) + (System.IO.Directory.Exists(p) ? "\\" : ""));
        if (MessageBox.Show(this,
                "Удалить DreddZapret полностью?\n\n" +
                "• остановлю обход, удалю службы zapret и WinDivert\n" +
                "• выключу и удалю Telegram-прокси и автозапуск\n" +
                "• уберу ярлыки\n" +
                (_cfg.DnsMode != DnsMode.None ? "• верну DNS, который был до программы\n" : "") +
                (_cfg.Ipv6DisabledAdapters.Count > 0 ? "• включу обратно IPv6\n" : "") +
                $"• удалю из папки {Paths.AppDir.TrimEnd('\\')}:\n   " + string.Join("\n   ", files) + "\n\n" +
                "Другие файлы в этой папке не трону. Отменить удаление будет нельзя.",
                "Удалить программу", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        // Сначала сеть: резервная копия DNS лежит в настройках, а они удаляются вместе с программой.
        string? netError = null;
        if (!await RunBusy("Возвращаю настройки сети…", async () =>
            {
                try { await RestoreNetworkAsync(); }
                catch (Exception ex) { netError = ex.Message; Log("Ошибка: " + ex.Message); }
            })) return;
        if (netError != null && MessageBox.Show(this,
                $"Не получилось вернуть настройки сети: {netError}\n\n" +
                "Если удалить программу сейчас, DNS или IPv6 придётся вернуть вручную в параметрах Windows.\n\nВсё равно удалить?",
                "Удалить программу", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        var ok = await RunBusy("Удаляю DreddZapret…", () => AppShell.UninstallAsync(_log));
        if (!ok) return;
        MessageBox.Show(this,
            "Готово, DreddZapret удалён. Файлы исчезнут через пару секунд после закрытия этого окна.\n\n" +
            (_cfg.TelegramEnabled ? "Если в Telegram был включён прокси — выключи его: Настройки → Продвинутые настройки → Тип соединения → «Без прокси».\n\n" : "") +
            "Спасибо, что пользовался 🙌",
            "DreddZapret", MessageBoxButton.OK, MessageBoxImage.Information);
        _exiting = true;
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        Application.Current.Shutdown();
    }

    private async void VirusTotal_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var hash = await Updater.Sha256Async(Environment.ProcessPath!);
            OpenUrl("https://www.virustotal.com/gui/file/" + hash);
        }
        catch (Exception ex) { Log("Не удалось посчитать контрольную сумму: " + ex.Message); }
    }

    private void Donate_Click(object sender, RoutedEventArgs e) => OpenUrl(AppInfo.DonateUrl);
    private void GitHub_Click(object sender, RoutedEventArgs e) => OpenUrl(AppInfo.GitHubUrl);

    // не даём логу прокручивать всё окно к себе при каждой новой строке
    private void LogBox_RequestBringIntoView(object sender, RequestBringIntoViewEventArgs e) => e.Handled = true;

    private void Link_Navigate(object sender, RequestNavigateEventArgs e)
    {
        OpenUrl(e.Uri.AbsoluteUri);
        e.Handled = true;
    }

    private static void OpenUrl(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    // =============== Лог ===============

    private void Log(string msg)
    {
        LogBox.AppendText($"{DateTime.Now:HH:mm:ss}  {msg}\n");
        LogBox.ScrollToEnd();
    }

    // =============== Трей ===============

    private void SetupTray()
    {
        _iconOn = MakeTrayIcon(on: true);
        _iconOff = MakeTrayIcon(on: false);

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть", null, (_, _) => ShowFromTray());
        _trayToggle = new Forms.ToolStripMenuItem("Включить", null, async (_, _) => await ToggleAsync());
        menu.Items.Add(_trayToggle);
        var strategiesMenu = new Forms.ToolStripMenuItem("Стратегия");
        menu.Items.Add(strategiesMenu);
        menu.Items.Add("Проверить связь", null, async (_, _) =>
        {
            var r = await CheckConnectionAsync();
            if (r != null)
                _tray?.ShowBalloonTip(4000, "DreddZapret", ConnText.Text, r.AllWork ? Forms.ToolTipIcon.Info : Forms.ToolTipIcon.Warning);
        });
        menu.Items.Add("Очистить кэш Discord", null, async (_, _) => { ShowFromTray(); await ClearDiscordCacheAsync(); });
        menu.Opening += (_, _) =>
        {
            // список строим при каждом открытии — так он всегда свежий
            strategiesMenu.DropDownItems.Clear();
            var current = RunningStrategy() ?? SelectedStrategy;
            foreach (var name in Strategies.List())
            {
                var score = _cfg.Scores.GetValueOrDefault(name);
                var mark = score == null ? "" : score.StartFailed ? "   — не запускается"
                         : score.Works ? $"   ✓ {score.AvgMs:0} мс" : "   ✗";
                var item = new Forms.ToolStripMenuItem(name + mark) { Checked = name == current, Enabled = !_busy };
                item.Click += async (_, _) => await SelectStrategyFromTrayAsync(name);
                strategiesMenu.DropDownItems.Add(item);
            }
        };
        if (!string.IsNullOrEmpty(AppInfo.DonateUrl))
            menu.Items.Add("☕ Поддержать автора", null, (_, _) => OpenUrl(AppInfo.DonateUrl));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Выход", null, async (_, _) => await ExitAsync());

        _tray = new Forms.NotifyIcon
        {
            Icon = _iconOff,
            Text = "DreddZapret",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _tray.MouseClick += (_, a) => { if (a.Button == Forms.MouseButtons.Left) ShowFromTray(); };
        _tray.BalloonTipClicked += (_, _) => ShowFromTray();
    }

    /// <summary>
    /// Иконка трея из иконки приложения: цветная с зелёной точкой — работает, серая — выключено.
    /// </summary>
    private static System.Drawing.Icon MakeTrayIcon(bool on)
    {
        using var src = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)
                        ?? System.Drawing.SystemIcons.Application;
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.Clear(System.Drawing.Color.Transparent);
            if (on)
            {
                g.DrawIcon(src, new Rectangle(0, 0, 32, 32));
                using var ring = new SolidBrush(System.Drawing.Color.FromArgb(24, 22, 40));
                using var dot = new SolidBrush(System.Drawing.Color.FromArgb(47, 208, 122));
                g.FillEllipse(ring, 18, 18, 14, 14);
                g.FillEllipse(dot, 20, 20, 10, 10);
            }
            else
            {
                // серый вариант: та же иконка через матрицу обесцвечивания
                using var srcBmp = src.ToBitmap();
                var gray = new System.Drawing.Imaging.ColorMatrix(new[]
                {
                    new[] { .3f, .3f, .3f, 0, 0 },
                    new[] { .59f, .59f, .59f, 0, 0 },
                    new[] { .11f, .11f, .11f, 0, 0 },
                    new[] { 0f, 0, 0, .85f, 0 },
                    new[] { 0f, 0, 0, 0, 1 },
                });
                using var attrs = new System.Drawing.Imaging.ImageAttributes();
                attrs.SetColorMatrix(gray);
                g.DrawImage(srcBmp, new Rectangle(0, 0, 32, 32), 0, 0, srcBmp.Width, srcBmp.Height, GraphicsUnit.Pixel, attrs);
            }
        }
        return System.Drawing.Icon.FromHandle(bmp.GetHicon());
    }

    private async Task SelectStrategyFromTrayAsync(string name)
    {
        if (_busy) return;
        var items = StrategyBox.ItemsSource as IEnumerable<StrategyItem>;
        var item = items?.FirstOrDefault(i => i.Name == name);
        if (item == null) return;
        _loading = true; StrategyBox.SelectedItem = item; _loading = false;
        _cfg.Strategy = name; _cfg.Save();
        Log($"Стратегия из трея: {name}");
        await StartAsync(); // выбрал в трее — значит, хочет, чтобы работало
    }

    private void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        MaybeShowDonate();
    }

    private bool _hintShown;

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_exiting) return;
        e.Cancel = true;
        HideToTray();
    }

    /// <summary>
    /// Прячемся в трей и объясняем, где искать: «иконки нет» — самый частый вопрос.
    /// Первые несколько раз — каждый сеанс, потом не надоедаем.
    /// </summary>
    private void HideToTray()
    {
        Hide();
        if (_hintShown || _cfg.TrayHintCount >= 3) return;
        _hintShown = true;
        _cfg.TrayHintCount++;
        _cfg.Save();
        _tray?.ShowBalloonTip(6000, "DreddZapret работает в трее",
            "Значок — справа внизу, у часов. Не видно? Нажми стрелку ^ рядом с часами.\n" +
            "Открыть снова — клик по значку или ярлык DreddZapret в «Пуске». Выход — правый клик → «Выход».",
            Forms.ToolTipIcon.Info);
    }

    private async Task ExitAsync()
    {
        if (_exiting) return;
        _exiting = true;
        if (_autoPickCts is { } cts)
        {
            cts.Cancel();
            try { if (_pickTask != null) await _pickTask; }
            catch { /* выходим в любом случае */ }
        }
        // Обычный процесс гасим при выходе; служба продолжает работать сама.
        if (ZapretRunner.GetState() == RunState.RunningProcess)
            await ZapretRunner.StopAllAsync();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        Application.Current.Shutdown();
    }
}

/// <summary>Элемент списка стратегий: имя + значок последней проверки.</summary>
public sealed class StrategyItem
{
    public string Name { get; init; } = "";
    public string Badge { get; init; } = "";
    public MediaBrush? BadgeBrush { get; init; }
    public override string ToString() => Name;

    public static StrategyItem Create(string name, StrategyScore? s, FrameworkElement res)
    {
        if (s == null || s.Total == 0) return new StrategyItem { Name = name };
        if (s.StartFailed)
            return new StrategyItem { Name = name, Badge = "не запускается", BadgeBrush = (MediaBrush)res.FindResource("Muted") };
        var works = s.Works;
        var key = works ? "Ok" : "Bad";
        var badge = works ? $"✓ {s.AvgMs:0} мс" : "✗ не работает";
        return new StrategyItem { Name = name, Badge = badge, BadgeBrush = (MediaBrush)res.FindResource(key) };
    }
}
