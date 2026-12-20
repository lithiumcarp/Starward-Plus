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
using System.Numerics;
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
        internal double X, Zoom = 1, Alpha = 1;
        internal Visual Visual { get; }
        private readonly Image image = new() { Stretch = Stretch.UniformToFill };
        private readonly Grid artwork = new();
        private Image? title;
        private Uri? titleUri;
        private CancellationTokenSource? titleCancellation;
        internal Layer()
        {
            ElementCompositionPreview.SetIsTranslationEnabled(this, true);
            Visual = ElementCompositionPreview.GetElementVisual(this);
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
    private CompositionScopedBatch? batch;
    private bool fallback;
    private int generation;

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
            if (rendering)
            {
                var elapsed = Progress();
                var remaining = duration-clock.Elapsed;
                Stop();
                progress = elapsed;
                Apply(progress);
                if (remaining.TotalMilliseconds < 16) Finish();
                else Start(remaining);
            }
            else Apply(progress);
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
                progress = Progress();
                Stop();
                Apply(progress);
                finishingSoon = true;
                Start(MotionPreferences.Duration(90, 60));
            }
        }
        else BeginLatest();
        return Task.CompletedTask;
    }

    private void SizeLayer(Layer layer)
    {
        layer.Width = Math.Max(0, ActualWidth);
        layer.Height = Math.Max(0, ActualHeight);
        layer.Visual.CenterPoint = new((float)layer.Width/2,(float)layer.Height/2,0);
    }

    private void BeginLatest()
    {
        if (latest is null || detached) return;
        var source = latest;
        var title = latestTitle;
        latest = null;
        latestTitle = null;
        if (rendering) progress = Progress();
        Stop();
        Apply(progress);
        outgoing.Clear();
        foreach (var layer in layers)
        {
            outgoing.Add((layer, layer.X, layer.Zoom, layer.Alpha));
            layer.SetTitle(null);
        }
        incoming = new Layer
        {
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
        Start(duration);
    }

    private double Progress() => duration <= TimeSpan.Zero ? 1 :
        startProgress + (1 - startProgress) * Math.Min(1, clock.Elapsed.TotalMilliseconds / duration.TotalMilliseconds);

    // The remaining segment of 1-(1-t)^3 is itself a cubic ease-out.
    // Compute a pose on the UI thread only at a hand-off, resize or completion.
    private void Start(TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero || incoming is null) { Finish(); return; }
        duration = remaining;
        startProgress = progress;
        clock.Restart();
        rendering = true;
        int ticket = ++generation;
        try
        {
            var compositor = incoming.Visual.Compositor;
            using var ease = compositor.CreateCubicBezierEasingFunction(new(1f/3,1), new(2f/3,1));
            batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            batch.Completed += (_, _) => { if (ticket == generation && rendering && !detached) Finish(); };
            try
            {
                Animate(incoming,0,1,1);
                var end = BackgroundTransitionFrame.At(1,ActualWidth,fullMotion);
                foreach (var old in outgoing)
                    Animate(old.Layer,old.X + end.OldX,old.Scale + (end.OldScale-1),old.Opacity);
            }
            finally { batch.End(); }

            void Animate(Layer layer, double x, double scale, double opacity)
            {
                var visual = layer.Visual;
                using var move = compositor.CreateVector3KeyFrameAnimation();
                move.Duration = remaining;
                move.InsertKeyFrame(0,new((float)layer.X,0,0));
                move.InsertKeyFrame(1,new((float)x,0,0),ease);
                visual.StartAnimation("Translation",move);
                using var zoom = compositor.CreateVector3KeyFrameAnimation();
                zoom.Duration = remaining;
                zoom.InsertKeyFrame(0,new((float)layer.Zoom,(float)layer.Zoom,1));
                zoom.InsertKeyFrame(1,new((float)scale,(float)scale,1),ease);
                visual.StartAnimation("Scale",zoom);
                if (opacity == layer.Alpha) return;
                using var fade = compositor.CreateScalarKeyFrameAnimation();
                fade.Duration = remaining;
                fade.InsertKeyFrame(0,(float)layer.Alpha);
                fade.InsertKeyFrame(1,(float)opacity,ease);
                visual.StartAnimation("Opacity",fade);
            }
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            CancelBatch();
            fallback = true;
        }
        if (fallback || FrameRendered != null) CompositionTarget.Rendering += Render;
    }

    private void Render(object? sender, object e)
    {
        if (!rendering) return;
        progress = Progress();
        if (fallback)
        {
            if (progress >= 1) Finish();
            else Apply(progress);
        }
        else
        {
            CurrentFrame = BackgroundTransitionFrame.At(progress,ActualWidth,fullMotion);
            FrameRendered?.Invoke(this,CurrentFrame);
        }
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
        layer.X = x;
        layer.Zoom = scale;
        layer.Alpha = opacity;
        layer.Visual.Properties.InsertVector3("Translation",new((float)x,0,0));
        layer.Visual.Scale = new((float)scale,(float)scale,1);
        layer.Visual.Opacity = (float)opacity;
    }

    private void CancelBatch()
    {
        generation++;
        if (batch is null) return;
        foreach (var layer in layers)
        {
            layer.Visual.StopAnimation("Translation");
            layer.Visual.StopAnimation("Scale");
            layer.Visual.StopAnimation("Opacity");
        }
        batch.Dispose();
        batch = null;
    }

    private void Stop()
    {
        CompositionTarget.Rendering -= Render;
        rendering = false;
        CancelBatch();
        fallback = false;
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
