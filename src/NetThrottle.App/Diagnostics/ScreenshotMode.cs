using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Hwans.Wpf.Diagnostics;
using NetThrottle.App.Dialogs;
using NetThrottle.App.Localization;
using NetThrottle.App.Services;
using NetThrottle.App.ViewModels;
using NetThrottle.Core.Models;
using NetThrottle.Core.Settings;

namespace NetThrottle.App.Diagnostics;

/// <summary>
/// Development aid: <c>--screenshot &lt;png&gt; [--page main|settings|dialog|error|progress|menu] [--theme Dark|Light|HighContrast]
/// [--glass Mica|Acrylic] [--lang en|ko] [--dpi 144] [--size 900x500] [--stopped]</c> renders a window with made-up data to a
/// file and exits. It touches neither the engine nor the user's settings. Binding errors go to <c>&lt;png&gt;.binding.log</c>.
/// </summary>
internal static class ScreenshotMode
{
    private sealed class DemoProcesses : IProcessListProvider
    {
        public IReadOnlyList<string> GetRunningProcessNames() =>
        [
            "backup.exe", "browser.exe", "chat.exe", "cloud-sync.exe", "explorer.exe", "game.exe", "mail.exe", "music.exe",
            "notes.exe", "photo-editor-with-a-rather-long-name-that-does-not-fit-into-its-column.exe", "svchost.exe", "System.exe", "terminal.exe", "updater.exe", "video.exe",
        ];
    }

    private sealed class DemoSettings : ISettingsService
    {
        public AppSettings Current { get; } = new();
        public string Path => @"C:\Users\me\AppData\Roaming\NetThrottle\settings.json";
        public void Save() { }
    }

    public static bool TryRun(Application app, string[] args)
    {
        if (Value(args, "--screenshot") is not { } file) return false;
        _ = RunAsync(app, args, Path.GetFullPath(file));
        return true;
    }

    private static string? Value(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static async Task RunAsync(Application app, string[] args, string file)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        int exitCode = 1;
        try
        {
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Listeners.Add(new TextWriterTraceListener(file + ".binding.log"));
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;

            var settings = new DemoSettings();
            settings.Current.Theme = Value(args, "--theme") ?? "Dark";
            settings.Current.Glass = Value(args, "--glass") ?? "None";
            settings.Current.Rules =
            [
                new ThrottleRule { ProcessName = "backup.exe", UploadBytesPerSec = 625_000 },
                new ThrottleRule { ProcessName = "cloud-sync.exe", DownloadBytesPerSec = 1_250_000, UploadBytesPerSec = 250_000 },
                new ThrottleRule { ProcessName = "installer.exe", DownloadBytesPerSec = 2_500_000 },
                new ThrottleRule { ProcessName = "video.exe", Protocol = ProtocolKind.Udp, DownloadBytesPerSec = 3_125_000 },
            ];
            LocalizationService.Instance.Initialize(Path.Combine(AppContext.BaseDirectory, "locales"), Value(args, "--lang") ?? "en");
            AppearanceService.Apply(settings.Current.Theme, settings.Current.Glass);

            var viewModel = new MainViewModel(new EngineController(), settings, new DemoProcesses());
            viewModel.StopTimers();
            if (!args.Contains("--stopped")) FillInRates(viewModel);

            var loc = LocalizationService.Instance;
            Window? window = (Value(args, "--page") ?? "main") switch
            {
                "main" => new MainWindow { DataContext = viewModel },
                "settings" => new SettingsWindow { DataContext = viewModel },
                "dialog" => new MessageDialog(loc["Update.Title"], loc.Format("Update.ConfirmFormat", "v9.9.9"), MessageKind.Question),
                "error" => new MessageDialog("NetThrottle", loc.Format("Msg.EngineFailed", "Win32 error 2."), MessageKind.Error),
                "progress" => new ProgressDialog(loc["Update.Title"], loc.Format("Update.DownloadingStatusFormat", "v9.9.9")),
                _ => null,
            };

            if (window is null)
            {
                await RenderMenuAsync(file);
            }
            else
            {
                if (window is ProgressDialog progress) progress.Report(42);
                if (Value(args, "--size")?.Split('x') is [var width, var height])
                {
                    window.Width = double.Parse(width, CultureInfo.InvariantCulture);
                    window.Height = double.Parse(height, CultureInfo.InvariantCulture);
                }
                window.Show();
                if (int.TryParse(Value(args, "--dpi"), out int dpi)) Snapshot.SimulateDpi(window, dpi);
                await Task.Delay(1500);
                Snapshot.Save(window, file);
            }
            exitCode = 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(file + ".error.log", ex.ToString());
        }
        finally
        {
            PresentationTraceSources.DataBindingSource.Flush();
            app.Shutdown(exitCode);
        }
    }

    private static void FillInRates(MainViewModel viewModel)
    {
        viewModel.EngineEnabled = true;
        (string Name, double Down, double Up)[] rates =
        [
            ("backup.exe", 4_200, 611_000), ("browser.exe", 2_310_000, 48_000), ("chat.exe", 1_900, 2_400),
            ("cloud-sync.exe", 1_180_000, 236_000), ("game.exe", 38_000, 21_000), ("video.exe", 3_040_000, 9_000),
        ];
        foreach (var row in viewModel.Entries.Where(r => r.IsRunning))
        {
            var rate = rates.FirstOrDefault(r => r.Name == row.ProcessName);
            row.SetRates(rate.Down, rate.Up);
        }
        viewModel.SetTotals(rates.Sum(r => r.Down), rates.Sum(r => r.Up));
    }

    private static async Task RenderMenuAsync(string file)
    {
        var menu = App.CreateTrayMenu(() => { }, () => { });
        menu.Placement = PlacementMode.AbsolutePoint;
        menu.HorizontalOffset = menu.VerticalOffset = 200;
        menu.IsOpen = true;
        await Task.Delay(500);
        // Without a real pointer nothing is ever highlighted; switch it on to see how it looks.
        typeof(MenuItem).GetProperty(nameof(MenuItem.IsHighlighted))?.SetValue(menu.Items[0], true);
        await Task.Delay(300);
        Snapshot.Save(menu, file);
        menu.IsOpen = false;
    }
}
