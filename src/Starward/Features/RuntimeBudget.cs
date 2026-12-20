using Microsoft.UI.Dispatching;
using System;
using System.Linq;
using Starward.Features.GameRecord.DailyNote;

namespace Starward.Features;

internal sealed record RunningSession(string Biz, int Pid, long Start);

internal static class RuntimeBudget
{
    internal static RunningSession[] Sessions { get; private set; } = [];
    internal static bool Reduced { get; private set; }
    internal static bool Active { get; private set; } = true;
    internal static event Action? Changed;
    private static DispatcherQueue? _queue;
    internal static int Mode => Math.Clamp(AppConfig.GetValue(1,"RuntimeBudgetMode"),0,2);
    internal static bool ShouldReduce(int mode, bool active, bool running) =>
        !active && (mode == 2 || mode == 1 && running);

    internal static void Start(bool hidden)
    {
        _queue = DispatcherQueue.GetForCurrentThread();
        SetActive(!hidden);
    }
    internal static void SetActive(bool active)
    {
        Active = active;
        Apply();
        if (active) ReminderCenter.Resume();
    }
    internal static void Publish(RunningSession[] next)
    {
        _queue?.TryEnqueue(() =>
        {
            if (Sessions.SequenceEqual(next)) return;
            Sessions = next;
            ReminderCenter.GamesChanged(next);
            Apply();
        });
    }
    internal static void Apply()
    {
        bool reduced = ShouldReduce(Mode, Active, Sessions.Length > 0);
        if (Reduced == reduced) return;
        Reduced = reduced;
        Changed?.Invoke();
    }
}
