using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Starward.Core;
using Starward.Core.HoYoPlay;
using Starward.Features.Background;
using Starward.Features.GameLauncher;
using Starward.Helpers;
using Dapper;
using Starward.Features.Database;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Storage;
using System.Runtime.InteropServices.WindowsRuntime;

namespace Starward.Features;

internal static class ExperienceVerification
{
    internal static async Task<string[]> RunAsync()
    {
        var checks = new List<string>();
        void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException(name);
            checks.Add(name);
        }
        var savedNews = AppConfig.EnableBannerAndPost;
        var savedMode = MotionPreferences.Mode;
        var originalBackground = AppBackground.Current;
        AppConfig.EnableBannerAndPost = true;
        var game = new GameId("plus-experience", GameBiz.nap_cn);
        var root = new Grid { Width = 420, Height = 360, Background = new SolidColorBrush(Microsoft.UI.Colors.Black) };
        var window = new Window { Content = root, Title = "Starward Plus · 加载与资源验证" };
        try
        {
            var dailyStart = AppConfig.PlayTimeDayStartHour;
            var probeDate = new DateTime(2025, 2, 2, 3, 30, 0, DateTimeKind.Local);
            long probeStart = new DateTimeOffset(probeDate).ToUnixTimeMilliseconds();
            using (var db = DatabaseService.CreateConnection())
            {
                try
                {
                    db.Execute("INSERT INTO PlayTimeStats(GameBiz,Pid,StartTime,EndTime) VALUES('hyg_cn',99814,@start,@end)", new { start = probeStart, end = probeStart + 3600000 });
                    AppConfig.PlayTimeDayStartHour = 4;
                    var dialog = new Starward.Features.PlayTime.PlayTimeStatsDialog { CurrentGameBiz = GameBiz.hyg_cn };
                    var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    typeof(Starward.Features.PlayTime.PlayTimeStatsDialog).GetMethod("LoadPlayTimeStats", flags)!.Invoke(dialog, null);
                    var perDay = (Dictionary<DateOnly, long>)typeof(Starward.Features.PlayTime.PlayTimeStatsDialog).GetField("_playTimePerDay", flags)!.GetValue(dialog)!;
                    Check(Math.Abs(perDay.GetValueOrDefault(DateOnly.FromDateTime(probeDate).AddDays(-1)) - 1800000) <= 1 && Math.Abs(perDay.GetValueOrDefault(DateOnly.FromDateTime(probeDate)) - 1800000) <= 1, "Custom 04:00 day boundary splits 03:30-04:30 session across days");
                }
                finally
                {
                    db.Execute("DELETE FROM PlayTimeStats WHERE GameBiz='hyg_cn' AND Pid=99814 AND StartTime=@start", new { start = probeStart });
                    AppConfig.PlayTimeDayStartHour = dailyStart;
                }
            }
            var planet = GameFeatureConfig.FromGameId(new GameId(GameId.hyg_cn, GameBiz.hyg_cn));
            Check(planet.InGameNoticesWindow && planet.SupportedPages.Contains(nameof(Starward.Features.GameRecord.GameRecordPage)), "Petit Planet enables notices and planet card");
            using (var db = DatabaseService.CreateConnection())
            {
                const string key = "PlusProbeSave";
                try
                {
                    AppConfig.SetValue("original", key, "xy");
                    AppConfig.SetValue("other", key + "x", "y");
                    Check(AppConfig.GetValue("", key, "xy") == "original", "Distinct database setting keys remain isolated in memory");
                    db.Execute("CREATE TRIGGER PlusProbeSaveGuard BEFORE INSERT ON Setting WHEN NEW.Key='PlusProbeSave' BEGIN SELECT RAISE(ABORT,'fixture'); END");
                    AppConfig.SetValue("new", key, "xy");
                    Check(AppConfig.GetValue("", key, "xy") == "original", "Rejected database write retains last saved setting");
                    db.Execute("DROP TRIGGER PlusProbeSaveGuard");
                    AppConfig.SetValue("new", key, "xy");
                    Check(db.ExecuteScalar<string>("SELECT Value FROM Setting WHERE Key=@key AND GameId='xy'", new { key }) == "new", "Retry persists setting after database write recovers");
                }
                finally
                {
                    db.Execute("DROP TRIGGER IF EXISTS PlusProbeSaveGuard; DELETE FROM Setting WHERE (Key='PlusProbeSave' AND GameId='xy') OR (Key='PlusProbeSavex' AND GameId='y')");
                    AppConfig.ClearCache();
                }
            }
            window.Activate();
            var feedbackRoot = new Grid();
            feedbackRoot.Children.Add(new Button { Content = "Feedback lifetime" });
            root.Children.Add(feedbackRoot);
            for (int wait = 0; wait < 150 && (!feedbackRoot.IsLoaded || !((Button)feedbackRoot.Children[0]).IsLoaded); wait++)
                await Task.Delay(20);
            using (var feedback = PlusMotion.Attach(feedbackRoot))
            {
                var feedbackType = feedback.GetType();
                var controls = (System.Collections.IDictionary)feedbackType.GetField("_controls", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(feedback)!;
                for (int wait = 0; wait < 150 && controls.Count == 0; wait++) await Task.Delay(20);
                Check(controls.Count > 0, "Loaded feedback scope registers actual controls");
                feedback.Dispose();
                feedbackType.GetMethod("Scan", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(feedback, null);
                Check(controls.Count == 0, "Disposed feedback rejects a late queued scan");
                await Task.Delay(60);
                Check(controls.Count == 0, "Pending feedback subscription stays cancelled after disposal");
                root.Children.Remove(feedbackRoot);
                feedback.Dispose();
                Check(controls.Count == 0, "Feedback cleanup is safe after unloading and repeated disposal");
            }
            string sample = Path.Join(AppConfig.CacheFolder, "bg", "plus-selection-b.png");
            BackgroundImageCache.Clear();
            var decoding = BackgroundImageCache.LoadAsync(sample, default);
            var competing = BackgroundImageCache.LoadAsync(sample, default);
            var first = await decoding;
            Check(ReferenceEquals(first.Source,(await competing).Source), "Concurrent requests share a native decode");
            var second = await BackgroundImageCache.LoadAsync(sample, default);
            Check(ReferenceEquals(first.Source, second.Source), "Prepared wallpaper reuses its decoded source");
            var frame = new Image { Source = first.Source, Width = 96, Height = 54 };
            root.Children.Add(frame);
            BackgroundImageCache.Clear();
            GC.Collect();
            await Task.Delay(150);
            var captured = new RenderTargetBitmap();
            await captured.RenderAsync(root);
            var pixels = (await captured.GetPixelsAsync()).ToArray();
            int center = 4 * ((captured.PixelHeight / 2) * captured.PixelWidth + captured.PixelWidth / 2);
            Check(captured.PixelWidth > 0 && pixels[center + 1] > 100, "Visible bitmap remains valid after cache eviction and garbage collection");
            root.Children.Remove(frame);
            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel();
                bool rejected = false;
                try { await BackgroundImageCache.LoadAsync(sample, cancelled.Token); }
                catch (OperationCanceledException) { rejected = true; }
                Check(rejected, "Cancelled wallpaper request cannot consume a cached frame");
            }
            for (int i = 0; i < 3; i++)
            {
                string copy = Path.Join(AppConfig.CacheFolder, "bg", $"plus-cache-{i}.png");
                File.Copy(sample, copy, true);
                await BackgroundImageCache.LoadAsync(copy, default);
            }
            Check(BackgroundImageCache.Count == 2 && BackgroundImageCache.Bytes <= BackgroundImageCache.Budget, "Decoded cache evicts to two entries and 64 MiB");
            var preparedGame = new GameId("plus-prepared", GameBiz.hk4e_cn);
            string preparedFile = Path.Join(AppConfig.UserDataFolder, "bg", "plus-prepared.png");
            Directory.CreateDirectory(Path.GetDirectoryName(preparedFile)!);
            File.Copy(sample, preparedFile, true);
            AppConfig.SetCustomBg(preparedGame, Path.GetFileName(preparedFile));
            try
            {
                BackgroundImageCache.Clear();
                AppConfig.EnableBannerAndPost = false;
                var preloadHost = new AppBackground();
                root.Children.Add(preloadHost);
                await Task.Delay(40);
                await preloadHost.PreloadNearbyAsync([game, new GameId("plus-unsupported", GameBiz.hkrpg_cn), preparedGame], game);
                Check(BackgroundImageCache.Count == 1, "A failed neighbour still allows the other neighbour to prepare");
                int hits = BackgroundImageCache.Hits;
                await BackgroundImageCache.LoadAsync(preparedFile, default);
                Check(BackgroundImageCache.Hits > hits, "Neighbour preload prepares a reusable decoded frame");
                var pendingPreload = preloadHost.PreloadNearbyAsync([game, preparedGame], game);
                await preloadHost.PreviewBackgroundAsync(sample);
                await pendingPreload.WaitAsync(TimeSpan.FromSeconds(1));
                Check(pendingPreload.IsCompletedSuccessfully, "Foreground selection cancels pending neighbour work");
                root.Children.Remove(preloadHost);
            }
            finally
            {
                AppConfig.SetCustomBg(preparedGame, null);
                AppConfig.EnableBannerAndPost = true;
                AppBackground.RestoreCurrentAfterVerification(originalBackground);
            }
            var pending = new TaskCompletionSource<GameContent?>();
            int attempts = 0;
            var card = new GameBannerAndPost((_, token) => ++attempts switch
            {
                1 => pending.Task.WaitAsync(token),
                2 => Task.FromResult<GameContent?>(Content(game, sample)),
                _ => Task.FromException<GameContent?>(new IOException("Isolated refresh failure")),
            }) { CurrentGameId = game };
            root.Children.Add(card);
            await Task.Delay(60);
            Check(!card.IsContentLoading && !card.ShowLoadFailure, "Brief news loading does not flash a placeholder");
            await Task.Delay(200);
            Check(card.IsContentLoading, "Slow first news load shows its stable placeholder");
            MotionPreferences.Mode = MotionMode.Off;
            Check(!card.AnimateLoading, "Disabled motion keeps the news placeholder static");
            MotionPreferences.Mode = savedMode;
            pending.SetException(new IOException("Isolated news failure"));
            await Task.Delay(60);
            Check(card.ShowLoadFailure && !card.IsContentLoading && card.IsHitTestVisible && card.RetryContentCommand.CanExecute(null), "Failed news load exposes a usable retry");
            await card.RetryContentCommand.ExecuteAsync(null);
            Check(card.Banners?.Count == 1 && !card.ShowLoadFailure, "News retry restores the card after a failure");
            await card.RetryContentCommand.ExecuteAsync(null);
            Check(card.Banners?.Count == 1 && !card.ShowLoadFailure, "Refresh failure preserves usable news");
            root.Children.Remove(card);
            var late = new TaskCompletionSource<GameContent?>();
            card = new GameBannerAndPost((_, _) => late.Task) { CurrentGameId = game };
            root.Children.Add(card);
            await Task.Delay(50);
            root.Children.Remove(card);
            late.SetResult(Content(game, sample));
            await Task.Delay(60);
            Check(card.Banners is null && !card.IsContentLoading, "Late news completion cannot repopulate an unloaded card");

            var content = Content(game, sample);
            card = new GameBannerAndPost((_, _) => Task.FromResult<GameContent?>(content)) { CurrentGameId = game };
            root.Children.Add(card);
            await Task.Delay(180);
            Check(card.Banners?.Count == 1 && !card.ShowLoadFailure && !card.IsContentLoading, "Ready news bypasses loading and error overlays");
            foreach (string biz in new[] { "hk4e_cn", "hkrpg_cn", "nap_cn", "hyg_cn" })
            {
                GameTypography.Apply(card, biz);
                window.Activate();
                await Task.Delay(150);
                root.UpdateLayout();
                var headline = Descendants(card).OfType<TextBlock>().FirstOrDefault(t => ToolTipService.GetToolTip(t) as string == content.Posts[0].Title);
                Check(headline is not null && headline.MaxLines == 1 && headline.TextTrimming == TextTrimming.CharacterEllipsis &&
                    headline.ActualHeight >= 14 && headline.ActualHeight <= 30, biz + " actual news headline fits its line and exposes full text");
                foreach (double scale in new[] { 1d, 1.25, 1.5, 2 })
                {
                    var bitmap = new RenderTargetBitmap();
                    await bitmap.RenderAsync(root, (int)(420 * scale), (int)(360 * scale));
                    Check(bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0, biz + " news card renders at export scale " + scale +
                        $" (loaded={root.IsLoaded}, visible={root.Visibility}, size={root.ActualWidth}x{root.ActualHeight}, opacity={card.Opacity})");
                    if (scale == 1.5)
                    {
                        using var output = File.Create(Path.Join(AppConfig.CacheFolder, "plus-news-" + biz + ".png"));
                        using var stream = output.AsRandomAccessStream();
                        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 144, 144, (await bitmap.GetPixelsAsync()).ToArray());
                        await encoder.FlushAsync();
                    }
                }
            }
            long before = GameTypography.ScanCountFor(card);
            for (int i = 0; i < 20; i++) { card.Margin = new Thickness(i % 2); await Task.Delay(10); }
            await Task.Delay(170);
            long scans = GameTypography.ScanCountFor(card) - before;
            Check(GameTypography.ForGame("hyg_cn") is null ? scans == 0 : scans is > 0 and < 10,
                "Missing font avoids scanning, or font scope coalesces repeated layout changes");
            root.Children.Clear();
            var fast = new GameBannerAndPost((_, _) => Task.FromResult<GameContent?>(Content(new GameId("another-game", GameBiz.hk4e_cn), sample))) { CurrentGameId = game };
            root.Children.Add(fast);
            await Task.Delay(100);
            Check(fast.Banners is null && fast.ShowLoadFailure, "Mismatched game news stays out of the active card");
        }
        finally
        {
            window.Close();
            BackgroundImageCache.Clear();
            AppConfig.EnableBannerAndPost = savedNews;
            AppBackground.RestoreCurrentAfterVerification(originalBackground);
            MotionPreferences.Mode = savedMode;
        }
        return checks.ToArray();
    }

    private static GameContent Content(GameId game, string sample) => new()
    {
        GameId = game,
        Banners = [new GameBanner { Id = "fixture", Image = new GameImage { Url = new Uri(sample).AbsoluteUri, Link = "https://fixtures.invalid/" } }],
        Posts = [new GamePost { Title = "「启幕编演」作战记录与版本活动说明 AaBb 0123456789 完整长标题可悬停查看", Date = "12/03", Type = GamePostType.POST_TYPE_ACTIVITY, Link = "https://fixtures.invalid/" }],
    };

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
