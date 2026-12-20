using Microsoft.Extensions.Logging;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using System;
using System.Numerics;

namespace Starward.Helpers;

/// <summary>Live backdrop blur owned by one non-interactive background overlay.</summary>
internal sealed class BackgroundFocusMotion : IDisposable
{
    private readonly FrameworkElement _host;
    private readonly Visual _visual;
    private CompositionEffectFactory? _factory;
    private CompositionEffectBrush? _brush;
    private CompositionBackdropBrush? _backdrop;
    private SpriteVisual? _sprite;
    private readonly ContainerVisual _layers;
    private readonly SpriteVisual _dim;
    private readonly CompositionColorBrush _dimBrush;
    internal bool BlurAvailable => _brush is not null;
    internal bool Focused { get; private set; }
    internal float StoredOpacity => _visual.Opacity;
    internal Vector2 SurfaceSize => _layers.Size;
    internal float StoredBlur { get { float value = 0; _brush?.Properties.TryGetScalar("FocusBlur.BlurAmount", out value); return value; } }
    internal float TargetBlur => Focused ? (MotionPreferences.Full ? 14 : 8) : 0;

    internal BackgroundFocusMotion(FrameworkElement host, byte dimAlpha = 153)
    {
        _host = host;
        _visual = ElementCompositionPreview.GetElementVisual(host);
        // Keep XAML opacity at one: XAML culls an Opacity=0 host even when its
        // composition visual is subsequently animated to one.
        var compositor = _visual.Compositor;
        _layers = compositor.CreateContainerVisual();
        _dimBrush = compositor.CreateColorBrush(Windows.UI.Color.FromArgb(dimAlpha, 0, 0, 0));
        _dim = compositor.CreateSpriteVisual();
        _dim.RelativeSizeAdjustment = Vector2.One;
        _dim.Brush = _dimBrush;
        _layers.Children.InsertAtTop(_dim);
        ElementCompositionPreview.SetElementChildVisual(host, _layers);
        host.SizeChanged += HostSizeChanged;
        UpdateSize();
        try
        {
            using var effect = new GaussianBlurEffect { Name = "FocusBlur", BlurAmount = 0, BorderMode = EffectBorderMode.Hard, Source = new CompositionEffectSourceParameter("background") };
            _factory = compositor.CreateEffectFactory(effect, ["FocusBlur.BlurAmount"]);
            _brush = _factory.CreateBrush();
            _backdrop = compositor.CreateBackdropBrush();
            _brush.SetSourceParameter("background", _backdrop);
            _sprite = compositor.CreateSpriteVisual();
            _sprite.Brush = _brush;
            _sprite.RelativeSizeAdjustment = Vector2.One;
            // Dimming must sit above the backdrop sample; a XAML background
            // behind an opaque backdrop brush would be covered by that brush.
            _layers.Children.InsertAtBottom(_sprite);
        }
        catch (Exception ex)
        {
            _sprite?.Dispose(); _brush?.Dispose(); _factory?.Dispose(); _backdrop?.Dispose();
            _sprite = null; _brush = null; _factory = null; _backdrop = null;
            AppConfig.GetLogger<BackgroundFocusMotion>().LogWarning(ex, "Backdrop blur unavailable; retaining dim focus overlay");
        }
        MotionPreferences.Changed += PreferencesChanged;
        Set(false, false);
    }

    internal void Set(bool focused, bool animate = true)
    {
        if (animate && Focused == focused) return;
        Focused = focused;
        var duration = animate ? MotionPreferences.Duration(360, 150) : TimeSpan.Zero;
        if (duration == TimeSpan.Zero) { _visual.StopAnimation("Opacity"); _visual.Opacity = focused ? 1 : 0; }
        else
        {
            var opacity = _visual.Compositor.CreateScalarKeyFrameAnimation();
            opacity.InsertKeyFrame(1, focused ? 1 : 0, _visual.Compositor.CreateCubicBezierEasingFunction(new(.2f, 0), new(0, 1)));
            opacity.Duration = duration; _visual.StartAnimation("Opacity", opacity);
        }
        if (_brush is null) return;
        if (duration == TimeSpan.Zero) { _brush.StopAnimation("FocusBlur.BlurAmount"); _brush.Properties.InsertScalar("FocusBlur.BlurAmount", TargetBlur); return; }
        var animation = _brush.Compositor.CreateScalarKeyFrameAnimation();
        animation.InsertKeyFrame(1, TargetBlur, _brush.Compositor.CreateCubicBezierEasingFunction(new(.2f, 0), new(0, 1)));
        animation.Duration = duration;
        _brush.StartAnimation("FocusBlur.BlurAmount", animation);
    }
    private void PreferencesChanged(object? sender, EventArgs e) => Set(Focused, false);
    private void HostSizeChanged(object sender, SizeChangedEventArgs e) => UpdateSize();
    private void UpdateSize() => _layers.Size = new Vector2((float)_host.ActualWidth, (float)_host.ActualHeight);
    public void Dispose()
    {
        _host.SizeChanged -= HostSizeChanged;
        MotionPreferences.Changed -= PreferencesChanged;
        ElementCompositionPreview.SetElementChildVisual(_host, null);
        _sprite?.Dispose(); _brush?.Dispose(); _factory?.Dispose(); _backdrop?.Dispose();
        _dim.Dispose(); _dimBrush.Dispose(); _layers.Dispose();
        _sprite = null; _brush = null; _factory = null; _backdrop = null;
        _visual.StopAnimation("Opacity"); _visual.Opacity = 0;
    }
}
