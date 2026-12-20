using System;
namespace Starward.Helpers;

public enum MotionMode { Off, Light, Full }

/// <summary>Platform independent motion and latest-request policy.</summary>
public static class MotionPolicy
{
    public static MotionMode Parse(string? value) => Enum.TryParse<MotionMode>(value, out var mode) && Enum.IsDefined(mode) ? mode : MotionMode.Full;
    public static TimeSpan Duration(MotionMode mode, bool systemAnimations, double fullMs, double lightMs) =>
        !systemAnimations || mode == MotionMode.Off ? TimeSpan.Zero : TimeSpan.FromMilliseconds(mode == MotionMode.Full ? fullMs : lightMs);
}

public sealed class NavigationRequestState
{
    private string? _page;
    private string? _identity;
    public long Version { get; private set; }
    public bool Request(string page, string? identity)
    {
        if (_page == page && _identity == identity) return false;
        _page = page;
        _identity = identity;
        Version++;
        return true;
    }
    public bool IsCurrent(long version) => version == Version;
    public void Invalidate() { Version++; _page = null; _identity = null; }
}
