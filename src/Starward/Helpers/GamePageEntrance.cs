using Microsoft.UI.Xaml;
using System;

namespace Starward.Helpers;

internal sealed class GamePageEntrance(FrameworkElement info, FrameworkElement actions) : IDisposable
{
    internal void Play()
    {
        MotionPreferences.Changed -= Changed;
        MotionPreferences.Changed += Changed;
        var gap = SceneMotionPolicy.EntranceGap(MotionPreferences.Mode, MotionPreferences.Enabled);
        PlusMotion.Reveal(info, MotionPreferences.Duration(340, 130), 0, 14, TimeSpan.Zero, 0);
        PlusMotion.Reveal(actions, MotionPreferences.Duration(300, 120), 0, 12, TimeSpan.FromMilliseconds(gap), 0);
    }
    private void Changed(object? sender, EventArgs e)
    {
        PlusMotion.Settle(info);
        PlusMotion.Settle(actions);
    }
    public void Dispose()
    {
        MotionPreferences.Changed -= Changed;
        Changed(null, EventArgs.Empty);
    }
}
