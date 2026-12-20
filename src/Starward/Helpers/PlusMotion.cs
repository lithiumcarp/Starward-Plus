using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Starward.Features.ViewHost;
using Windows.Foundation;
using Windows.System;

namespace Starward.Helpers;

/// <summary>Composition-only motion; no layout, commands, or game state are changed.</summary>
public static class PlusMotion
{
    private static readonly ConditionalWeakTable<ContentDialog, NativeDialogFeedback> Dialogs = new();

    public static void PrepareDialog(ContentDialog dialog)
    {
        var feedback = Dialogs.GetValue(dialog, value => new NativeDialogFeedback(value, () => Dialogs.Remove(value)));
        feedback.Prepare();
    }

    public static IAsyncOperation<ContentDialogResult> ShowWithMotionAsync(this ContentDialog dialog, Starward.Core.GameBiz? gameBiz = null)
    {
        if (gameBiz is { } game) GameTypography.Apply(dialog, game.Value);
        PrepareDialog(dialog);
        return ShowFocusedAsync(dialog).AsAsyncOperation();
    }

    private static async Task<ContentDialogResult> ShowFocusedAsync(ContentDialog dialog)
    {
        using var focus = MainView.Current is { } main && dialog.XamlRoot is not null && dialog.XamlRoot == main.XamlRoot
            ? main.AcquireDialogFocus() : null;
        return await dialog.ShowAsync();
    }

    internal static void Reveal(FrameworkElement element, TimeSpan duration, float x, float y, TimeSpan delay = default, float initialOpacity = .15f)
    {
        Settle(element);
        if (duration == TimeSpan.Zero) return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var ease = visual.Compositor.CreateCubicBezierEasingFunction(new(.2f, 0), new(0, 1));
        var translation = visual.Compositor.CreateVector3KeyFrameAnimation();
        translation.InsertKeyFrame(0, new Vector3(MotionPreferences.Full ? x : x / 4, MotionPreferences.Full ? y : y / 4, 0));
        translation.InsertKeyFrame(1, Vector3.Zero, ease); translation.Duration = duration;
        var opacity = visual.Compositor.CreateScalarKeyFrameAnimation();
        opacity.InsertKeyFrame(0, initialOpacity); opacity.InsertKeyFrame(1, 1, ease); opacity.Duration = duration;
        translation.DelayTime = opacity.DelayTime = delay;
        translation.DelayBehavior = opacity.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        visual.StartAnimation("Translation", translation); visual.StartAnimation("Opacity", opacity);
    }

    internal static void RiseBar(FrameworkElement bar, int index)
    {
        if (!MotionPreferences.Full) return;
        var visual = ElementCompositionPreview.GetElementVisual(bar);
        visual.CenterPoint = new(0,(float)bar.Height,0);
        using var ease = visual.Compositor.CreateCubicBezierEasingFunction(new(.18f,.7f),new(.25f,1));
        using var scale = visual.Compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(0, new Vector3(1,.04f,1));
        scale.InsertKeyFrame(1, Vector3.One, ease);
        scale.Duration = TimeSpan.FromMilliseconds(320);
        scale.DelayTime = TimeSpan.FromMilliseconds(index*6);
        scale.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        visual.StartAnimation("Scale", scale);
    }

    public static void Settle(FrameworkElement element)
    {
        // Translation is an opt-in composition property: enable it before any access,
        // including stopping a first entrance on an element that has never animated.
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation("Translation");
        visual.StopAnimation("Opacity");
        visual.StopAnimation("Scale");
        element.Translation = Vector3.Zero;
        visual.Opacity = 1;
        visual.Scale = Vector3.One;
    }

    public static void Enter(FrameworkElement element, bool game = false, int direction = 1, bool dialog = false, bool menu = false)
    {
        Settle(element);
        var duration = MotionPreferences.Duration(dialog ? 250 : menu ? 160 : game ? 300 : 230, dialog ? 120 : 110);
        if (duration == TimeSpan.Zero) return;
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(.2f, 0), new Vector2(0, 1));
        var translation = compositor.CreateVector3KeyFrameAnimation();
        translation.InsertKeyFrame(0, new Vector3((MotionPreferences.Full ? game ? 20 : 16 : 4) * direction, 0, 0));
        translation.InsertKeyFrame(1, Vector3.Zero, ease);
        translation.Duration = duration;
        visual.StartAnimation("Translation", translation);
        var opacity = compositor.CreateScalarKeyFrameAnimation();
        opacity.InsertKeyFrame(0, .2f);
        opacity.InsertKeyFrame(1, 1, ease);
        opacity.Duration = duration;
        visual.StartAnimation("Opacity", opacity);
    }

    public static IDisposable Attach(FrameworkElement root) => new FeedbackScope(root);

    private sealed class FeedbackScope : IDisposable
    {
        private readonly FrameworkElement _root;
        private readonly Dictionary<Control, Feedback> _controls = new();
        private readonly List<WeakReference<FlyoutBase>> _flyouts = new();
        private readonly HashSet<FrameworkElement> _panels = new();
        private bool _scanning;
        private bool _disposed;
        private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _scanTimer;
        public FeedbackScope(FrameworkElement root)
        {
            _root = root;
            _scanTimer = root.DispatcherQueue.CreateTimer();
            _scanTimer.Interval = TimeSpan.FromMilliseconds(120);
            _scanTimer.IsRepeating = false;
            _scanTimer.Tick += OnScanTick;
            root.LayoutUpdated += OnLayout;
            root.Unloaded += OnUnloaded;
            MotionPreferences.Changed += OnPreferences;
            Scan();
        }
        private void OnLayout(object? sender, object e)
        {
            if (!_disposed && !_scanning && !_scanTimer.IsRunning) _scanTimer.Start();
        }
        private void OnScanTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args) => Scan();
        private void OnUnloaded(object sender, RoutedEventArgs e) => Dispose();
        private void Scan()
        {
            if (_disposed || _scanning || !_root.IsLoaded) return;
            if (_root is MainView { SwitchingHome: true }) { _scanTimer.Start(); return; }
            _scanning = true;
            try
            {
                Visit(_root);
                if (_root.XamlRoot is not null)
                    foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot))
                        if (popup.Child is FrameworkElement child) Visit(child);
            }
            finally { _scanning = false; }
        }
        private void Visit(DependencyObject node, Action<DependencyObject>? applyFont = null)
        {
            applyFont ??= GameTypography.JoinScan(node);
            applyFont?.Invoke(node);
            if (node is ToolTip or TextBlock or FontIcon or Image or PathIcon) return;
            if (node is Control { IsLoaded: true } control && ReferenceEquals(control.XamlRoot, _root.XamlRoot) &&
                ((control is ButtonBase && control is not RepeatButton) || control is NavigationViewItem || control is ListViewItem))
            {
                if (!_controls.ContainsKey(control))
                {
                    var feedback = new Feedback(control, Remove);
                    _controls.Add(control, feedback);
                    if (!_root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                    {
                        if (_disposed || !control.IsLoaded || !ReferenceEquals(control.XamlRoot, _root.XamlRoot))
                            feedback.Dispose();
                        else feedback.Attach();
                    })) feedback.Dispose();
                }
                if (control is Button button && button.Flyout is not null) Track(button.Flyout);
            }
            if (node is FrameworkElement element && element.ContextFlyout is not null) Track(element.ContextFlyout);
            if (node is ContentDialog dialog && !Dialogs.TryGetValue(dialog, out _)) PrepareDialog(dialog);
            // Reuse ContentDialog's own state transitions and focus management.
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++) Visit(VisualTreeHelper.GetChild(node, i),applyFont);
        }
        private void Remove(Control control) => _controls.Remove(control);
        private void Track(FlyoutBase flyout)
        {
            _flyouts.RemoveAll(reference => !reference.TryGetTarget(out _));
            foreach (var reference in _flyouts)
                if (reference.TryGetTarget(out var existing) && ReferenceEquals(existing, flyout)) return;
            _flyouts.Add(new WeakReference<FlyoutBase>(flyout));
            flyout.Opening += OnOpening;
            flyout.Opened += OnOpened;
            flyout.Closed += OnClosed;
        }
        private void OnOpening(object? sender, object e)
        {
            if (sender is FlyoutBase flyout) flyout.AreOpenCloseAnimationsEnabled = false;
        }
        private void OnOpened(object? sender, object e)
        {
            if (_root.XamlRoot is null) return;
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot))
            {
                if (popup.Child is FrameworkElement child && ContainsPresenter(child) && _panels.Add(child))
                {
                    Enter(child, menu: true);
                }
            }
            Scan();
        }
        private static bool ContainsPresenter(DependencyObject node)
        {
            if (node is FlyoutPresenter or MenuFlyoutPresenter) return true;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                if (ContainsPresenter(VisualTreeHelper.GetChild(node, i))) return true;
            return false;
        }
        private void OnClosed(object? sender, object e)
        {
            foreach (var panel in _panels) Settle(panel);
            _panels.Clear();
        }
        private void OnPreferences(object? sender, EventArgs e)
        {
            foreach (var binding in new List<Feedback>(_controls.Values)) binding.Reset();
            foreach (var panel in _panels) Settle(panel);
        }
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _root.LayoutUpdated -= OnLayout;
            _scanTimer.Stop();
            _scanTimer.Tick -= OnScanTick;
            _root.Unloaded -= OnUnloaded;
            MotionPreferences.Changed -= OnPreferences;
            foreach (var binding in new List<Feedback>(_controls.Values)) binding.Dispose();
            _controls.Clear();
            foreach (var reference in _flyouts)
            {
                if (!reference.TryGetTarget(out var flyout)) continue;
                flyout.Opening -= OnOpening;
                flyout.Opened -= OnOpened;
                flyout.Closed -= OnClosed;
                flyout.AreOpenCloseAnimationsEnabled = true;
            }
            _flyouts.Clear();
            OnClosed(null, EventArgs.Empty);
        }
    }

    private sealed class NativeDialogFeedback : IDisposable
    {
        private readonly ContentDialog _dialog;
        private readonly Action _remove;
        public NativeDialogFeedback(ContentDialog dialog, Action remove)
        {
            _dialog = dialog; _remove = remove;
            dialog.Unloaded += Unloaded;
            dialog.Loaded += Loaded;
            dialog.Opened += Opened;
            dialog.Closed += Closed;
            MotionPreferences.Changed += Changed;
        }
        public void Prepare() => Configure(!MotionPreferences.Enabled);
        private void Loaded(object sender, RoutedEventArgs e) => Prepare();
        private void Opened(ContentDialog sender, ContentDialogOpenedEventArgs e) => Prepare();
        private void Closed(ContentDialog sender, ContentDialogClosedEventArgs e) => Dispose();
        private void Changed(object? sender, EventArgs e) => Configure(true);
        private void Configure(bool settle)
        {
            _dialog.ApplyTemplate();
            var groups = new List<VisualStateGroup>();
            var visited = new HashSet<DependencyObject>();
            CollectDialogStates(_dialog, groups, visited);
            // WinUI can move ContentDialog's template into its popup. The dialog itself
            // then has no visual children even while it is visibly open.
            if (_dialog.XamlRoot is not null)
                foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(_dialog.XamlRoot))
                    if (popup.Child is not null) CollectDialogStates(popup.Child, groups, visited);
            foreach (var group in groups)
            {
                foreach (var transition in group.Transitions)
                {
                    var duration = MotionPreferences.Duration(transition.To == "DialogHidden" ? 160 : 250, 100);
                    transition.GeneratedDuration = new Duration(duration);
                    if (transition.Storyboard is null) continue;
                    foreach (var timeline in transition.Storyboard.Children)
                    {
                        if (timeline is not DoubleAnimationUsingKeyFrames animation) continue;
                        bool scale = Storyboard.GetTargetProperty(animation) is "ScaleX" or "ScaleY";
                        for (int index = 0; index < animation.KeyFrames.Count; index++)
                        {
                            var frame = animation.KeyFrames[index];
                            frame.KeyTime = KeyTime.FromTimeSpan(index == 0 ? TimeSpan.Zero : duration);
                            if (scale)
                                frame.Value = MotionPreferences.Full && (transition.To == "DialogHidden" ? index > 0 : index == 0) ? 1.025 : 1;
                        }
                    }
                }
                if (settle && group.CurrentState is not null)
                    VisualStateManager.GoToState(_dialog, group.CurrentState.Name, false);
            }
        }
        private static void CollectDialogStates(DependencyObject node, List<VisualStateGroup> groups, HashSet<DependencyObject> visited)
        {
            if (!visited.Add(node)) return;
            if (node is FrameworkElement element)
                foreach (var group in VisualStateManager.GetVisualStateGroups(element))
                    if (group.Name == "DialogShowingStates") groups.Add(group);
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int index = 0; index < count; index++)
                CollectDialogStates(VisualTreeHelper.GetChild(node, index), groups, visited);
        }
        private void Unloaded(object sender, RoutedEventArgs e) => Dispose();
        public void Dispose()
        {
            _dialog.Unloaded -= Unloaded;
            _dialog.Loaded -= Loaded;
            _dialog.Opened -= Opened;
            _dialog.Closed -= Closed;
            MotionPreferences.Changed -= Changed;
            _remove();
        }
    }

    private sealed class Feedback : IDisposable
    {
        private readonly Control _control;
        private readonly Action<Control> _remove;
        private bool _over, _focus, _pressed;
        private bool _disposed;
        private bool _attached;
        public Feedback(Control control, Action<Control> remove)
        {
            _control = control; _remove = remove;
        }
        public void Attach()
        {
            if (_disposed || _attached) return;
            var control = _control;
            if (!control.IsLoaded) { Dispose(); return; }
            _attached = true;
            control.Unloaded += Unloaded;
            if (_disposed) return;
            control.PointerEntered += Entered;
            control.PointerExited += Exited;
            control.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Pressed), true);
            control.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(Released), true);
            control.PointerCanceled += Released;
            control.PointerCaptureLost += Released;
            control.GotFocus += Focused;
            control.LostFocus += Blurred;
            control.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(KeyDown), true);
            control.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler(KeyUp), true);
            control.IsEnabledChanged += EnabledChanged;
        }
        private void Entered(object sender, PointerRoutedEventArgs e) { _over = true; Update(); }
        private void Exited(object sender, PointerRoutedEventArgs e) { _over = _pressed = false; Update(); }
        private void Pressed(object sender, PointerRoutedEventArgs e)
        {
            if (IsNestedControl(e.OriginalSource as DependencyObject)) return;
            _pressed = true; Update();
        }
        private void Released(object sender, PointerRoutedEventArgs e) { _pressed = false; Update(); }
        private void Focused(object sender, RoutedEventArgs e) { _focus = _control.FocusState == FocusState.Keyboard; Update(); }
        private void Blurred(object sender, RoutedEventArgs e) { _focus = _pressed = false; Update(); }
        private void KeyDown(object sender, KeyRoutedEventArgs e) { if (!IsNestedControl(e.OriginalSource as DependencyObject) && e.Key is VirtualKey.Space or VirtualKey.Enter) { _pressed = true; Update(); } }
        private bool IsNestedControl(DependencyObject? source)
        {
            while (source is not null && !ReferenceEquals(source, _control))
            {
                if (source is ButtonBase or ListViewItem or NavigationViewItem) return true;
                source = VisualTreeHelper.GetParent(source);
            }
            return false;
        }
        private void KeyUp(object sender, KeyRoutedEventArgs e) { if (e.Key is VirtualKey.Space or VirtualKey.Enter) { _pressed = false; Update(); } }
        private void EnabledChanged(object sender, DependencyPropertyChangedEventArgs e) { _pressed = false; Update(); }
        private void Unloaded(object sender, RoutedEventArgs e) => Dispose();
        public void Reset()
        {
            _pressed = false;
            if (!_control.IsLoaded) return;
            var visual = ElementCompositionPreview.GetElementVisual(_control);
            // Feedback owns Scale only. Preserve native opacity, elevation and layout translation.
            visual.StopAnimation("Scale");
            visual.Scale = Vector3.One;
        }
        private void Update()
        {
            var visual = ElementCompositionPreview.GetElementVisual(_control);
            visual.CenterPoint = new Vector3((float)_control.ActualWidth / 2, (float)_control.ActualHeight / 2, 0);
            var target = !_control.IsEnabled || !MotionPreferences.Enabled ? 1 : _pressed ? .985f : (_over || _focus) ? 1.005f : 1;
            if (!MotionPreferences.Enabled) { visual.StopAnimation("Scale"); visual.Scale = Vector3.One; return; }
            var animation = visual.Compositor.CreateVector3KeyFrameAnimation();
            animation.InsertKeyFrame(1, new Vector3(target, target, 1), visual.Compositor.CreateCubicBezierEasingFunction(new Vector2(.2f, 0), new Vector2(0, 1)));
            animation.Duration = MotionPreferences.Duration(_pressed ? 80 : 140, 80);
            visual.StartAnimation("Scale", animation);
        }
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            var c = _control;
            if (!_attached) { _remove(c); return; }
            c.PointerEntered -= Entered; c.PointerExited -= Exited;
            c.RemoveHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Pressed));
            c.RemoveHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(Released));
            c.PointerCanceled -= Released; c.PointerCaptureLost -= Released;
            c.GotFocus -= Focused; c.LostFocus -= Blurred;
            c.RemoveHandler(UIElement.KeyDownEvent, new KeyEventHandler(KeyDown));
            c.RemoveHandler(UIElement.KeyUpEvent, new KeyEventHandler(KeyUp));
            c.IsEnabledChanged -= EnabledChanged;
            c.Unloaded -= Unloaded;
            Reset(); _remove(c);
        }
    }
}
