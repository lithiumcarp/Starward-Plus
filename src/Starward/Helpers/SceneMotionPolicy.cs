using System;
namespace Starward.Helpers;

public enum LaunchPhase { Idle, Checking, Preparing, Running }
public static class SceneMotionPolicy
{
    public static int EntranceGap(MotionMode mode, bool enabled) => !enabled || mode == MotionMode.Off ? 0 : mode == MotionMode.Light ? 30 : 80;
    public static LaunchPhase Phase(bool checking, bool preparing, bool running) => running ? LaunchPhase.Running : preparing ? LaunchPhase.Preparing : checking ? LaunchPhase.Checking : LaunchPhase.Idle;
}
public sealed class SceneFocusState
{
    private int _dialogs;
    private bool _pageFocused;
    private bool _overview;
    public bool Overview { get => _overview; set { if (_overview == value) return; _overview = value; Changed?.Invoke(); } }
    public bool Focused => _pageFocused || _overview || _dialogs > 0;
    public bool DialogFocused => _dialogs > 0;
    public event Action? Changed;
    public bool PageFocused { get => _pageFocused; set { if (_pageFocused == value) return; _pageFocused = value; Changed?.Invoke(); } }
    public IDisposable Acquire() { _dialogs++; Changed?.Invoke(); return new Lease(this); }
    private sealed class Lease(SceneFocusState owner) : IDisposable
    {
        private SceneFocusState? _owner = owner;
        public void Dispose() { var owner = _owner; if (owner is null) return; _owner = null; owner._dialogs--; owner.Changed?.Invoke(); }
    }
}
