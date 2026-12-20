using System;
namespace Starward.Features.Background;

/// <summary>Coverage-safe geometry shared by the native renderer and frame tests.</summary>
public readonly record struct BackgroundTransitionFrame(double NewX, double NewScale, double NewOpacity, double OldX, double OldScale, double OldOpacity)
{
    public static BackgroundTransitionFrame At(double progress, double width, bool full)
    {
        double t = Math.Clamp(progress, 0, 1);
        double eased = 1 - Math.Pow(1 - t, 3);
        double incoming = full ? 20 * (1 - eased) : 0;
        double outgoing = full ? -8 * eased : 0;
        width = Math.Max(1, width);
        // Keep the outgoing image opaque under the incoming one. Fading both
        // independently would expose the window's backdrop at the midpoint.
        return new(incoming, 1 + (full ? .025 * (1 - eased) : 0) + 2 * Math.Abs(incoming) / width,
                   eased, outgoing, 1 + 2 * Math.Abs(outgoing) / width, 1);
    }
}

public sealed class BackgroundRequestGate
{
    private long version;
    public long Next() => ++version;
    public bool IsCurrent(long request) => request == version;
    public void Cancel() => ++version;
}
