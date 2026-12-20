using CommunityToolkit.Mvvm.Messaging;
using Starward.Core;
using Starward.Features.Background;
using Starward.Features.GameLauncher;
using Starward.Features.GameSelector;
using Starward.Features.ViewHost;
using System;
using System.Diagnostics;
using System.Collections.Generic;
using Microsoft.UI.Xaml.Media;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;

namespace Starward.Features;

internal static class SwitchStressVerification
{
    internal static async Task RunAsync()
    {
        string? error = null;
        int completed = 0;
        var frames = new List<double>();
        var clicks = new List<double>();
        using var process = Process.GetCurrentProcess();
        long peak = 0, last = 0;
        int automation = 0;
        void Sample(object? sender, object e)
        {
            long now = Stopwatch.GetTimestamp();
            if (last != 0) frames.Add(Stopwatch.GetElapsedTime(last, now).TotalMilliseconds);
            last = now;
        }
        static double P95(List<double> values) => values.Count == 0 ? 0 : values.Order().ElementAt((values.Count-1)*95/100);
        try
        {
            await Task.Delay(2200);
            var selector = (GameSwitcher)MainView.Current.FindName("GameSwitcher");
            var games = selector.PinnedGameIcons.Select(x => x.GameId).ToList();
            var genshin = games.FirstOrDefault(g => g.GameBiz == GameBiz.hk4e_cn);
            if (genshin is null || games.Count < 2) throw new InvalidOperationException("Stress fixture needs Genshin and another pinned game.");
            foreach (var game in games)
            {
                WeakReferenceMessenger.Default.Send(new MainViewNavigateMessage(typeof(GameLauncherPage), game));
                await Task.Delay(1400);
            }
            var others = games.Where(g => g != genshin).ToList();
            CompositionTarget.Rendering += Sample;
            for (int i = 0; i < 240; i++)
            {
                var target = i % 2 == 1 ? genshin : others[(i / 2) % others.Count];
                long started = Stopwatch.GetTimestamp();
                if (selector.InvokeIconForTest(target)) automation++;
                clicks.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                await Task.Delay(new[] { 35, 70, 120, 220 }[i % 4]);
                if (MainView.Current.CurrentGameId != target) throw new InvalidOperationException($"Selection mismatch at {i}");
                if (AppBackground.Current.BackgroundPresenter.ActiveLayers > 3)
                    throw new InvalidOperationException("Rapid switch exceeded the live layer bound.");
                completed++;
                if (i % 24 == 23)
                {
                    process.Refresh();
                    peak = Math.Max(peak,process.PrivateMemorySize64);
                    await Task.Delay(1100);
                    if (!MainView.Current.CurrentHomeReady || AppBackground.Current.BackgroundPresenter.IsTransitioning)
                        throw new InvalidOperationException("Rapid switch did not settle.");
                    CompositionTarget.Rendering -= Sample;
                    GC.Collect();
                    await Task.Delay(50);
                    last=0;
                    CompositionTarget.Rendering += Sample;
                }
            }
            CompositionTarget.Rendering -= Sample;
            await Task.Delay(1200);
            if (automation != 240) throw new InvalidOperationException("Not all icons could be invoked");
            if (AppConfig.CurrentGameId != genshin.Id) throw new InvalidOperationException("Selection did not persist");
            if (MainView.Current.CurrentGameId != genshin || AppBackground.Current.BackgroundPresenter.CurrentSource is null)
                throw new InvalidOperationException("Final Genshin selection has no valid artwork.");
        }
        catch (Exception ex) { error = ex.ToString(); }
        finally
        {
            CompositionTarget.Rendering -= Sample;
            process.Refresh();
            var report = new { AutomationInvocations=automation, UiIntervals=frames.Count, UiP95Ms=P95(frames),
                UiAbove50=frames.Count(x=>x>50), ActivationP95Ms=P95(clicks), PeakPrivateSampleMiB=peak/1048576,
                EndPrivateMiB=process.PrivateMemorySize64/1048576, Passed = error is null, Completed = completed, Error = error,
                DllSHA256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(SwitchStressVerification).Assembly.Location))) };
            await File.WriteAllTextAsync(Path.Join(AppConfig.CacheFolder, "plus-switch-verification.json"), JsonSerializer.Serialize(report));
        }
    }
}
