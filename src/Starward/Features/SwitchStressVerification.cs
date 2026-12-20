using CommunityToolkit.Mvvm.Messaging;
using Starward.Core;
using Starward.Features.Background;
using Starward.Features.GameLauncher;
using Starward.Features.GameSelector;
using Starward.Features.ViewHost;
using System;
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
            for (int i = 0; i < 240; i++)
            {
                var target = i % 2 == 1 ? genshin : others[(i / 2) % others.Count];
                File.WriteAllText(Path.Join(AppConfig.CacheFolder, "plus-switch-progress.txt"), $"Before {i}: {target}");
                WeakReferenceMessenger.Default.Send(new MainViewNavigateMessage(typeof(GameLauncherPage), target));
                await Task.Delay(new[] { 35, 70, 120, 220 }[i % 4]);
                if (AppBackground.Current.BackgroundPresenter.ActiveLayers > 3)
                    throw new InvalidOperationException("Rapid switch exceeded the live layer bound.");
                completed++;
                if (i % 24 == 23)
                {
                    await Task.Delay(1100);
                    if (AppBackground.Current.BackgroundPresenter.IsTransitioning)
                        throw new InvalidOperationException("Rapid switch did not settle.");
                    GC.Collect();
                    await Task.Delay(50);
                }
            }
            await Task.Delay(1200);
            if (MainView.Current.CurrentGameId != genshin || AppBackground.Current.BackgroundPresenter.CurrentSource is null)
                throw new InvalidOperationException("Final Genshin selection has no valid artwork.");
        }
        catch (Exception ex) { error = ex.ToString(); }
        finally
        {
            var report = new { Passed = error is null, Completed = completed, Error = error,
                DllSHA256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(SwitchStressVerification).Assembly.Location))) };
            await File.WriteAllTextAsync(Path.Join(AppConfig.CacheFolder, "plus-switch-verification.json"), JsonSerializer.Serialize(report));
        }
    }
}
