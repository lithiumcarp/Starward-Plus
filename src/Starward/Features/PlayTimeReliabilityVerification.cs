using Dapper;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Starward.Core.HoYoPlay;
using Starward.Features.Database;
using Starward.Features.GameLauncher;
using Starward.Features.PlayTime;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;

namespace Starward.Features;

internal static class PlayTimeReliabilityVerification
{
    internal static async Task<string[]> RunAsync()
    {
        var checks = new List<string>();
        void Check(bool condition, string name) { if (!condition) throw new InvalidOperationException(name); checks.Add(name); }
        foreach (var known in new[] { (GameId.hk4e_cn, "hk4e_cn", "YuanShen.exe"), (GameId.hkrpg_cn, "hkrpg_cn", "StarRail.exe"),
            (GameId.nap_cn, "nap_cn", "ZenlessZoneZero.exe"), (GameId.hyg_cn, "hyg_cn", "PetitPlanet.exe") })
        {
            Check(GameLauncherService.GetGameExeName(new(known.Item1, known.Item2)) == known.Item3, "Upstream executable mapping remains correct for " + known.Item2);
            Check(GameLauncherService.GetGameExeName(new("isolated-beta-id", known.Item2)) is null, "Beta executable names come from channel configuration for " + known.Item2);
        }
        using var process = Process.GetCurrentProcess();
        Check(GameProcessIdentity.Matches(process, AppConfig.StarwardExecutePath), "Process identity accepts the actual registered executable");
        Check(!GameProcessIdentity.Matches(process, Path.Combine(AppConfig.CacheFolder, Path.GetFileName(AppConfig.StarwardExecutePath))),
            "Process identity rejects a same-named executable in another directory");
        const string key = "playtime_total_hyg_cn";
        bool hadValue = DatabaseService.TryGetValue<TimeSpan>(key, out var saved, out var savedTime);
        var button = new PlayTimeButton { CurrentGameBiz = "hyg_cn" };
        var root = new Grid();
        root.Children.Add(button);
        var window = new Window { Content = root, Title = "Starward Plus · 时长显示验证" };
        try
        {
            DatabaseService.SetValue(key, TimeSpan.FromHours(1));
            window.Activate();
            await Task.Delay(80);
            Check(button.PlayTimeTotal == TimeSpan.FromHours(1), "Playtime badge initially reads recorded total");
            DatabaseService.SetValue(key, TimeSpan.FromHours(2));
            await Task.Delay(5300);
            Check(button.PlayTimeTotal == TimeSpan.FromHours(2), "Playtime badge refreshes a recorder's committed total without navigation");
            root.Children.Clear();
            await Task.Delay(50);
            var timer = (DispatcherTimer)typeof(PlayTimeButton).GetField("_refreshTimer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(button)!;
            Check(!timer.IsEnabled, "Unloaded playtime badge stops its refresh timer");
        }
        finally
        {
            window.Close();
            if (hadValue) DatabaseService.SetValue(key, saved, savedTime);
            else { using var database = DatabaseService.CreateConnection(); database.Execute("DELETE FROM KVT WHERE Key=@key", new { key }); }
        }
        return checks.ToArray();
    }
}
