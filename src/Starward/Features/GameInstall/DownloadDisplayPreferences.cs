using System;
using System.Threading;

namespace Starward.Features.GameInstall;

internal static class DownloadDisplayPreferences
{
    private static int _rate = -1;
    internal static int Rate
    {
        get
        {
            int rate = Volatile.Read(ref _rate);
            if (rate >= 0) return rate;
            rate = Math.Clamp(AppConfig.GetValue(1, "DownloadDisplayRate"), 0, 2);
            Volatile.Write(ref _rate, rate);
            return rate;
        }
        set
        {
            int rate = Math.Clamp(value, 0, 2);
            if (!AppConfig.TrySetValue(rate, "DownloadDisplayRate")) return;
            Volatile.Write(ref _rate, rate);
        }
    }

    internal static TimeSpan Interval => TimeSpan.FromSeconds(Rate switch { 0 => .5, 2 => 2, _ => 1 });
    internal static TimeSpan ReadoutInterval => TimeSpan.FromMilliseconds(Rate == 2 ? 500 : 100);
}
