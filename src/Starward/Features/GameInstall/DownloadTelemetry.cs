using Starward.GameInstall;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Starward.Core.HoYoPlay;

namespace Starward.Features.GameInstall;

internal sealed record DownloadSample(DateTimeOffset Time, double Network, double Storage, RunnerStep Step);

internal sealed class DownloadTelemetry
{
    private static readonly Dictionary<string, DownloadTelemetry> History = new();
    internal static DownloadTelemetry ForGame(GameId game)
    {
        lock (History)
        {
            string key = game.ToString();
            if (History.TryGetValue(key, out var existing)) return existing;
            if (History.Count >= 16) History.Remove(History.Keys.First());
            return History[key] = new DownloadTelemetry();
        }
    }

    private readonly object _gate = new();
    private readonly List<DownloadSample> _samples = new(120);
    internal IReadOnlyList<DownloadSample> Samples { get { lock (_gate) return _samples.ToArray(); } }
    private TimeSpan _activeTime;
    internal TimeSpan ActiveTime { get { lock (_gate) return _activeTime; } }
    private string? _taskKey;
    private RunnerStep _step;
    private RunnerState _state;
    private long _storage;
    private long _previousTick;
    private long _sampleTick;

    internal bool Update(GameInstallProgress task)
    {
        lock (_gate) return UpdateCore(task);
    }

    private bool UpdateCore(GameInstallProgress task)
    {
        string key = $"{task.GameId}/{task.InstallPath}/{task.Operation}/{task.WorkerProcessId}";
        long tick = Stopwatch.GetTimestamp();
        if (_taskKey != key || (_state is RunnerState.Finish or RunnerState.Stop && task.State == RunnerState.Running))
        {
            _samples.Clear();
            _activeTime = TimeSpan.Zero;
            _previousTick = _sampleTick = 0;
            _taskKey = key;
        }
        if (_previousTick != 0 && _state == RunnerState.Running)
            _activeTime += Stopwatch.GetElapsedTime(_previousTick, tick);
        _previousTick = tick;
        _state = task.State;
        if (_sampleTick != 0 && Stopwatch.GetElapsedTime(_sampleTick, tick) < DownloadDisplayPreferences.Interval && task.Step == _step) return false;
        double seconds = _sampleTick == 0 ? 0 : Stopwatch.GetElapsedTime(_sampleTick, tick).TotalSeconds;
        // Stage counters restart. Never turn that reset into a speed spike.
        double storage = seconds > 0 && task.Step == _step && task.StorageFinishedBytes >= _storage && task.State == RunnerState.Running
            ? (task.StorageFinishedBytes - _storage) / seconds : double.NaN;
        double network = task.State == RunnerState.Running && task.ProgressDisplay.HasFlag(ProgressDisplay.NetworkSpeed) ? task.NetworkDownloadSpeed : 0;
        _samples.Add(new(DateTimeOffset.Now, network, storage, task.Step));
        _samples.RemoveAll(sample => sample.Time < DateTimeOffset.Now.AddMinutes(-2));
        _sampleTick = tick;
        _storage = task.StorageFinishedBytes;
        _step = task.Step;
        return true;
    }
}
