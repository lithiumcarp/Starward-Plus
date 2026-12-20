using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Starward.Core;
using Starward.Core.GameRecord;
using Starward.Core.GameRecord.BH3.DailyNote;
using Starward.Core.GameRecord.Genshin.DailyNote;
using Starward.Core.GameRecord.StarRail.DailyNote;
using Starward.Core.GameRecord.ZZZ.DailyNote;
using Starward.Core.GameRecord.Planet;
using Starward.Core.HoYoPlay;
using Starward.Features.GameRecord.DailyNote;
using Starward.Features.Passport;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;

namespace Starward.Features;

internal static class DailyNoteCardVerification
{
    internal static async Task<string[]> RunAsync()
    {
        var checks = new List<string>();
        void Check(bool ok, string name) { if (!ok) throw new InvalidOperationException(name); checks.Add(name); }
        var passport = new PassportUserInfoModel { Aid = 91801, Region = ServerRegion.miHoYo };
        var role = new GameRecordRole { Aid = passport.Aid, Uid = 11801, GameBiz = "hk4e_cn", Nickname = "便笺验证", Region = "cn_gf01", RegionName = "天空岛" };
        var foreign = new GameRecordRole { Aid = 91802, Uid = 11802, GameBiz = "hk4e_cn" };
        Check(ReferenceEquals(DailyNoteCardService.SelectRole(new[] { foreign, role }, "hk4e_cn", passport.Aid, foreign.Uid.ToString()), role), "Note selection never uses another passport's previous role");
        Check(DailyNoteCardService.SelectRole(new[] { foreign }, "hk4e_cn", passport.Aid, null) is null, "Missing role never falls back to another account");
        Check(DailyNoteCardService.Normalize("nap_bilibili") == "nap_cn", "Bilibili uses associated China game-record role");
        var genshin = DailyNoteSnapshot.From(role, new GenshinDailyNote { CurrentResin = 148, MaxResin = 200, FinishedTaskNum = 3, TotalTaskNum = 4 });
        Check(genshin.Items[0].Value == "148" && genshin.Items[1].Value == "3" && genshin.Items[0].Progress == 74, "Genshin fallback commission fields and server resource maximum");
        var rail = DailyNoteSnapshot.From(role, new StarRailDailyNote { CurrentStamina = 216, MaxStamina = 300, CurrentTrainScore = 400, MaxTrainScore = 500 });
        Check(rail.Items[0].Limit == "/ 300", "Star Rail uses dynamic resource cap");
        var missingZZZ = DailyNoteSnapshot.From(role, new ZZZDailyNote());
        Check(missingZZZ.Items[0].Value == "—" && missingZZZ.Items[1].Value == "—", "Missing ZZZ fields stay unavailable without crashing");
        var zzz = DailyNoteSnapshot.From(role, new ZZZDailyNote
        {
            Energy = new Energy { Progress = new EnergyProgress { Current = 201, Max = 240 } },
            Vitality = new Vitality { Current = 300, Max = 400 },
            CardSign = CardSignState.CardSignDone,
            VhsSale = new VhsSale { SaleState = VhsSale.SaleStateDoing },
        });
        var bh3 = DailyNoteSnapshot.From(role, new BH3DailyNote { CurrentStamina = 113, MaxStamina = 160, CurrentTrainScore = 120, MaxTrainScore = 150 });
        var planet = DailyNoteSnapshot.From(role, new PlanetBasicInfo { PlanetTreeLevel = 8, CumulativeLoginDays = 5, MainLandName = "春眠星", GalaxyName = "薄荷星系" });
        var root = new Grid { Width = 960, Height = 540, Background = new SolidColorBrush(Microsoft.UI.Colors.DarkSlateGray) };
        int originalMinutes = DailyNoteCardService.RefreshMinutes;
        DailyNoteCardService.RefreshMinutes = DailyNoteCardService.DefaultRefreshMinutes;
        var backdrop = new Image { Source = new BitmapImage(new Uri(Background.BackgroundService.GetFallbackBackgroundImage()!)), Stretch = Stretch.UniformToFill };
        root.Children.Add(backdrop);
        var card = new DailyNoteCard { CurrentGameId = new("plus-note-test", "hk4e_cn"), Margin = new Thickness(0, 0, 40, 96), VerticalAlignment = VerticalAlignment.Bottom };
        card.Account = () => passport;
        int loads = 0;
        card.LoadAsync = (_, _, _, _) => { loads++; return Task.FromResult(genshin); };
        root.Children.Add(card);
        var window = new Window { Content = root, Title = "Starward Plus · 便笺验证" };
        try
        {
            window.Activate();
            card.SetActive(true);
            for (int i = 0; i < 60 && card.DisplayedValue != "148"; i++) await Task.Delay(25);
            Check(card.DisplayedValue == "148", "Native card initializes through its production load boundary");
            int beforeManual = loads;
            await card.RefreshAsync(true);
            await card.RefreshAsync(true);
            Check(loads == beforeManual + 1, "Repeated manual clicks coalesce within cooldown");
            foreach (var (biz, sample) in new[] { ("hk4e_cn", genshin), ("hkrpg_cn", rail), ("nap_cn", zzz), ("bh3_cn", bh3), ("hyg_cn", planet) })
            {
                card.CurrentGameId = new("plus-note-" + biz, biz);
                card.SetActive(false);
                Starward.Helpers.GameTypography.Apply(root, biz);
                card.ShowSnapshot(sample);
                root.UpdateLayout();
                Check(card.ActualWidth == 228 && card.ActualHeight <= 118, biz + " native compact card keeps bounded size");
                Check(((Grid)card.FindName("Metrics")).Children.Count == 2, biz + " two default items render");
                Check(card.CurrentGameId!.GameBiz == biz, biz + " actual card context matches sample");
                Check(((TextBlock)card.FindName("Heading")).Text == (biz == "hyg_cn" ? "星球名片" : "实时便笺"), biz + " correct heading");
                await Task.Delay(220);
                var image = new RenderTargetBitmap();
                await image.RenderAsync(root);
                using var output = File.Create(Path.Combine(AppConfig.CacheFolder, "plus-note-" + biz + ".png"));
                using var stream = output.AsRandomAccessStream();
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)image.PixelWidth, (uint)image.PixelHeight, 96, 96, (await image.GetPixelsAsync()).ToArray());
                await encoder.FlushAsync();
            }
            card.CurrentGameId = new("plus-note-expanded", "hk4e_cn");
            card.ShowSnapshot(genshin);
            var settings = (Flyout)card.FindName("RefreshSettings");
            settings.ShowAt(card);
            await Task.Delay(200);
            Check(((Grid)card.FindName("MetricChoices")).Children.Count == genshin.Items.Length, "Settings offer all current-game items");
            var toggle = (ToggleSwitch)card.FindName("EnableAlerts");
            Check(card.FindName("LeadMinutes") == null && card.FindName("AlertSettingsLink") is Button { IsEnabled:true }, "Quick settings keep only a switch and direct link for reminders");
            var savedOptions = ReminderOptions.Read(GameBiz.hk4e);
            try
            {
                toggle.IsOn = !savedOptions.Enabled;
                Check(ReminderOptions.Read(GameBiz.hk4e) == (savedOptions with { Enabled = !savedOptions.Enabled }), "Quick switch immediately preserves all detailed preferences");
            }
            finally { toggle.IsOn = savedOptions.Enabled; }
            var quickImage = new RenderTargetBitmap();
            await quickImage.RenderAsync((FrameworkElement)settings.Content);
            await Release110Verification.SaveImageAsync(quickImage,"plus121-quick.png");
            settings.Hide();

            var cardBounds = card.TransformToVisual(root).TransformBounds(new Windows.Foundation.Rect(0, 0, card.ActualWidth, card.ActualHeight));
            Check(!card.SetHomeItems([]) && !card.SetHomeItems(["resin", "commission", "homeCoin", "recovery"]),
                "Home selection rejects zero or more than three items");
            Check(card.SetHomeItems(["resin", "commission", "homeCoin"]), "Can save three home items");
            root.UpdateLayout();
            var expandedBounds = card.TransformToVisual(root).TransformBounds(new Windows.Foundation.Rect(0, 0, card.ActualWidth, card.ActualHeight));
            Check(((Grid)card.FindName("Metrics")).Children.Count == 3 && expandedBounds.Width > cardBounds.Width &&
                Math.Abs(expandedBounds.Right - cardBounds.Right) < 1 && Math.Abs(expandedBounds.Bottom - cardBounds.Bottom) < 1,
                "Three items expand left while preserving the right and bottom edges");
            Check(card.SetHomeItems(["homeCoin"]), "Can save one home item");
            Check(((Grid)card.FindName("Metrics")).Children.Count == 1, "Single custom item renders");
            card.CurrentGameId = new("plus-note-selection-other", "hkrpg_cn");
            card.ShowSnapshot(rail);
            Check(((Grid)card.FindName("Metrics")).Children.Count == 2, "Another game retains its own selection");
            card.CurrentGameId = new("plus-note-selection-return", "hk4e_cn");
            card.ShowSnapshot(genshin);
            Check(((Grid)card.FindName("Metrics")).Children.Count == 1, "Returning to a game restores the saved selection");

            var flyout = (Flyout)card.FindName("DetailFlyout");
            flyout.ShowAt(card);
            await Task.Delay(250);
            var detailRows = (StackPanel)card.FindName("DetailRows");
            var detailLabels = detailRows.Children.OfType<Border>()
                .Select(row => ((Grid)row.Child).Children.OfType<TextBlock>().First().Text).ToArray();
            Check(detailLabels.Length == genshin.Items.Length - 1 && detailLabels.Contains("原粹树脂") && !detailLabels.Contains("洞天宝钱"),
                "Details still show metrics removed from the home card");
            flyout.Hide();
            await Task.Delay(200);

            AppConfig.SetValue("", "DailyNoteHomeItems", GameBiz.hk4e);
            card.ShowSnapshot(genshin);

            flyout.ShowAt(card);
            await Task.Delay(250);
            Check(((StackPanel)card.FindName("DetailRows")).Children.Count == genshin.Items.Length - 2, "Expanded note renders aligned detail rows");
            Check(((Border)card.FindName("Plate")).Background is AcrylicBrush { AlwaysUseFallback: false }, "Card uses live in-app acrylic");
            Check(flyout.FlyoutPresenterStyle.Setters.Count > 0, "Expanded note uses styled acrylic presenter");
            var expandedImage = new RenderTargetBitmap();
            await expandedImage.RenderAsync((FrameworkElement)flyout.Content);
            using (var output = File.Create(Path.Combine(AppConfig.CacheFolder, "plus-note-expanded.png")))
            using (var stream = output.AsRandomAccessStream())
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)expandedImage.PixelWidth, (uint)expandedImage.PixelHeight, 96, 96, (await expandedImage.GetPixelsAsync()).ToArray());
                await encoder.FlushAsync();
            }
            flyout.Hide();
            card.LoadAsync = (_, _, _, _) => Task.FromException<DailyNoteSnapshot>(new InvalidOperationException("隔离的加载失败"));
            card.CurrentGameId = new("plus-note-failure", "hkrpg_cn");
            card.SetActive(true);
            await Task.Delay(350);
            flyout.ShowAt(card);
            await Task.Delay(100);
            Check(((TextBlock)card.FindName("RoleMetaText")).Text == "" && ((StackPanel)card.FindName("DetailRows")).Children.Count == 0,
                "Failed new context cannot expose previous account metadata or detail rows");
            Check(((TextBlock)card.FindName("DetailText")).Visibility == Visibility.Visible, "Failed expanded note shows recovery guidance");
            flyout.Hide();
            var pending = new TaskCompletionSource<DailyNoteSnapshot>();
            bool started = false;
            card.LoadAsync = (_, _, _, _) => { loads++; started = true; return pending.Task; };
            card.CurrentGameId = new("plus-note-late", "hk4e_cn");
            card.SetActive(true);
            for (int i = 0; i < 60 && !started; i++) await Task.Delay(25);
            Check(started, "Late response test reaches actual async request");
            var nextPassport = new PassportUserInfoModel { Aid = 91802, Region = ServerRegion.miHoYo };
            var nextRole = new GameRecordRole { Aid = nextPassport.Aid, Uid = 21802, GameBiz = "hkrpg_cn", Region = "prod_gf_cn", Nickname = "新账号" };
            var nextRail = rail with { Role = nextRole };
            card.Account = () => nextPassport;
            card.LoadAsync = (_, _, _, _) => { loads++; return Task.FromResult(nextRail); };
            card.CurrentGameId = new("plus-note-new-account", "hkrpg_cn");
            pending.SetResult(genshin);
            for (int i = 0; i < 60 && card.DisplayedValue != "216"; i++) await Task.Delay(25);
            Check(card.DisplayedValue == "216", "Late former-account result cannot overwrite current game and account");
            card.SetActive(false);
            Check(!card.IsPolling, "Hidden and inactive card stops its periodic timer");
            int count = loads;
            await card.RefreshAsync(true);
            Check(loads == count, "Inactive refresh performs no fetch");
            card.CurrentGameId = new("plus-note-unsupported", "unknown_cn");
            card.SetActive(true);
            await card.RefreshAsync(false);
            Check(card.Visibility == Visibility.Collapsed && !card.IsPolling && loads == count, "Unsupported game stays hidden and idle after activation");
            root.Children.Remove(card);
            await Task.Delay(30);
            Check(!card.IsPolling, "Unloaded card releases polling and subscriptions");
            card.SetRefreshMinutes(0);
            card.CurrentGameId = new("plus-note-manual", "hkrpg_cn");
            root.Children.Add(card);
            card.SetActive(true);
            await Task.Delay(300);
            Check(loads == count && !card.IsPolling && DailyNoteCardService.RefreshMinutes == 0,
                "Manual-only preference persists and prevents a fetch on page entry");
            await card.RefreshAsync(true);
            Check(loads == count + 1 && !card.IsPolling, "Manual refresh works without starting a timer");
            card.SetRefreshMinutes(47);
            await Task.Delay(300);
            Check(loads == count + 1 && card.IsPolling && DailyNoteCardService.RefreshMinutes == 47,
                "A custom interval schedules one future refresh without fetching at save");
        }
        finally
        {
            DailyNoteCardService.RefreshMinutes = originalMinutes;
            window.Close();
        }
        return checks.ToArray();
    }
}
