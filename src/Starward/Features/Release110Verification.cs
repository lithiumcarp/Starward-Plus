using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Starward.Core;
using Starward.Core.HoYoPlay;
using Starward.Features.GameInstall;
using Starward.Features.GameLauncher;
using Starward.Features.GameSelector;
using Starward.GameInstall;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Starward.Features.GameRecord;
using Starward.Features.GameRecord.DailyNote;
using Starward.Features.Passport;

namespace Starward.Features;

internal static class Release110Verification
{
    internal static async Task<string[]> RunAsync()
    {
        var checks = new List<string>();
        void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); checks.Add(message); }
        int savedUnit = AppConfig.GetValue(0, "DownloadSpeedUnit");
        int savedRate = DownloadDisplayPreferences.Rate;
        DownloadDisplayPreferences.Rate = 1;
        var root = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.DarkSlateGray) };
        var button = new StartGameButton { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(24), GameState = GameState.Installing };
        root.Children.Add(button);
        var window = new Window { Content = root, Title = "Starward Plus · 1.1.0 验证" };
        Point cursor = new(900, 600);
        button.PointerPosition = () => cursor;
        try
        {
            int savedDayStart = AppConfig.PlayTimeDayStartHour;
            try
            {
                AppConfig.PlayTimeDayStartHour = 4;
                var beforeReset = new DateTimeOffset(new DateTime(2026, 12, 10, 3, 30, 0, DateTimeKind.Local));
                Check(GameOverviewPanel.TodayStart(beforeReset).LocalDateTime == new DateTime(2026, 12, 9, 4, 0, 0), "Today overview follows the existing 04:00 daily reset preference");
            }
            finally { AppConfig.PlayTimeDayStartHour = savedDayStart; }
            window.Activate();
            window.AppWindow.Resize(new Windows.Graphics.SizeInt32(1440, 1080));
            await Task.Delay(100);
            var task = new GameInstallProgress
            {
                GameId = new GameId("plus-download-probe", "hk4e_cn"), LauncherConfig = new("test", 1, 1, ServerRegion.miHoYo, false),
                State = RunnerState.Running, Step = RunnerStep.Downloading, Operation = GameInstallOperation.Install,
                InstallPath = AppContext.BaseDirectory, WorkerProcessId = Environment.ProcessId,
                NetworkTotalBytes = 30_000_000_000, NetworkFinishedBytes = 12_000_000_000,
                NetworkDownloadSpeed = 10_000_000, StorageTotalBytes = 40_000_000_000, StorageFinishedBytes = 12_000_000_000,
                PercentProgress = .4, RemainTimeSeconds = 1800, CurrentStep = 2, TotalStep = 4,
                ProgressDisplay = ProgressDisplay.NetworkBytes | ProgressDisplay.NetworkSpeed | ProgressDisplay.StorageBytes,
            };
            Check(GameInstallProgress.FromDTO(task.ToDTO()).WorkerProcessId == Environment.ProcessId, "Progress protocol carries the actual installer worker PID");
            Check(ReferenceEquals(DownloadTelemetry.ForGame(task.GameId), DownloadTelemetry.ForGame(new GameId(task.GameId.Id, task.GameId.GameBiz))),
                "Download telemetry survives recreation of its game page");
            for (int unit = 0; unit < 3; unit++)
            {
                AppConfig.SetValue(unit, "DownloadSpeedUnit");
                Check(GameInstallProgressDisplay.FormatSpeed(10_000_000) == new[] { "10.00 MB/s", "10000.0 KB/s", "80.00 Mbps" }[unit], "Download speed unit conversion " + unit);
            }
            var telemetry = new DownloadTelemetry();
            telemetry.Update(task);
            await Task.Delay(1050);
            task.Timestamp++;
            task.StorageFinishedBytes += 20_000_000;
            telemetry.Update(task);
            Check(telemetry.Samples.Count == 2 && telemetry.Samples.Last().Storage > 0, "Changing progress timestamps retain history and produce storage throughput");
            task.Step = RunnerStep.Decompressing;
            task.StorageFinishedBytes = 0;
            telemetry.Update(task);
            Check(double.IsNaN(telemetry.Samples.Last().Storage), "Stage reset leaves a graph break instead of a false speed spike");
            task.State = RunnerState.Paused;
            telemetry.Update(task);
            var paused = telemetry.ActiveTime;
            await Task.Delay(80);
            telemetry.Update(task);
            Check(telemetry.ActiveTime == paused, "Paused task stops accumulating active duration");
            task.State = RunnerState.Running;
            task.Step = RunnerStep.Downloading;
            button.UpdateGameInstallTaskState(task);
            var action = (FrameworkElement)button.FindName("Grid_Root");
            Rect Bounds(FrameworkElement element) => element.TransformToVisual(root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            Point Center(Rect rect) => new(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
            cursor = Center(Bounds(action));
            button.OpenProgressPopup();
            await Task.Delay(120);
            var popup = (Popup)button.FindName("Popup_GameInfoOrDownloadProgress");
            var surface = (Grid)button.FindName("ProgressSurface");
            Check(popup.IsOpen && surface.Background is AcrylicBrush, "Download hover card opens with live acrylic");
            var viewport = (FrameworkElement)button.FindName("ProgressViewport");
            bool FitsRoot() => Bounds(viewport).Left >= 0 && Bounds(viewport).Top >= 0 && Bounds(viewport).Right <= button.XamlRoot.Size.Width + 1 && Bounds(viewport).Bottom <= button.XamlRoot.Size.Height + 1;
            Check(FitsRoot(), $"Compact download card fits inside the actual window near the right edge ({Bounds(viewport)} in {button.XamlRoot.Size})");
            cursor = Center(Bounds(surface));
            button.CheckDownloadHover();
            Check(popup.IsOpen, "Moving from button into card keeps download popup open");
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            typeof(StartGameButton).GetMethod("ToggleDownloadDetails_Click", flags)!.Invoke(button, new object[] { button, new RoutedEventArgs() });
            await Task.Delay(100);
            cursor = Center(Bounds((FrameworkElement)button.FindName("DownloadDetails")));
            button.CheckDownloadHover();
            Check(popup.IsOpen && surface.ActualWidth > 400, "Expanded download details remain within the hover region");
            Check(FitsRoot(), "Expanded download card stays fully inside the actual window");
            var image = new RenderTargetBitmap();
            await image.RenderAsync(surface);
            await SaveImageAsync(image, "plus-download-details.png");
            button.PointerPosition = () => Center(Bounds(viewport));
            window.AppWindow.Resize(new Windows.Graphics.SizeInt32(1020, 780));
            await Task.Delay(180);
            cursor = Center(Bounds(viewport));
            button.CheckDownloadHover();
            Check(popup.IsOpen && FitsRoot(), $"Resizing the window repositions and constrains the expanded download card ({popup.IsOpen}, {Bounds(viewport)} in {button.XamlRoot.Size})");
            button.PointerPosition = () => cursor;
            typeof(StartGameButton).GetMethod("ToggleDownloadDetails_Click", flags)!.Invoke(button, new object[] { button, new RoutedEventArgs() });
            var settings = (Flyout)button.FindName("DownloadSettings");
            settings.ShowAt(surface);
            await Task.Delay(120);
            Check(((ComboBox)button.FindName("DisplayRefreshRate")).Items.Count == 3, "Download settings offer fast, standard and slow display rates");
            ((ComboBox)button.FindName("DisplayRefreshRate")).SelectedIndex = 0;
            Check(DownloadDisplayPreferences.Interval.TotalSeconds == .5, "Fast display refresh setting persists and takes effect");
            ((ComboBox)button.FindName("DisplayRefreshRate")).SelectedIndex = 2;
            Check(DownloadDisplayPreferences.Interval.TotalSeconds == 2, "Slow display refresh setting persists and takes effect");
            ((ComboBox)button.FindName("DisplayRefreshRate")).SelectedIndex = 1;
            settings.Hide();
            cursor = Center(Bounds(action));
            button.CheckDownloadHover();
            Check(popup.IsOpen, "Returning from details to action button keeps popup open");
            cursor = new Point(0, 0);
            button.CheckDownloadHover();
            Check(!popup.IsOpen, "Leaving both button and download card closes immediately");
            await Task.Delay(60);
            Check(((ScrollViewer)button.FindName("DownloadDetailsScroll")).Visibility == Visibility.Collapsed, "Closing hover resets expansion state");
            var panel = new GameOverviewPanel { Margin = new Thickness(28), VerticalAlignment = VerticalAlignment.Top };
            root.Children.Clear();
            root.Children.Add(panel);
            var games = new[] { new InstalledGameModel { GameId = new("probe-genshin", "hk4e_cn"), GameName = "原神", LauncherName = "miHoYo", GameIcon = "ms-appx:///Assets/logo.png" } };
            panel.Show(games, 1);
            await Task.Delay(150);
            Check(((StackPanel)((ScrollViewer)panel.Content).Content).Children.Count == 1, "Playtime overview builds a row through its normal entry point");
            await image.RenderAsync(root);
            await SaveImageAsync(image, "plus-overview-time.png");
            panel.Show(games, 3);
            panel.Show(games, 2);
            await Task.Delay(150);
            Check(((StackPanel)((ScrollViewer)panel.Content).Content).Children.Count == 1, "Rapid overview tab switches settle on the final requested page");
            panel.Stop();
            window.AppWindow.Resize(new Windows.Graphics.SizeInt32(1600, 1080));
            var account = new PassportUserInfoModel { Aid = 91940, Region = ServerRegion.miHoYo };
            var names = new[] { "崩坏3", "原神", "崩坏：星穹铁道", "星布谷地", "绝区零" };
            var codes = new[] { "bh3_cn", "hk4e_cn", "hkrpg_cn", "hyg_cn", "nap_cn" };
            var gamesFive = codes.Select((code, i) => new InstalledGameModel { GameId = new("plus-layout-" + i, code), GameName = names[i], LauncherName = "miHoYo", GameIcon = PinnedGameIcon.GetGameIcon(new GameBiz(code).Game) ?? "ms-appx:///Assets/logo.png" }).ToArray();
            var roles = codes.Select((code, i) => new Starward.Core.GameRecord.GameRecordRole { Aid = account.Aid, Uid = 919400 + i, GameBiz = code, Nickname = "测试角色", Level = 56, Region = "cn_gf01", RegionName = "测试区服", Cookie = "", HeadIcon = "" }).ToArray();
            GameRecordRoleService.AddGameRoles(roles);
            try
            {
                panel.AccountProvider = _ => account;
                panel.SnapshotProvider = (game, _, _, _) => Task.FromResult(new DailyNoteSnapshot(roles.Single(role => role.GameBiz == game.GameBiz.Value), NoteFields.ForGame(game.GameBiz.Game).Select(field => new NoteMetric(field.Key, "128", "/ 200", 64)).ToArray(), DateTimeOffset.Now));
                var rows = (StackPanel)((ScrollViewer)panel.Content).Content;
                for (int tab = 1; tab <= 3; tab++)
                {
                    panel.Show(gamesFive, tab);
                    await Task.Delay(220);
                    root.UpdateLayout();
                    Check(rows.Children.Count == 5 && rows.Children.OfType<FrameworkElement>().All(row => row.ActualHeight <= 95), "Five installed games use compact rows in overview tab " + tab);
                    await image.RenderAsync(root);
                    await SaveImageAsync(image, "plus-overview-compact-" + tab + ".png");
                }
            }
            finally { panel.Stop(); foreach (var role in roles) GameRecordRoleService.DeleteGameRole(role); }
            var catalogue = new LauncherConfigView();
            root.Children.Clear();
            root.Children.Add(catalogue);
            await Task.Delay(180);
            var tabs = (ListBox)catalogue.FindName("OverviewTabs");
            tabs.SelectedIndex = 3;
            await Task.Delay(120);
            root.UpdateLayout();
            var selectedTab = (ListBoxItem)tabs.Items[3];
            selectedTab.ApplyTemplate();
            Check(VisualTreeHelper.GetChild(selectedTab, 0) is Border { CornerRadius.TopLeft: 8 } && ((TextBlock)catalogue.FindName("OverviewHint")).Visibility == Visibility.Visible,
                "The actual overview selector uses rounded tabs and shows the note settings hint");
            await image.RenderAsync(root);
            await SaveImageAsync(image, "plus-overview-selector.png");
        }
        finally
        {
            AppConfig.SetValue(savedUnit, "DownloadSpeedUnit");
            DownloadDisplayPreferences.Rate = savedRate;
            button.PointerPosition = () => new Point(-100, -100);
            window.Close();
        }
        return checks.ToArray();
    }

    internal static async Task SaveImageAsync(RenderTargetBitmap image, string filename)
    {
        using var file = File.Create(Path.Combine(AppConfig.CacheFolder, filename));
        using var stream = file.AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)image.PixelWidth, (uint)image.PixelHeight, 96, 96, (await image.GetPixelsAsync()).ToArray());
        await encoder.FlushAsync();
    }
}
