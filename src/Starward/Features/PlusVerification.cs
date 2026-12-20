using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Media;
using Starward.Features.Background;
using Starward.Features.ViewHost;
using Starward.Features.Setting;
using Starward.Features.GameSelector;
using Starward.Helpers;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using System.Diagnostics;

namespace Starward.Features;

/// <summary>Explicit opt-in diagnostics against real WinUI controls and isolated local fixtures.</summary>
internal static class PlusVerification
{
    internal static async Task RunAsync(MainWindow window)
    {
        var checks = new List<string>();
        var trace = new List<BackgroundTransitionFrame>();
        var frameIntervals = new List<double>();
        string? error = null;
        var previousMode = MotionPreferences.Mode;
        Window? testWindow = null;
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException(name);
            checks.Add(name);
            File.WriteAllText(Path.Combine(AppConfig.CacheFolder, "plus-native-progress.txt"), name);
        }
        try
        {
            Check(window.Title.Contains("Plus"), "Plus title");
            Check(AppConfig.AppVersion == PlusIdentity.Version, "Displayed and runtime Plus versions agree");
            Check(AppConfig.UserDataFolder == PlusIdentity.Paths.UserData, "Independent user database");
            Check(AppConfig.CacheFolder == PlusIdentity.Paths.Cache, "Independent cache");
            Check(PlusIdentity.MainInstanceKey.StartsWith("StarwardPlus."), "Independent GUI identity");
            Check(PlusIdentity.RpcPipeName(1, "test").StartsWith("StarwardPlus."), "Independent RPC identity");
            Check(PlusIdentity.LoginProtocol != "starward-hyp-login", "Independent login callback");
#if !DEBUG
            Starward.Features.Database.DatabaseService.AutoBackupToAppDataLocal();
            var backup = Directory.GetFiles(PlusIdentity.Paths.Backups, "StarwardDatabase_AutoBackup_*.7z")
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            Check(backup is not null, "Release automatic database backup creates an archive");
            using (var archive = new SharpSevenZip.SharpSevenZipExtractor(backup!))
            using (var restored = new MemoryStream())
            {
                Check(archive.ArchiveFileData.Count == 1, "Automatic archive contains one database");
                archive.ExtractFile(0, restored);
                string restoredPath = Path.Combine(AppConfig.CacheFolder, "plus-backup-restore.db");
                File.WriteAllBytes(restoredPath, restored.ToArray());
                using var database = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                {
                    DataSource = restoredPath, Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly, Pooling = false,
                }.ToString());
                database.Open();
                using var integrity = database.CreateCommand();
                integrity.CommandText = "PRAGMA integrity_check";
                Check(Equals(integrity.ExecuteScalar(), "ok"), "Automatic backup restores to an intact SQLite database");
            }
#endif
            var catalogue = (LauncherConfigView)MainView.Current.FindName("LauncherConfigView");
            Check(!catalogue.ReservationViewLoad, "Catalogue starts without lazy reservation details");
            catalogue.Open(null);
            catalogue.GoBackCommand.Execute(null);
            Check(catalogue.Visibility == Visibility.Collapsed && !catalogue.IsEnabled && !catalogue.IsHitTestVisible,
                "First catalogue Back without reservation details closes safely");
            catalogue.Close();
            Check(catalogue.Visibility == Visibility.Collapsed, "Repeated catalogue Close is safe");
            catalogue.Open(null);
            catalogue.Close();
            Check(catalogue.Visibility == Visibility.Collapsed && !catalogue.ReservationViewLoad,
                "Reopened catalogue closes without creating reservation details");
            for (int cycle = 0; cycle < 2; cycle++)
            {
                catalogue.Open(null);
                catalogue.ReservationViewLoad = true;
                await Task.Yield();
                var reservation = (GameReservationView)catalogue.FindName("ReservationView");
                reservation.IsEnabled = true;
                reservation.IsHitTestVisible = true;
                reservation.Opacity = 1;
                catalogue.GoBackCommand.Execute(null);
                Check(catalogue.Visibility == Visibility.Visible && catalogue.ReservationContent is null
                    && !reservation.IsEnabled && !reservation.IsHitTestVisible && reservation.Opacity == 0,
                    $"Reservation Back returns to catalogue, cycle {cycle + 1}");
                catalogue.GoBackCommand.Execute(null);
                Check(catalogue.Visibility == Visibility.Collapsed && !catalogue.ReservationViewLoad,
                    $"Second Back closes and unloads reservation, cycle {cycle + 1}");
                catalogue.Close();
                Check(catalogue.Visibility == Visibility.Collapsed, $"Close after reservation unload is safe, cycle {cycle + 1}");
            }
            catalogue.Open(null);
            catalogue.ReservationViewLoad = true;
            await Task.Yield();
            var activeReservation = (GameReservationView)catalogue.FindName("ReservationView");
            activeReservation.IsEnabled = true;
            activeReservation.IsHitTestVisible = true;
            activeReservation.Opacity = 1;
            catalogue.Close();
            Check(catalogue.Visibility == Visibility.Collapsed && !catalogue.ReservationViewLoad
                && !activeReservation.IsEnabled && !activeReservation.IsHitTestVisible && activeReservation.Opacity == 0,
                "Direct Close dismisses active reservation details safely");
            MotionPreferences.Mode = MotionMode.Full;
            var presenter = new BackgroundTransitionPresenter { Width = 800, Height = 450 };
            var frames = new List<BackgroundTransitionFrame>();
            long lastFrame = 0;
            presenter.FrameRendered += (_, frame) =>
            {
                frames.Add(frame); trace.Add(frame);
                long timestamp = Stopwatch.GetTimestamp();
                double interval = Stopwatch.GetElapsedTime(lastFrame, timestamp).TotalMilliseconds;
                if (lastFrame != 0 && frame.NewOpacity > 0 && frame.NewOpacity < 1)
                    frameIntervals.Add(interval);
                lastFrame = timestamp;
            };
            testWindow = new Window { Title = "Starward Plus · 动效验证", Content = presenter };
            testWindow.Activate();
            await WaitForCompositionFrameAsync();
            var a = new WriteableBitmap(128, 72);
            var b = new WriteableBitmap(128, 72);
            var c = new WriteableBitmap(72, 128);
            Fill(a, 160, 40, 25); Fill(b, 20, 130, 150); Fill(c, 110, 50, 160);
            await presenter.PresentAsync(a);
            frames.Clear();
            await presenter.PresentAsync(b);
            await WaitForBackgroundSampleAsync(frames);
            if (MotionPreferences.Enabled)
            {
                Check(frames.Any(f => f.NewOpacity > 0 && f.NewOpacity < 1), "Native background intermediate opacity");
                Check(frames.Any(f => f.NewX > 0 && f.NewScale > 1), "Native background movement and scale");
                Check(frames.All(f => f.OldOpacity == 1), "Opaque underlying background during overlap");
            }
            await presenter.PresentAsync(a);
            await presenter.PresentAsync(c);
            presenter.Width = 280;
            await Task.Delay(950);
            Check(!presenter.IsTransitioning, "Rapid A-B-A-C settles");
            Check(presenter.CurrentFrame.NewOpacity == 1 && presenter.CurrentFrame.NewX == 0, "Final pose after resize");
            Check(ReferenceEquals(presenter.CurrentSource, c) && presenter.ActiveLayers == 1, "Latest requested image wins");
            MotionPreferences.Mode = MotionMode.Light;
            frames.Clear();
            await presenter.PresentAsync(a);
            await WaitForBackgroundSampleAsync(frames);
            if (MotionPreferences.Enabled) Check(frames.Any(f => f.NewOpacity > 0 && f.NewOpacity < 1), "Light mode retains native crossfade");
            MotionPreferences.Mode = MotionMode.Off;
            await presenter.PresentAsync(b);
            Check(!presenter.IsTransitioning && presenter.CurrentFrame.NewX == 0, "Off mode settles immediately");
            testWindow.Close(); testWindow = null;
            await Task.Delay(80);
            Check(!presenter.IsTransitioning, "Unload removes rendering subscription");
            MotionPreferences.Mode = MotionMode.Full;
            MainView.Current.NavigateTo(typeof(SettingPage));
            await Task.Delay(380);
            var pageFrame = (Frame)MainView.Current.FindName("MainView_Frame");
            var originalPage = pageFrame.Content;
            Check(originalPage is SettingPage, "Native settings navigation completes");
            MainView.Current.NavigateTo(typeof(SettingPage));
            Check(ReferenceEquals(originalPage, pageFrame.Content), "Repeated native page invocation preserves instance");
            MotionPreferences.Mode = MotionMode.Off;
            Check(MainView.Current.MotionContentHost.IsLoaded, "Motion mode changes preserve loaded page");
            var firstDialog = new ContentDialog
            {
                Title = "Plus 动效验证", Content = "首次关闭动效检查", CloseButtonText = "关闭",
                XamlRoot = ((FrameworkElement)window.Content).XamlRoot,
            };
            var opened = new TaskCompletionSource<bool>();
            firstDialog.Opened += (_, _) => opened.TrySetResult(true);
            var showing = firstDialog.ShowWithMotionAsync();
            try
            {
                await opened.Task.WaitAsync(TimeSpan.FromSeconds(5));
                // Let all Opened handlers finish and WinUI publish its popup tree.
                await Task.Yield();
                var dialogStates = FindDialogStates(firstDialog) ??
                    VisualTreeHelper.GetOpenPopupsForXamlRoot(firstDialog.XamlRoot)
                        .Select(p => FindDialogStates(p.Child)).FirstOrDefault(g => g is not null)
                    ?? throw new InvalidOperationException("DialogShowingStates missing from actual popup tree");
                Check(dialogStates.Transitions.All(t => t.GeneratedDuration.HasTimeSpan && t.GeneratedDuration.TimeSpan == TimeSpan.Zero), "First native dialog respects Off before initial display");
            }
            finally { firstDialog.Hide(); await showing; }
            MotionPreferences.Mode = MotionMode.Full;
            checks.AddRange(await BackgroundNativeVerification.RunVideoAsync());
            checks.AddRange(await GameTypographyVerification.RunAsync());
            checks.AddRange(await SceneMotionVerification.RunAsync());
            checks.AddRange(await ExperienceVerification.RunAsync());
            checks.AddRange(await DailyNoteCardVerification.RunAsync());
            checks.AddRange(await Release110Verification.RunAsync());
            checks.AddRange(await PredownloadVerification.RunAsync());
            checks.AddRange(await Release120Verification.RunAsync());
            checks.AddRange(await Release121Verification.RunAsync());
            checks.AddRange(await PlayTimeReliabilityVerification.RunAsync());
            checks.AddRange(await HardeningVerification.RunAsync());
            var about = new AboutSetting();
            Check(((TextBlock)about.FindName("DeveloperCredit")).Text == "lithium_carp with Codex",
                "About displays the requested Plus developer credit");
            var notice = Path.Combine(AppContext.BaseDirectory, "Licenses", "LICENSE-Starward.txt");
            Check(AboutSetting.LicenseText.Contains("Copyright (c) 2023 Scighost") &&
                File.Exists(notice) && AboutSetting.LicenseText == File.ReadAllText(notice),
                "About and packaged notices preserve the identical upstream MIT text");
            var heatmap = new PlayTime.CalendarHeatmap { Width = 1060 };
            int Brightness(double value)
            {
                var color = ((SolidColorBrush)heatmap.LevelBrush(value, 28)!).Color;
                return 2126 * color.R + 7152 * color.G + 722 * color.B;
            }
            int[] levels = [1, 3, 6, 10, 15, 21, 28];
            Check(levels.Zip(levels.Skip(1)).All(pair => Brightness(pair.First) > Brightness(pair.Second)), "Seven positive heatmap levels get darker with play time");
            Check(heatmap.LevelBrush(-1, 28) is null && !ReferenceEquals(heatmap.LevelBrush(0, 28), heatmap.LevelBrush(1, 28)), "Zero and empty slots preserve their distinct treatments");
            heatmap.Days = Enumerable.Range(0, 365).Select(i => new PlayTime.HeatmapDayItem { Date = new DateOnly(2026, 1, 1).AddDays(i), Value = i % 28 }).ToList();
            var calendar = heatmap.Children.OfType<Canvas>().MaxBy(x => x.Children.Count)!;
            Check(calendar.Children.Count == 368 && calendar.Children.All(x => x is Border), "Full-year heatmap uses one visual element per day or padding slot");
            heatmap.Days = null;
            Check(calendar.Children.Count == 0, "Clearing heatmap removes its day visuals");
        }
        catch (Exception ex) { error = ex.ToString(); }
        finally
        {
            testWindow?.Close();
            MotionPreferences.Mode = previousMode;
            var report = new { Passed = error is null, Checks = checks, Frames = trace, Error = error,
                UiFrameIntervalsMs = frameIntervals,
                DllSHA256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(PlusVerification).Assembly.Location))),
                Time = DateTimeOffset.Now };
            Directory.CreateDirectory(AppConfig.CacheFolder);
            await File.WriteAllTextAsync(Path.Combine(AppConfig.CacheFolder, "plus-verification.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    private static async Task WaitForCompositionFrameAsync()
    {
        var rendered = new TaskCompletionSource<bool>();
        void OnRendering(object? sender, object args) => rendered.TrySetResult(true);
        CompositionTarget.Rendering += OnRendering;
        try { await rendered.Task.WaitAsync(TimeSpan.FromSeconds(3)); }
        finally { CompositionTarget.Rendering -= OnRendering; }
    }

    private static async Task WaitForBackgroundSampleAsync(List<BackgroundTransitionFrame> frames)
    {
        if (!MotionPreferences.Enabled) return;
        // Timer callbacks can run before a newly activated window has presented
        // a frame. Wait for the behavior being asserted, retaining the same
        // intermediate-frame assertions and a bounded failure timeout.
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (!frames.Any(f => f.NewOpacity > 0 && f.NewOpacity < 1)
            && elapsed.Elapsed < TimeSpan.FromSeconds(2))
            await Task.Delay(16);
    }

    private static void Fill(WriteableBitmap bitmap, byte red, byte green, byte blue)
    {
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        { pixels[i] = blue; pixels[i + 1] = green; pixels[i + 2] = red; pixels[i + 3] = 255; }
        using var stream = bitmap.PixelBuffer.AsStream();
        stream.Write(pixels);
        bitmap.Invalidate();
    }

    private static VisualStateGroup? FindDialogStates(DependencyObject? node)
    {
        if (node is null) return null;
        if (node is FrameworkElement element)
        {
            var found = VisualStateManager.GetVisualStateGroups(element).FirstOrDefault(g => g.Name == "DialogShowingStates");
            if (found is not null) return found;
        }
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var found = FindDialogStates(VisualTreeHelper.GetChild(node, i));
            if (found is not null) return found;
        }
        return null;
    }
}
