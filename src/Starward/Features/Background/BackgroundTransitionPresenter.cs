using Microsoft.UI.Xaml;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Media.Animation;
using Starward.Helpers;
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Threading;
using System.IO;
using Windows.Foundation;

namespace Starward.Features.Background;

/// <summary>Bounded live layers preserve interrupted blends without capturing XAML surfaces.</summary>
public sealed class BackgroundTransitionPresenter : Canvas
{
    private sealed class Layer : Grid
    {
        private readonly Image image = new() { Stretch = Stretch.UniformToFill };
        private readonly Grid artwork = new();
        private Image? title;
        private Uri? titleUri;
        private CancellationTokenSource? titleCancellation;
        internal Layer()
        {
            artwork.Children.Add(image);
            Children.Add(artwork);
        }

        internal void SetTitle(Uri? uri)
        {
            if (uri == titleUri) return;
            titleUri = uri;
            titleCancellation?.Cancel();
            titleCancellation?.Dispose();
            titleCancellation = null;
            if (title is { } previous) _ = FadeOutAsync(previous);
            title = null;
            if (uri is null) return;
            var next = new Image { Stretch = Stretch.UniformToFill, Opacity = 0, IsHitTestVisible = false };
            title = next;
            next.OpacityTransition = new ScalarTransition { Duration = MotionPreferences.Duration(220, 100) };
            next.ImageOpened += (_, _) => { if (ReferenceEquals(title, next)) next.Opacity = 1; };
            Children.Add(next);
            titleCancellation = new();
            _ = OpenTitleAsync(next, uri, titleCancellation.Token);
        }

        private async Task OpenTitleAsync(Image target, Uri uri, CancellationToken token)
        {
            try
            {
                string? path = uri.IsFile ? uri.LocalPath : await FileCache.GetFromCacheAsync(uri.ToString(), false, token);
                if (!token.IsCancellationRequested && ReferenceEquals(title, target) && path is not null)
                    target.Source = new BitmapImage(new Uri(path));
            }
            catch (Exception) { if (ReferenceEquals(title, target)) target.Source = null; }
        }

        private async Task FadeOutAsync(Image previous)
        {
            var duration = MotionPreferences.Duration(160, 80);
            previous.OpacityTransition = new ScalarTransition { Duration = duration };
            previous.Opacity = 0;
            if (duration > TimeSpan.Zero) await Task.Delay(duration);
            if (Children.Contains(previous)) Children.Remove(previous);
            previous.Source = null;
        }
        internal object? Source
        {
            get;
            set
            {
                if (ReferenceEquals(field, value)) return;
                titleUri = null;
                titleCancellation?.Cancel();
                titleCancellation?.Dispose();
                titleCancellation = null;
                title = null;
                while (Children.Count > 1) Children.RemoveAt(Children.Count - 1);
                field = value;
                image.Source = value as ImageSource;
                SpriteVisual? sprite = null;
                if (value is CompositionDrawingSurface surface)
                {
                    var compositor = ElementCompositionPreview.GetElementVisual(this).Compositor;
                    var brush = compositor.CreateSurfaceBrush(surface);
                    brush.Stretch = CompositionStretch.UniformToFill;
                    sprite = compositor.CreateSpriteVisual();
                    sprite.RelativeSizeAdjustment = System.Numerics.Vector2.One;
                    sprite.Brush = brush;
                }
                ElementCompositionPreview.SetElementChildVisual(artwork, sprite);
            }
        }
    }
    private readonly System.Collections.Generic.List<Layer> layers = new();
    private readonly System.Collections.Generic.List<(Layer Layer, double X, double Scale, double Opacity)> outgoing = new();
    private readonly Stopwatch clock = new();
    private readonly RectangleGeometry clip = new();
    private Layer? incoming;
    private object? latest;
    private Uri? latestTitle;
    private bool rendering, detached, finishingSoon;
    private bool fullMotion;
    private double progress = 1, startProgress;
    private TimeSpan duration;

    public event EventHandler<BackgroundTransitionFrame>? FrameRendered;
    public BackgroundTransitionFrame CurrentFrame { get; private set; }
    public bool IsTransitioning => rendering;
    public object? CurrentSource => incoming?.Source;
    public int ActiveLayers => layers.Count;

    public BackgroundTransitionPresenter()
    {
        IsHitTestVisible = false;
        Clip = clip;
        Loaded += (_, _) =>
        {
            detached = false;
            MotionPreferences.Changed -= PreferencesChanged;
            MotionPreferences.Changed += PreferencesChanged;
        };
        Unloaded += (_, _) =>
        {
            detached = true;
            MotionPreferences.Changed -= PreferencesChanged;
            latest = null;
            Stop();
            foreach (var layer in layers) layer.Source = null;
            layers.Clear();
            outgoing.Clear();
            Children.Clear();
            incoming = null;
        };
        SizeChanged += (_, _) =>
        {
            foreach (var layer in layers) SizeLayer(layer);
            clip.Rect = new Rect(0, 0, ActualWidth, ActualHeight);
            Apply(progress);
        };
    }

    public Task PresentAsync(ImageSource source, Uri? title = null) => PresentCore(source, title);
    internal Task PresentAsync(CompositionDrawingSurface surface, Uri? title) => PresentCore(surface, title);

    internal void SetTitle(object? owner, Uri? title)
    {
        if (owner is null)
        {
            latestTitle = null;
            foreach (var layer in layers) layer.SetTitle(null);
            return;
        }
        if (ReferenceEquals(owner, latest)) latestTitle = title;
        if (ReferenceEquals(owner, CurrentSource)) incoming?.SetTitle(title);
    }

    private Task PresentCore(object source, Uri? title)
    {
        if (detached) return Task.CompletedTask;
        if (ReferenceEquals(source, CurrentSource))
        {
            latest = null;
            latestTitle = null;
            incoming!.SetTitle(title);
            return Task.CompletedTask;
        }
        latest = source;
        latestTitle = title;
        if (rendering && layers.Count >= 3)
        {
            // Finish the visible blend from its current pose, then consume only
            // the most recent request. No XAML/GPU surface capture is involved.
            if (!finishingSoon)
            {
                startProgress = progress;
                duration = MotionPreferences.Duration(90, 60);
                clock.Restart();
                finishingSoon = true;
            }
        }
        else BeginLatest();
        return Task.CompletedTask;
    }

    private void SizeLayer(Layer layer)
    {
        layer.Width = Math.Max(0, ActualWidth);
        layer.Height = Math.Max(0, ActualHeight);
    }

    private void BeginLatest()
    {
        if (latest is null || detached) return;
        var source = latest;
        var title = latestTitle;
        latest = null;
        latestTitle = null;
        Stop();
        outgoing.Clear();
        foreach (var layer in layers)
        {
            var pose = (CompositeTransform)layer.RenderTransform;
            outgoing.Add((layer, pose.TranslateX, pose.ScaleX, layer.Opacity));
            layer.SetTitle(null);
        }
        incoming = new Layer
        {
            RenderTransformOrigin = new Point(.5, .5),
            RenderTransform = new CompositeTransform(),
            Source = source,
        };
        SizeLayer(incoming);
        layers.Add(incoming);
        Children.Add(incoming);
        incoming.SetTitle(title);
        progress = IsLoaded && outgoing.Count > 0 && MotionPreferences.Enabled ? 0 : 1;
        startProgress = 0;
        finishingSoon = false;
        fullMotion = MotionPreferences.Full;
        duration = MotionPreferences.Duration(700, 180);
        Apply(progress);
        if (progress == 1) { Finish(); return; }
        clock.Restart();
        rendering = true;
        CompositionTarget.Rendering += Render;
    }

    private void Render(object? sender, object e)
    {
        progress = duration == TimeSpan.Zero ? 1 :
            startProgress + (1 - startProgress) * Math.Min(1, clock.Elapsed.TotalMilliseconds / duration.TotalMilliseconds);
        if (progress >= 1) Finish();
        else Apply(progress);
    }

    private void Apply(double value)
    {
        double width = ActualWidth;
        CurrentFrame = BackgroundTransitionFrame.At(value, width, fullMotion);
        if (incoming is null) return;
        Set(incoming, CurrentFrame.NewX, CurrentFrame.NewScale, CurrentFrame.NewOpacity);
        foreach (var frozen in outgoing)
        {
            double drift = CurrentFrame.OldX;
            Set(frozen.Layer, frozen.X + drift,
                frozen.Scale + 2 * Math.Abs(drift) / Math.Max(1, width), frozen.Opacity);
        }
        FrameRendered?.Invoke(this, CurrentFrame);
    }

    private static void Set(Layer layer, double x, double scale, double opacity)
    {
        var transform = (CompositeTransform)layer.RenderTransform;
        transform.TranslateX = x;
        transform.ScaleX = transform.ScaleY = scale;
        layer.Opacity = opacity;
    }

    private void Stop()
    {
        CompositionTarget.Rendering -= Render;
        rendering = false;
        clock.Stop();
    }

    private void Finish()
    {
        Stop();
        progress = 1;
        Apply(1);
        foreach (var frozen in outgoing)
        {
            Children.Remove(frozen.Layer);
            layers.Remove(frozen.Layer);
            frozen.Layer.Source = null;
        }
        outgoing.Clear();
        if (latest is not null) BeginLatest();
    }

    private void PreferencesChanged(object? sender, EventArgs e)
    {
        if (rendering || !MotionPreferences.Enabled) Finish();
    }
}
