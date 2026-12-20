using Microsoft.Extensions.Logging;
using Starward.Core.HoYoPlay;
using Starward.Features.GameLauncher;
using Starward.Features.GameSelector;
using Starward.Setup.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Starward.Features.PlayTime;

internal partial class PlayTimeRecordService
{
    private readonly SemaphoreSlim _recordStartGate = new(1, 1);
    private readonly Dictionary<(int Pid, long Started), DateTimeOffset> _recordingAttempts = new();
    private CancellationTokenSource? _monitorCancellation;
    private Task? _monitorTask;
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private (GameId Game, string Executable)[] _targets = [];
    private DateTimeOffset _targetsUpdated;

    internal void StartMonitoring()
    {
        if (_monitorTask is not null) return;
        _monitorCancellation = new();
        _monitorTask = Task.Run(() => MonitorAsync(_monitorCancellation.Token));
    }

    internal async Task StopMonitoringAsync()
    {
        _monitorCancellation?.Cancel();
        if (_monitorTask is not null) await _monitorTask.ConfigureAwait(false);
        _monitorCancellation?.Dispose();
        _monitorCancellation = null;
        _monitorTask = null;
    }

    private async Task MonitorAsync(CancellationToken cancellation)
    {
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                try { await ScanRunningGamesAsync(cancellation).ConfigureAwait(false); }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { break; }
                catch (Exception ex) { _logger.LogWarning(ex, "Detect externally launched games"); }
                await Task.Delay(5000, cancellation).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    }

    internal async Task ScanRunningGamesAsync(CancellationToken cancellation)
    {
        if (!await _scanGate.WaitAsync(0, cancellation).ConfigureAwait(false)) return;
        try
        {
            if (DateTimeOffset.UtcNow - _targetsUpdated > TimeSpan.FromSeconds(30))
            {
                var targets = new List<(GameId, string)>();
                foreach (var entry in GameEntryService.GetInstalledEntries())
                {
                    cancellation.ThrowIfCancellationRequested();
                    try
                    {
                        var game = new GameId(entry.GameId, entry.GameBiz);
                        string directory = GameLauncherService.GetFullPathIfRelativePath(entry.InstallPath!);
                        if (!Directory.Exists(directory)) continue;
                        string? name = GameLauncherService.GetGameExeName(game);
                        if (name is null)
                        {
                            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                            timeout.CancelAfter(TimeSpan.FromSeconds(2));
                            name = (await _hoYoPlayService.GetGameConfigAsync(game, timeout.Token).ConfigureAwait(false))?.ExeFileName;
                        }
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        string executable = GamePathBoundary.Resolve(directory, name);
                        if (File.Exists(executable)) targets.Add((game, executable));
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
                    catch (Exception ex) { _logger.LogDebug(ex, "Resolve installed game for playtime ({gameId})", entry.GameId); }
                }
                _targets = targets.ToArray();
                _targetsUpdated = DateTimeOffset.UtcNow;
            }
            var running = new List<RunningSession>();
            foreach (var target in _targets)
            {
                cancellation.ThrowIfCancellationRequested();
                foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(target.Executable)))
                {
                    using (process)
                    {
                        try
                        {
                            if (GameProcessIdentity.Matches(process, target.Executable))
                            {
                                running.Add(new(PlayTimeStatsService.Canonical(target.Game.GameBiz).Value, process.Id, new DateTimeOffset(process.StartTime).ToUnixTimeMilliseconds()));
                                await EnsureRecordingAsync(target.Game, process, cancellation).ConfigureAwait(false);
                            }
                        }
                        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException)
                        {
                            _logger.LogDebug(ex, "Game process disappeared during playtime scan");
                        }
                    }
                }
            }
            RuntimeBudget.Publish(running.ToArray());
        }
        finally { _scanGate.Release(); }
    }

    private async Task<bool> EnsureRecordingAsync(GameId gameId, Process process, CancellationToken cancellation = default)
    {
        string? registered = GameEntryService.GetFromId(gameId)?.InstallPath;
        if (string.IsNullOrWhiteSpace(registered)) return false;
        string directory = GameLauncherService.GetFullPathIfRelativePath(registered);
        if (!Directory.Exists(directory)) return false;
        // Resolve the configured filename again for nonstandard/beta executables.
        string? fileName = GameLauncherService.GetGameExeName(gameId);
        if (fileName is null)
            fileName = (await _hoYoPlayService.GetGameConfigAsync(gameId, cancellation).ConfigureAwait(false))?.ExeFileName;
        if (fileName is null || !GameProcessIdentity.Matches(process, GamePathBoundary.Resolve(directory, fileName))) return false;
        long started = process.StartTime.ToUniversalTime().Ticks;
        var key = (process.Id, started);
        await _recordStartGate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (App.FindInstanceForKey($"StarwardPlus.PlayTime.{PlusIdentity.Paths.InstanceSuffix}.{process.Id}") is not null) return true;
            if (_recordingAttempts.TryGetValue(key, out var attempted) && DateTimeOffset.UtcNow - attempted < TimeSpan.FromSeconds(10)) return true;
            foreach (var old in _recordingAttempts.Where(x => DateTimeOffset.UtcNow - x.Value >= TimeSpan.FromSeconds(10)).Select(x => x.Key).ToArray())
                _recordingAttempts.Remove(old);
            cancellation.ThrowIfCancellationRequested();
            var info = new ProcessStartInfo(AppConfig.StarwardExecutePath) { UseShellExecute = false, CreateNoWindow = true };
            foreach (string argument in new[] { "playtime", "--biz", gameId.GameBiz.ToString(), "--pid", process.Id.ToString(), PlusIdentity.ChildRootArgument })
                info.ArgumentList.Add(argument);
            using var recorder = Process.Start(info);
            if (recorder is null) return false;
            _recordingAttempts[key] = DateTimeOffset.UtcNow;
            _logger.LogInformation("Attach playtime recorder to installed game ({gameId}, {pid}, {name}); worker {worker}", gameId, process.Id, fileName, recorder.Id);
            return true;
        }
        finally { _recordStartGate.Release(); }
    }
}
