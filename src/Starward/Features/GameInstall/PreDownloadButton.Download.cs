using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Starward.Features.GameInstall;
using Starward.GameInstall;
using Starward.Helpers;
using System;
using Windows.Foundation;
using VirtualKey = Windows.System.VirtualKey;
using Vanara.PInvoke;
using CommunityToolkit.Mvvm.Messaging;
using Starward.Features.ViewHost;

namespace Starward.Features.GameInstall;

public sealed partial class PreDownloadButton
{
    private DispatcherQueueTimer _hoverTimer = null!;
    private DownloadTelemetry _telemetry = new();
    private DateTimeOffset _lastDetailUpdate;
    private GameInstallProgress? _latestTask;
    private bool _unitMenuOpen;
    private bool _initializingUnits;
    private bool _positioning;
    private DateTimeOffset _lastDisplayUpdate;
    private RunnerState _displayState;
    private RunnerStep _displayStep;
    private GameInstallOperation _displayOperation;
    internal Func<Point?> PointerPosition { get; set; } = null!;

    private void SubscribeDownloadLifecycle()
    {
        MainWindow.Current.Activated -= DownloadWindow_Activated;
        MainWindow.Current.Activated += DownloadWindow_Activated;
        WeakReferenceMessenger.Default.Unregister<MainWindowStateChangedMessage>(this);
        WeakReferenceMessenger.Default.Register<MainWindowStateChangedMessage>(this, (_, message) =>
        {
            if (message.Hide || message.SessionLock) CloseProgressPopup();
        });
    }

    private void UnsubscribeDownloadLifecycle()
    {
        MainWindow.Current.Activated -= DownloadWindow_Activated;
        WeakReferenceMessenger.Default.Unregister<MainWindowStateChangedMessage>(this);
    }

    private void DownloadWindow_Activated(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState == WindowActivationState.Deactivated) CloseProgressPopup();
    }

    private bool HasDownloadInfo => IsPredownloadFinished || State != RunnerState.Stop;

    private void InitializeDownloadHover()
    {
        _hoverTimer = DispatcherQueue.CreateTimer();
        PointerPosition = GetPointerPosition;
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(30);
        _hoverTimer.Tick += (_, _) => CheckDownloadHover();
        _initializingUnits = true;
        SpeedUnit.SelectedIndex = Math.Clamp(AppConfig.GetValue(0, "DownloadSpeedUnit"), 0, 2);
        DisplayRefreshRate.SelectedIndex = DownloadDisplayPreferences.Rate;
        _initializingUnits = false;
    }

    internal void OpenProgressPopup()
    {
        if (!IsLoaded || !HasDownloadInfo) return;
        _initializingUnits = true;
        SpeedUnit.SelectedIndex = Math.Clamp(AppConfig.GetValue(0, "DownloadSpeedUnit"), 0, 2);
        DisplayRefreshRate.SelectedIndex = DownloadDisplayPreferences.Rate;
        _initializingUnits = false;
        if (Popup_DownloadProgress.IsOpen) return;
        Popup_DownloadProgress.IsOpen = true;
        XamlRoot.Changed += ProgressRoot_Changed;
        Grid_Root.LayoutUpdated += RefreshPopupAnchor;
        ProgressSurface.SizeChanged += ProgressSurface_SizeChanged;
        PositionProgressPopup();
        PlusMotion.Reveal(ProgressSurface, MotionPreferences.Duration(150, 75), 0, 4);
        _hoverTimer.Start();
    }

    private void CloseProgressPopup()
    {
        Popup_DownloadProgress.IsOpen = false;
        _hoverTimer.Stop();
        DownloadSettings.Hide();
    }

    private void ProgressPopup_Closed(object? sender, object e)
    {
        _hoverTimer.Stop();
        if (XamlRoot is not null) XamlRoot.Changed -= ProgressRoot_Changed;
        Grid_Root.LayoutUpdated -= RefreshPopupAnchor;
        _lastPopupAnchor = default;
        ProgressSurface.SizeChanged -= ProgressSurface_SizeChanged;
        DownloadSettings.Hide();
        _unitMenuOpen = false;
        DownloadDetailsScroll.Visibility = Visibility.Collapsed;
        DetailsChevron.Glyph = "\uE70E";
        ProgressSurface.Width = 300;
    }

    internal void CheckDownloadHover()
    {
        if (!Popup_DownloadProgress.IsOpen) { _hoverTimer.Stop(); return; }
        if (!IsLoaded || Visibility != Visibility.Visible || XamlRoot is null || !HasDownloadInfo) { CloseProgressPopup(); return; }
        if (PointerPosition() is not { } point) return;
        if (Contains(Grid_Root, point) || Contains(ProgressViewport, point)) return;
        if (_unitMenuOpen)
        {
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot))
                if (popup != Popup_DownloadProgress && popup.Child is FrameworkElement child && Contains(child, point)) return;
        }
        CloseProgressPopup();
    }

    private Point? GetPointerPosition()
    {
        if (!User32.GetCursorPos(out var cursor)) return null;
        User32.ScreenToClient(XamlRoot.GetWindowHandle(), ref cursor);
        return new Point(cursor.X / XamlRoot.RasterizationScale, cursor.Y / XamlRoot.RasterizationScale);
    }

    private bool Contains(FrameworkElement element, Point point)
    {
        try
        {
            var bounds = element.TransformToVisual(XamlRoot.Content).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            // Adjacent popup and button edges share a small, invisible travel corridor.
            bounds.Y -= 2;
            bounds.Height += 4;
            return bounds.Contains(point);
        }
        catch (ArgumentException) { return false; }
    }

    private void DownloadSettings_Opening(object sender, object e)
    {
        _unitMenuOpen = true;
        _initializingUnits = true;
        SpeedUnit.SelectedIndex = Math.Clamp(AppConfig.GetValue(0, "DownloadSpeedUnit"), 0, 2);
        DisplayRefreshRate.SelectedIndex = DownloadDisplayPreferences.Rate;
        _initializingUnits = false;
    }
    private void DownloadSettings_Closed(object sender, object e) => _unitMenuOpen = false;

    private void DisplayRefreshRate_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializingUnits || DisplayRefreshRate.SelectedIndex < 0) return;
        DownloadDisplayPreferences.Rate = DisplayRefreshRate.SelectedIndex;
        _initializingUnits = true;
        DisplayRefreshRate.SelectedIndex = DownloadDisplayPreferences.Rate;
        _initializingUnits = false;
        _lastDisplayUpdate = DateTimeOffset.MinValue;
        if (_latestTask is { } task) UpdateGameInstallTaskState(task);
    }
    private void SpeedUnit_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializingUnits || SpeedUnit.SelectedIndex < 0) return;
        if (!AppConfig.TrySetValue(SpeedUnit.SelectedIndex, "DownloadSpeedUnit"))
        {
            _initializingUnits = true;
            SpeedUnit.SelectedIndex = Math.Clamp(AppConfig.GetValue(0, "DownloadSpeedUnit"), 0, 2);
            _initializingUnits = false;
            return;
        }
        _lastDisplayUpdate = DateTimeOffset.MinValue;
        if (_latestTask is { } task) UpdateGameInstallTaskState(task);
    }

    private void ToggleDownloadDetails_Click(object sender, RoutedEventArgs e)
    {
        bool expand = DownloadDetailsScroll.Visibility != Visibility.Visible;
        DownloadDetailsScroll.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        PositionProgressPopup();
        DetailsChevron.Glyph = expand ? "\uE70D" : "\uE70E";
        if (expand && _latestTask is { } task) DownloadDetails.Update(task, _telemetry);
        PlusMotion.Reveal(ProgressSurface, MotionPreferences.Duration(180, 90), 0, 0, initialOpacity: .65f);
        if (expand) PlusMotion.Reveal(DownloadDetails, MotionPreferences.Duration(210, 100), 0, 6);
    }

    private Rect _lastPopupAnchor;
    private void RefreshPopupAnchor(object? sender, object e)
    {
        // XamlRoot.Changed can run before the bottom-aligned button moves.
        if (!IsLoaded || XamlRoot is null || _positioning) return;
        var anchor = Grid_Root.TransformToVisual(XamlRoot.Content).TransformBounds(new Rect(0, 0, Grid_Root.ActualWidth, Grid_Root.ActualHeight));
        if (anchor.Equals(_lastPopupAnchor)) return;
        _lastPopupAnchor = anchor;
        PositionProgressPopup();
    }

    private void ProgressRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs e) => PositionProgressPopup();
    private void ProgressSurface_SizeChanged(object sender, SizeChangedEventArgs e) => PositionProgressPopup();

    private void PositionProgressPopup()
    {
        if (_positioning || XamlRoot is null || !Popup_DownloadProgress.IsOpen) return;
        _positioning = true;
        try
        {
            var root = XamlRoot.Size;
            var anchor = Grid_Root.TransformToVisual(XamlRoot.Content).TransformBounds(new Rect(0, 0, Grid_Root.ActualWidth, Grid_Root.ActualHeight));
            double width = Math.Min(DownloadDetailsScroll.Visibility == Visibility.Visible ? 430 : 300, Math.Max(80, root.Width - 24));
            double available = Math.Max(80, Math.Min(root.Height - 24, anchor.Top - 12));
            ProgressSurface.MinWidth = Math.Min(260, width);
            ProgressSurface.Width = ProgressViewport.Width = width;
            ProgressViewport.MaxHeight = available;
            DownloadDetailsScroll.MaxHeight = Math.Max(80, available - 240);
            ProgressViewport.Measure(new Size(width, available));
            double height = Math.Min(available, ProgressViewport.DesiredSize.Height);
            var origin = ((UIElement)Popup_DownloadProgress.Parent).TransformToVisual(XamlRoot.Content).TransformPoint(new Point());
            Popup_DownloadProgress.HorizontalOffset = Math.Clamp(anchor.Right - width, 12, Math.Max(12, root.Width - width - 12)) - origin.X;
            Popup_DownloadProgress.VerticalOffset = Math.Clamp(anchor.Top - height, 12, Math.Max(12, root.Height - height - 12)) - origin.Y;
        }
        finally { _positioning = false; }
    }

    private bool ShouldUpdateDownloadDisplay(GameInstallProgress task)
    {
        bool changed = task.State != _displayState || task.Step != _displayStep || task.Operation != _displayOperation;
        if (!changed && DateTimeOffset.Now - _lastDisplayUpdate < DownloadDisplayPreferences.ReadoutInterval) return false;
        _displayState = task.State;
        _displayStep = task.Step;
        _displayOperation = task.Operation;
        _lastDisplayUpdate = DateTimeOffset.Now;
        return true;
    }

    private void ProgressSurface_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        if (DownloadDetailsScroll.Visibility == Visibility.Visible) ToggleDownloadDetails_Click(sender, e);
        else CloseProgressPopup();
        e.Handled = true;
    }

    private void UpdateTelemetry(GameInstallProgress task)
    {
        bool hadTask = _latestTask is not null;
        _latestTask = task;
        if (!hadTask) OnPropertyChanged(nameof(CanShowDownloadDetails));
        _telemetry = DownloadTelemetry.ForGame(task.GameId);
        bool sampled = _telemetry.Update(task);
        if ((sampled || DateTimeOffset.Now - _lastDetailUpdate >= DownloadDisplayPreferences.Interval) && Popup_DownloadProgress.IsOpen && DownloadDetailsScroll.Visibility == Visibility.Visible)
        {
            DownloadDetails.Update(task, _telemetry);
            _lastDetailUpdate = DateTimeOffset.Now;
        }
    }
}
