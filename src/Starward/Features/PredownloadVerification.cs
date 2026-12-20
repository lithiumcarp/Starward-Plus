using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Starward.Core.HoYoPlay;
using Starward.Core;
using Starward.Features.GameInstall;
using Starward.GameInstall;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Graphics.Imaging;

namespace Starward.Features;

internal static class PredownloadVerification
{
    internal static async Task<string[]> RunAsync()
    {
        var checks = new List<string>();
        void Check(bool ok, string text) { if (!ok) throw new InvalidOperationException(text); checks.Add(text); }
        int savedUnit = AppConfig.GetValue(0, "DownloadSpeedUnit");
        int savedRate = DownloadDisplayPreferences.Rate;
        var root = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.DarkSlateGray) };
        var button = new PreDownloadButton { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(24) };
        var window = new Window { Content = root, Title = "Starward Plus · 预下载验证" };
        Point cursor = new(-100, -100);
        button.PointerPosition = () => cursor;
        root.Children.Add(button);
        T Element<T>(string name) => (T)button.FindName(name);
        Rect Bounds(FrameworkElement element) => element.TransformToVisual(root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        Point Center(FrameworkElement element) { var r = Bounds(element); return new(r.X + r.Width / 2, r.Y + r.Height / 2); }
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        void Toggle() => typeof(PreDownloadButton).GetMethod("ToggleDownloadDetails_Click", flags)!.Invoke(button, new object[] { button, new RoutedEventArgs() });
        try
        {
            window.Activate();
            window.AppWindow.Resize(new Windows.Graphics.SizeInt32(1440, 1080));
            await Task.Delay(100);
            var popup = Element<Popup>("Popup_DownloadProgress");
            var anchor = Element<Grid>("Grid_Root");
            var surface = Element<Grid>("ProgressSurface");
            var viewport = Element<ScrollViewer>("ProgressViewport");
            bool Fits() { var r = Bounds(viewport); return r.Left >= 0 && r.Top >= 0 && r.Right <= button.XamlRoot.Size.Width + 1 && r.Bottom <= button.XamlRoot.Size.Height + 1; }
            cursor = Center(anchor);
            button.OpenProgressPopup();
            Check(!popup.IsOpen, "Idle predownload does not show empty progress");
            button.IsPredownloadFinished = true;
            button.OpenProgressPopup();
            await Task.Delay(80);
            Check(popup.IsOpen && button.ProgressRingValue == 100 && button.ProgressPercentText == "100%" && !button.IsButtonEnabled,
                "Previously finished predownload shows a complete card without a live task");
            Check(!Element<Button>("DownloadDetailsButton").IsEnabled, "Finished predownload without history disables empty details");
            button.IsPredownloadFinished = false;
            var task = new GameInstallProgress
            {
                GameId = new("plus-predownload-probe", "hk4e_cn"), LauncherConfig = new("test", 1, 1, ServerRegion.miHoYo, false),
                Operation = GameInstallOperation.Predownload, State = RunnerState.Running, Step = RunnerStep.Downloading,
                InstallPath = AppContext.BaseDirectory, WorkerProcessId = Environment.ProcessId, Timestamp = 1,
                NetworkTotalBytes = 10_000_000_000, NetworkFinishedBytes = 4_000_000_000, NetworkDownloadSpeed = 10_000_000,
                PercentProgress = .4, CurrentStep = 2, TotalStep = 3, RemainTimeSeconds = 600,
                ProgressDisplay = ProgressDisplay.NetworkBytes | ProgressDisplay.NetworkSpeed,
            };
            button.UpdateGameInstallTaskState(task);
            button.OpenProgressPopup();
            await Task.Delay(180);
            Check(popup.IsOpen && surface.Background is AcrylicBrush && surface.CornerRadius.TopLeft == 14 && Math.Abs(surface.ActualWidth - 300) <= 1 / button.XamlRoot.RasterizationScale && Fits(),
                "Predownload uses the ordinary live acrylic surface and fits the right window edge");
            Check(button.ProgressRingValue == 40 && button.ProgressPercentText == "40.0%" && button.DownloadBytesText is not null,
                "Predownload card binds exact progress, bytes and remaining time");
            Check(button.InstallBytesText is null, "Network-only predownload omits a nonexistent installation row");
            var progress = FindProgress(surface);
            Check(progress is { IsIndeterminate: false, Value: 40 }, "Predownload progress bar uses the real progress value");
            await SaveAsync(surface, "plus-predownload-compact.png");
            cursor = Center(surface);
            button.CheckDownloadHover();
            Check(popup.IsOpen, "Pointer can travel from predownload button into the card");
            var settings = Element<Flyout>("DownloadSettings");
            settings.ShowAt(Element<Button>("DownloadSettingsButton"));
            await Task.Delay(80);
            var units = Element<ComboBox>("SpeedUnit");
            units.SelectedIndex = 2;
            Check(button.DownloadSpeedText == "80.00 Mbps", "Predownload speed unit applies immediately to existing progress");
            var rates = Element<ComboBox>("DisplayRefreshRate");
            rates.SelectedIndex = 0;
            Check(DownloadDisplayPreferences.Interval.TotalSeconds == .5, "Predownload fast refresh shares ordinary download preferences");
            rates.SelectedIndex = 2;
            Check(DownloadDisplayPreferences.Interval.TotalSeconds == 2, "Predownload slow refresh shares ordinary download preferences");
            rates.SelectedIndex = 1;
            units.SelectedIndex = 0;
            settings.Hide();
            await Task.Delay(1050);
            task.Timestamp++;
            button.UpdateGameInstallTaskState(task);
            Toggle();
            await Task.Delay(100);
            cursor = Center(Element<DownloadDetailsView>("DownloadDetails"));
            button.CheckDownloadHover();
            Check(popup.IsOpen && Fits() && Math.Abs(surface.ActualWidth - 430) <= 1 / button.XamlRoot.RasterizationScale, $"Expanded predownload chart stays inside the hover region and window ({popup.IsOpen}, {Bounds(viewport)} in {button.XamlRoot.Size}, width {surface.ActualWidth})");
            var detailsBody = (StackPanel)Element<DownloadDetailsView>("DownloadDetails").Content;
            Check(((TextBlock)detailsBody.Children[0]).Text == "预下载详情", "Predownload details describe the correct operation");
            await SaveAsync(surface, "plus-predownload-expanded.png");
            button.PointerPosition = () => Center(viewport);
            window.AppWindow.Resize(new Windows.Graphics.SizeInt32(920, 700));
            await Task.Delay(140);
            Check(popup.IsOpen && Fits(), "Expanded predownload card repositions when the window shrinks");
            button.PointerPosition = () => cursor;
            cursor = new(-100, -100);
            button.CheckDownloadHover();
            Check(!popup.IsOpen, "Leaving predownload button and card closes immediately");
            await Task.Delay(60); // WinUI dispatches Popup.Closed after IsOpen becomes false.
            Check(Element<ScrollViewer>("DownloadDetailsScroll").Visibility == Visibility.Collapsed,
                "Closed predownload resets its expansion state");
            task.State = RunnerState.Paused;
            button.UpdateGameInstallTaskState(task);
            Check(button.DownloadSpeedText is null && button.RemainTimeText is null && button.IsButtonEnabled, "Paused predownload retains progress and hides stale speed and ETA");
            int invoked = 0;
            button.PredownloadCommand = new RelayCommand(() => { invoked++; task.State = task.State == RunnerState.Running ? RunnerState.Paused : RunnerState.Running; button.UpdateGameInstallTaskState(task); });
            var provider = (IInvokeProvider)new ButtonAutomationPeer(Element<Button>("Button_PreDownloadGame")).GetPattern(PatternInterface.Invoke);
            provider.Invoke();
            await Task.Delay(30);
            Check(invoked == 1 && button.State == RunnerState.Running, "Predownload action still invokes the existing continue command");
            provider.Invoke();
            await Task.Delay(30);
            Check(invoked == 2 && button.State == RunnerState.Paused, "Predownload action still invokes the existing pause command");
            task.State = RunnerState.Error;
            task.ErrorMessage = "isolated predownload failure";
            button.UpdateGameInstallTaskState(task);
            Check(button.ErrorMessage == task.ErrorMessage && button.IsButtonEnabled, "Failed predownload exposes the error and remains retryable");
            task.State = RunnerState.Running;
            task.Step = RunnerStep.Verifying;
            task.ProgressDisplay = ProgressDisplay.StorageBytes;
            task.StorageFinishedBytes = 20;
            task.StorageTotalBytes = 100;
            button.UpdateGameInstallTaskState(task);
            Check(button.InstallBytesText is not null && button.InstallBytesLabel == Lang.StartGameButton_Verify && button.ErrorMessage is null,
                "Predownload verification shows its actual byte phase and clears earlier errors");
            task.State = RunnerState.Finish;
            button.UpdateGameInstallTaskState(task);
            cursor = Center(anchor);
            button.OpenProgressPopup();
            await Task.Delay(80);
            Check(popup.IsOpen && button.ProgressPercentText == "100%" && button.ProgressRingValue == 100 && !button.IsButtonEnabled,
                "Predownload completion preserves a readable full progress card");
            root.Children.Remove(button);
            await Task.Delay(50);
            var timer = (DispatcherQueueTimer)typeof(PreDownloadButton).GetField("_hoverTimer", flags)!.GetValue(button)!;
            Check(!popup.IsOpen && !timer.IsRunning, "Unloading predownload releases its popup and hover timer");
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

    private static ProgressBar? FindProgress(DependencyObject node)
    {
        if (node is ProgressBar bar) return bar;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            if (FindProgress(VisualTreeHelper.GetChild(node, i)) is { } found) return found;
        return null;
    }

    private static async Task SaveAsync(UIElement element, string name)
    {
        var image = new RenderTargetBitmap();
        await image.RenderAsync(element);
        using var file = File.Create(Path.Combine(AppConfig.CacheFolder, name));
        using var stream = file.AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)image.PixelWidth, (uint)image.PixelHeight, 96, 96, (await image.GetPixelsAsync()).ToArray());
        await encoder.FlushAsync();
    }
}
