using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using H.NotifyIcon;
using NetThrottle.App.Dialogs;
using NetThrottle.App.Localization;
using NetThrottle.App.Services;
using NetThrottle.App.ViewModels;

namespace NetThrottle.App;

/// <summary>
/// Application composition root: enforces a single instance, wires the services
/// and main view model by hand, shows the window, and keeps the app alive in the
/// notification tray (closing the window hides it; throttling keeps running).
/// </summary>
public partial class App : Application
{
    private const string InstanceMutexName = @"Global\NetThrottle.SingleInstance.{F1C6E2B8-7A4E-4C2E-9E4B-2B8D5C9A1F30}";
    private const string ShowSignalName = @"Local\NetThrottle.Show.{F1C6E2B8-7A4E-4C2E-9E4B-2B8D5C9A1F30}";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showSignal;
    private RegisteredWaitHandle? _showWait;
    private EngineController? _engine;
    private MainViewModel? _viewModel;
    private SettingsService? _settings;
    private GitHubUpdateService? _updates;
    private TaskbarIcon? _tray;
    private bool _exiting;
    private bool _trayHintShown;
    private bool _checkingForUpdates;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (Diagnostics.ScreenshotMode.TryRun(this, e.Args)) return;

        // Created before the mutex, so whoever loses the race finds the winner's signal.
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignalName);
        _instanceMutex = new Mutex(true, InstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            _showSignal.Set(); // the running copy brings its window up
            Shutdown();
            return;
        }
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showSignal,
            (_, _) => Dispatcher.BeginInvoke(ShowMainWindow), null, Timeout.Infinite, executeOnlyOnce: false);

        // The window is hidden (not closed) when the user clicks X, so the app
        // must stay alive until we shut it down explicitly from the tray.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        DispatcherUnhandledException += (_, args) =>
        {
            // Limits stay in force: a mistake in the window is no reason to end the engine.
            args.Handled = true;
            StyledMessageBox.Error(MainWindow, "NetThrottle", args.Exception.Message);
        };

        _engine = new EngineController();
        _settings = new SettingsService();
        var settings = _settings;
        LocalizationService.Instance.Initialize(
            Path.Combine(AppContext.BaseDirectory, "locales"), settings.Current.Language);
        AppearanceService.Apply(settings.Current.Theme, settings.Current.Glass);
        var processes = new ProcessListProvider();
        _updates = new GitHubUpdateService();

        _viewModel = new MainViewModel(_engine, settings, processes);

        _ = Task.Run(() =>
        {
            ProtectedTempFolder.CleanUp();
            AutoStartService.RepairOutdatedTask();
        });

        var window = new MainWindow { DataContext = _viewModel };
        window.Closing += OnWindowClosing;
        _viewModel.Notification += message => window.Dispatcher.BeginInvoke(() =>
            StyledMessageBox.Error(window, "NetThrottle", message));
        _viewModel.RequestUpdateCheck += () => _ = CheckForUpdatesAsync(manual: true);
        MainWindow = window;
        RestoreWindowPlacement(window, settings.Current);

        CreateTrayIcon();
        if (!settings.Current.StartMinimized)
            window.Show();

        // A saved "on" that could not be restored has to be told now that somebody listens.
        _viewModel.RestoreEngine();

        _ = CheckForUpdatesAsync(manual: false);
    }

    private async Task CheckForUpdatesAsync(bool manual)
    {
        var loc = LocalizationService.Instance;
        var owner = Windows.OfType<SettingsWindow>().FirstOrDefault() ?? MainWindow;
        if (_updates is not { } updates || _checkingForUpdates) return;
        _checkingForUpdates = true;

        try
        {
            UpdateCheckResult result = await updates.CheckAsync();
            if (!result.IsUpdateAvailable)
            {
                if (manual) StyledMessageBox.Info(owner, loc["Update.Title"], loc["Update.None"]);
                return;
            }

            string version = "v" + (result.LatestVersion?.ToString(3) ?? result.Tag?.TrimStart('v', 'V') ?? string.Empty);

            // Portable build: no in-place install — offer the download page.
            if (!updates.CanSelfInstall || result.SetupAssetUrl is null || result.SetupAssetSha256 is null)
            {
                if (StyledMessageBox.Confirm(owner, loc["Update.Title"], loc.Format("Update.PortableConfirmFormat", version)))
                    updates.OpenReleasePage(result);
                return;
            }

            if (!StyledMessageBox.Confirm(owner, loc["Update.Title"], loc.Format("Update.ConfirmFormat", version)))
                return;

            var progressDialog = new ProgressDialog(loc["Update.Title"], loc.Format("Update.DownloadingStatusFormat", version));
            if (owner is { IsVisible: true }) progressDialog.Owner = owner;
            else progressDialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            progressDialog.Show();

            try
            {
                var progress = new Progress<double>(p => progressDialog.Report(p * 100));
                string installer = await updates.DownloadAsync(result, progress, progressDialog.Token);
                if (progressDialog.IsVisible) progressDialog.Close();

                // Release the WinDivert driver (close its handle) so the installer
                // can replace WinDivert64.sys, then launch it and exit.
                _engine?.Stop();
                updates.RunInstaller(installer);
                ExitApplication();
            }
            catch (OperationCanceledException)
            {
                if (progressDialog.IsVisible) progressDialog.Close();
            }
            catch (Exception ex)
            {
                if (progressDialog.IsVisible) progressDialog.Close();
                StyledMessageBox.Error(owner, loc["Update.Title"], ex.Message);
            }
        }
        catch (Exception ex)
        {
            if (manual) StyledMessageBox.Error(owner, loc["Update.Title"], ex.Message);
        }
        finally
        {
            _checkingForUpdates = false;
        }
    }

    private static void RestoreWindowPlacement(Window window, NetThrottle.Core.Settings.AppSettings s)
    {
        if (s.WindowWidth is > 0 && s.WindowHeight is > 0 && s.WindowLeft is { } left && s.WindowTop is { } top)
        {
            double vsL = SystemParameters.VirtualScreenLeft, vsT = SystemParameters.VirtualScreenTop;
            double vsR = vsL + SystemParameters.VirtualScreenWidth, vsB = vsT + SystemParameters.VirtualScreenHeight;
            // Keep the window on a screen (guards against unplugged monitors).
            if (left + 80 < vsR && top + 40 < vsB && left + s.WindowWidth.Value > vsL && top + s.WindowHeight.Value > vsT)
            {
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = left;
                window.Top = top;
                window.Width = s.WindowWidth.Value;
                window.Height = s.WindowHeight.Value;
            }
        }
        if (s.WindowMaximized)
            window.WindowState = WindowState.Maximized;
    }

    private void SaveWindowPlacement(Window window)
    {
        if (_settings is null) return;
        var s = _settings.Current;
        var bounds = window.RestoreBounds; // normal-state bounds, even while maximized
        if (!bounds.IsEmpty)
        {
            s.WindowLeft = bounds.Left;
            s.WindowTop = bounds.Top;
            s.WindowWidth = bounds.Width;
            s.WindowHeight = bounds.Height;
        }
        s.WindowMaximized = window.WindowState == WindowState.Maximized;
        _settings.Save();
    }

    internal static ContextMenu CreateTrayMenu(Action open, Action exit)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("Tray.Open", open));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Tray.Exit", exit));
        return menu;

        static MenuItem Item(string key, Action action)
        {
            var item = new MenuItem();
            item.SetBinding(HeaderedItemsControl.HeaderProperty,
                new Binding($"[{key}]") { Source = LocalizationService.Instance });
            item.Click += (_, _) => action();
            return item;
        }
    }

    private void CreateTrayIcon()
    {
        var menu = CreateTrayMenu(ShowMainWindow, ExitApplication);

        _tray = new TaskbarIcon
        {
            ToolTipText = "NetThrottle",
            ContextMenu = menu,
            Visibility = Visibility.Visible,
        };
        try
        {
            _tray.IconSource = BitmapFrame.Create(
                new Uri("pack://application:,,,/icon.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        }
        catch { /* icon load failure is non-fatal */ }

        _tray.TrayLeftMouseUp += (_, _) => ShowMainWindow();
        _tray.TrayMouseDoubleClick += (_, _) => ShowMainWindow();
        ShowTrayIcon(_tray);
    }

    /// <summary>Right after sign-in the taskbar may not exist yet. The limits must not wait for
    /// it: the icon is tried again until it can be shown.</summary>
    private static void ShowTrayIcon(TaskbarIcon tray)
    {
        if (TryShow()) return;

        var retry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        retry.Tick += (_, _) => { if (tray.IsDisposed || TryShow()) retry.Stop(); };
        retry.Start();

        bool TryShow()
        {
            try
            {
                tray.ForceCreate();
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_exiting || sender is not Window window) return;

        // Hide to tray instead of exiting.
        e.Cancel = true;
        SaveWindowPlacement(window);
        window.Hide();

        if (!_trayHintShown)
        {
            try { _tray?.ShowNotification(title: "NetThrottle", message: LocalizationService.Instance["Tray.Hint"]); }
            catch { /* notifications can be disabled by the OS */ }
            _trayHintShown = true;
        }
    }

    private void ShowMainWindow()
    {
        if (MainWindow is not { } window) return;
        window.Show();
        if (window.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(window); // back to maximized if it was
        window.Activate();
        window.Topmost = true;
        window.Topmost = false;
    }

    private void ExitApplication()
    {
        _exiting = true;
        if (MainWindow is { } window) SaveWindowPlacement(window);
        if (_tray is not null)
        {
            _tray.Visibility = Visibility.Collapsed;
            _tray.Dispose();
            _tray = null;
        }
        Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        if (e.Cancel) return;
        _exiting = true;
        if (MainWindow is { } window) SaveWindowPlacement(window);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _viewModel?.Shutdown();
        _engine?.Dispose();
        _tray?.Dispose();
        _showWait?.Unregister(null);
        _showSignal?.Dispose();
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
