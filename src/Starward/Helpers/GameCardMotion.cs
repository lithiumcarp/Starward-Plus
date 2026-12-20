using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Starward.Helpers;

internal sealed class GameCardMotion : IDisposable
{
    private static readonly ConditionalWeakTable<Grid, GameCardMotion> Cards = new();
    internal static GameCardMotion Attach(Grid card) => Cards.GetValue(card, c => new(c));
    private readonly Grid _card;
    private readonly UIElement _glow, _sweep;
    private readonly Vector3 _base;
    private bool _over, _focus, _selected;
    internal bool Selected => _selected;
    internal float TargetLift => !MotionPreferences.Enabled ? 0 : _over || _focus ? MotionPreferences.Full ? -3 : -1 : 0;
    private GameCardMotion(Grid card)
    {
        _card = card; _base = card.Translation;
        _glow = (UIElement)card.FindName("MotionCardGlow"); _sweep = (UIElement)card.FindName("MotionCardSweep");
        ElementCompositionPreview.SetIsTranslationEnabled(card, true);
        ElementCompositionPreview.SetIsTranslationEnabled(_sweep, true);
        card.PointerEntered += Enter; card.PointerExited += Exit;
        card.GotFocus += Focus; card.LostFocus += Blur;
        card.Unloaded += Unload;
        MotionPreferences.Changed += Changed;
        Update(false);
    }
    internal void Select(bool selected) { bool fresh = selected && !_selected; _selected = selected; Update(true); if (fresh) Sweep(); }
    private void Enter(object s, PointerRoutedEventArgs e) { _over = true; Update(true); }
    private void Exit(object s, PointerRoutedEventArgs e) { _over = false; Update(true); }
    private void Focus(object s, RoutedEventArgs e) { _focus = true; Update(true); }
    private void Blur(object s, RoutedEventArgs e) { _focus = false; Update(true); }
    internal void SetHoverForVerification(bool value) { _over = value; Update(true); }
    private void Update(bool animate)
    {
        var duration = animate ? MotionPreferences.Duration(180, 90) : TimeSpan.Zero;
        var visual = ElementCompositionPreview.GetElementVisual(_card);
        var target = _base + new Vector3(0, TargetLift, 0);
        if (duration == TimeSpan.Zero) { visual.StopAnimation("Translation"); _card.Translation = target; }
        else
        {
            var animation = visual.Compositor.CreateVector3KeyFrameAnimation();
            animation.InsertKeyFrame(1, target, visual.Compositor.CreateCubicBezierEasingFunction(new(.2f, 0), new(0, 1)));
            animation.Duration = duration; visual.StartAnimation("Translation", animation);
        }
        _glow.OpacityTransition = duration > TimeSpan.Zero ? new ScalarTransition { Duration = duration } : null;
        _glow.Opacity = _selected ? .8 : _over || _focus ? .5 : 0;
        foreach (string name in new[] { "CachedImage_Logo", "Border_Mask", "StackPanel_ViewDetails" })
            if (_card.FindName(name) is UIElement child)
            {
                child.OpacityTransition = duration > TimeSpan.Zero ? new ScalarTransition { Duration = duration } : null;
                child.TranslationTransition = duration > TimeSpan.Zero ? new Vector3Transition { Duration = duration } : null;
            }
    }
    private void Sweep()
    {
        var visual = ElementCompositionPreview.GetElementVisual(_sweep);
        visual.StopAnimation("Translation"); visual.StopAnimation("Opacity"); visual.Opacity = 0;
        if (!MotionPreferences.Full) return;
        ElementCompositionPreview.SetIsTranslationEnabled(_sweep, true);
        var move = visual.Compositor.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(0, new(-65, 0, 0)); move.InsertKeyFrame(1, new(155, 0, 0)); move.Duration = TimeSpan.FromMilliseconds(460);
        var opacity = visual.Compositor.CreateScalarKeyFrameAnimation();
        opacity.InsertKeyFrame(0, 0); opacity.InsertKeyFrame(.2f, .55f); opacity.InsertKeyFrame(1, 0); opacity.Duration = move.Duration;
        visual.StartAnimation("Translation", move); visual.StartAnimation("Opacity", opacity);
    }
    private void Changed(object? sender, EventArgs e)
    {
        var visual = ElementCompositionPreview.GetElementVisual(_sweep);
        visual.StopAnimation("Translation"); visual.StopAnimation("Opacity"); visual.Opacity = 0;
        Update(false);
    }
    private void Unload(object s, RoutedEventArgs e) => Dispose();
    public void Dispose()
    {
        _card.PointerEntered -= Enter; _card.PointerExited -= Exit; _card.GotFocus -= Focus; _card.LostFocus -= Blur; _card.Unloaded -= Unload;
        MotionPreferences.Changed -= Changed;
        _over = _focus = _selected = false; Changed(null, EventArgs.Empty);
        Cards.Remove(_card);
    }
}
