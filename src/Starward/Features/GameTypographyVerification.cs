using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Controls.Primitives;
using Starward.Core;
using Starward.Core.HoYoPlay;
using Starward.Features.GameLauncher;
using Starward.Features.PlayTime;
using Starward.Features.Setting;
using Starward.Helpers;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;

namespace Starward.Features;

internal static class GameTypographyVerification
{
    internal static async Task<string[]> RunAsync()
    {
        var checks = new List<string>();
        void Check(bool ok, string name) { if (!ok) throw new InvalidOperationException(name); checks.Add(name); }
        var preview = new Grid { Width = 1000, Height = 560, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 28, 29, 34)) };
        var window = new Window { Title = "Starward Plus · 游戏字体可读性验证", Content = preview };
        var probes = new List<(UserControl Root, TextBlock Text, TextBlock Digits, Button Button, FontIcon Icon, TextBlock Mono, string Biz, string IconFont)>();
        var defaults = new List<TextBlock>();
        var defaultIcons = new List<FontIcon>();
        string[] games = ["hk4e_cn", "hkrpg_cn", "nap_cn", "hyg_cn"];
        try
        {
            for (int i = 0; i < games.Length; i++)
            {
                preview.ColumnDefinitions.Add(new ColumnDefinition());
                var stack = new StackPanel { Spacing = 18, Margin = new Thickness(15, 22, 15, 15) };
                var text = new TextBlock { Text = "启动游戏 · 星穹铁道\n简体中文 AaBb 012345", FontSize = 18, TextWrapping = TextWrapping.Wrap, Height = 62, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) };
                var digits = new TextBlock { Text = "更新 12.34 GB\n2026/12/02  100%", FontSize = 16, TextWrapping = TextWrapping.Wrap, Foreground = text.Foreground };
                var button = new Button { Content = "启动游戏", Width = 180, Height = 44, FontSize = 16 };
                var icon = new FontIcon { Glyph = "\uE72B", FontSize = 22, Foreground = text.Foreground };
                var mono = new TextBlock { Text = "UID 123456789", FontFamily = new FontFamily("Consolas"), Foreground = text.Foreground };
                stack.Children.Add(text); stack.Children.Add(digits); stack.Children.Add(button); stack.Children.Add(icon); stack.Children.Add(mono);
                var longText = new TextBlock { Text = "下载完成后可进入游戏。切换游戏只更改该游戏的文字，设置和公共导航继续保留默认字体。", FontSize = 14, TextWrapping = TextWrapping.Wrap, Foreground = text.Foreground };
                stack.Children.Add(longText);
                var root = new UserControl { Content = stack };
                string iconFont = icon.FontFamily.Source;
                GameTypography.Apply(root, games[i]);
                Grid.SetColumn(root, i); preview.Children.Add(root);
                probes.Add((root, text, digits, button, icon, mono, games[i], iconFont));
                var defaultText = new TextBlock { Text = text.Text, FontSize = text.FontSize, TextWrapping = text.TextWrapping, Height = text.Height, Foreground = text.Foreground, Width = 220, Opacity = 1, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(15, 0, 15, 0) };
                Grid.SetColumn(defaultText, i); preview.Children.Add(defaultText); defaults.Add(defaultText);
                var defaultIcon = new FontIcon { Glyph = icon.Glyph, FontSize = icon.FontSize, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 78), Foreground = text.Foreground };
                Grid.SetColumn(defaultIcon, i); preview.Children.Add(defaultIcon); defaultIcons.Add(defaultIcon);
            }
            window.Activate();
            await Task.Delay(350);
            await SavePreviewAsync(preview);
            for (int i = 0; i < probes.Count; i++)
            {
                var p = probes[i];
                var font = GameTypography.ForGame(p.Biz);
                if (font is null)
                {
                    Check(!p.Text.FontFamily.Source.Contains("/Font/Game/") && !p.Button.FontFamily.Source.Contains("/Font/Game/"),
                        p.Biz + " missing font uses default for text and buttons");
                    Check(p.Icon.FontFamily.Source == defaultIcons[i].FontFamily.Source && p.Mono.FontFamily.Source == "Consolas",
                        p.Biz + " missing font preserves icon and monospace");
                    Check(!p.Text.IsTextTrimmed && !p.Digits.IsTextTrimmed && p.Text.ActualWidth > 0,
                        p.Biz + " default font remains readable");
                    continue;
                }
                Check(p.Text.FontFamily.Source == font.Source, p.Biz + " real TextBlock uses local game font");
                Check(p.Button.FontFamily.Source == font.Source, p.Biz + " real Button template uses local game font");
                Check(p.Icon.FontFamily.Source == defaultIcons[i].FontFamily.Source && !p.Icon.FontFamily.Source.Contains("/Font/Game/"), p.Biz + " loaded icon matches unscoped default icon font");
                Check(p.Mono.FontFamily.Source == "Consolas", p.Biz + " explicit monospace preserved");
                var slot = LayoutInformation.GetLayoutSlot(p.Text);
                var naturalText = new TextBlock { Text = p.Text.Text, FontFamily = font, FontSize = p.Text.FontSize, TextWrapping = p.Text.TextWrapping };
                naturalText.Measure(new Windows.Foundation.Size(slot.Width, double.PositiveInfinity));
                Check(!p.Text.IsTextTrimmed && naturalText.DesiredSize.Height <= slot.Height + 1 && !p.Digits.IsTextTrimmed,
                    p.Biz + " Chinese and numeric sample fits natural text height within layout slot");
                var rendered = new RenderTargetBitmap(); await rendered.RenderAsync(p.Text);
                var defaultRendered = new RenderTargetBitmap(); await defaultRendered.RenderAsync(defaults[i]);
                byte[] gamePixels = (await rendered.GetPixelsAsync()).ToArray();
                byte[] systemPixels = (await defaultRendered.GetPixelsAsync()).ToArray();
                Check(!SHA256.HashData(gamePixels).SequenceEqual(SHA256.HashData(systemPixels)),
                    p.Biz + " custom font produces distinct native pixels from system default");
                var dynamicText = new TextBlock { Text = "动态内容 123", Foreground = p.Text.Foreground };
                ((StackPanel)p.Root.Content).Children.Add(dynamicText);
                for (int wait = 0; wait < 30 && dynamicText.FontFamily.Source != font.Source; wait++)
                    await Task.Delay(20);
                Check(dynamicText.FontFamily.Source == font.Source, p.Biz + " dynamically added text inherits game scope");
                var nestedText = new TextBlock { Text = "嵌套记录 123", Style = (Style)Application.Current.Resources["BodyTextBlockStyle"] };
                var nestedButton = new Button { Content = "查看记录" };
                var nestedStack = new StackPanel(); nestedStack.Children.Add(nestedText); nestedStack.Children.Add(nestedButton);
                var nestedPage = new Page { Content = nestedStack };
                var nestedFrame = new Frame { Content = nestedPage };
                ((StackPanel)p.Root.Content).Children.Add(nestedFrame);
                for (int wait = 0; wait < 40 && (nestedText.FontFamily.Source != font.Source || nestedButton.FontFamily.Source != font.Source); wait++)
                    await Task.Delay(20);
                Check(nestedText.FontFamily.Source == font.Source && nestedButton.FontFamily.Source == font.Source,
                    p.Biz + $" nested Frame and explicit style retain game font: text={nestedText.FontFamily.Source}, button={nestedButton.FontFamily.Source}");
            }
            var image = new RenderTargetBitmap(); await image.RenderAsync(preview);
            using (var output = File.Create(Path.Combine(AppConfig.CacheFolder, "plus-font-preview.png")))
            using (var stream = output.AsRandomAccessStream())
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)image.PixelWidth, (uint)image.PixelHeight, 96, 96, (await image.GetPixelsAsync()).ToArray());
                await encoder.FlushAsync();
            }
            var gameFrame = new Frame();
            gameFrame.Navigate(typeof(GameLauncherPage), new GameId("font-verification", GameBiz.hyg_cn));
            Check(((Page)gameFrame.Content).FontFamily.Source == (GameTypography.ForGame(GameBiz.hyg_cn)?.Source ?? FontFamily.XamlAutoFontFamily.Source), "Production PageBase navigation applies game font");
            var settingsFrame = new Frame();
            settingsFrame.Navigate(typeof(SettingPage), new GameId("font-verification", GameBiz.hyg_cn));
            Check(!((Page)settingsFrame.Content).FontFamily.Source.Contains("/Font/Game/"), "Production settings retain default despite game navigation parameter");
            var publicDialog = new ContentDialog();
            Check(!publicDialog.FontFamily.Source.Contains("/Font/Game/"), "Common dialogs remain default");
            var gameDialog = new ContentDialog(); GameTypography.Apply(gameDialog, GameBiz.hyg_cn);
            Check(gameDialog.FontFamily.Source == (GameTypography.ForGame(GameBiz.hyg_cn)?.Source ?? FontFamily.XamlAutoFontFamily.Source), "Explicit game dialog has its local font");
            GameTypography.Apply(probes[0].Root, "bh3_cn");
            await Task.Delay(30);
            Check(!probes[0].Root.FontFamily.Source.Contains("/Font/Game/") && probes[0].Root.Resources.Count == 0,
                $"Unknown game restores root font and local resources: {probes[0].Root.FontFamily.Source}, count={probes[0].Root.Resources.Count}");
            Check(!probes[0].Text.FontFamily.Source.Contains("/Font/Game/") && !probes[0].Button.FontFamily.Source.Contains("/Font/Game/"), "Loaded descendants restore default on unknown game");
            GameTypography.Apply(probes[0].Root, GameBiz.hyg_cn);
            await Task.Delay(30);
            Check(probes[0].Root.FontFamily.Source == (GameTypography.ForGame(GameBiz.hyg_cn)?.Source ?? FontFamily.XamlAutoFontFamily.Source), "Reused scope switches to latest game");
            Check(probes[0].Text.FontFamily.Source == (GameTypography.ForGame(GameBiz.hyg_cn)?.Source ?? FontFamily.XamlAutoFontFamily.Source) && probes[0].Button.FontFamily.Source == (GameTypography.ForGame(GameBiz.hyg_cn)?.Source ?? FontFamily.XamlAutoFontFamily.Source), "Loaded descendants switch to latest game font");
            var descriptor = GameFontPolicy.ForGame(GameBiz.hyg_cn)!;
            Check(GameTypography.ReadFont(descriptor, Path.Combine(AppConfig.CacheFolder, "not-a-font.ttf")) is null, "Missing font falls back without throwing");
            string badFont = Path.Combine(AppConfig.CacheFolder, "plus-invalid-font.ttf");
            await File.WriteAllBytesAsync(badFont, new byte[2048]);
            Check(GameTypography.ReadFont(descriptor, badFont) is null, "Malformed font header falls back without throwing");
            Check(!Application.Current.Resources.ContainsKey(typeof(TextBlock)), "No global TextBlock style installed");
            await VerifyButtonTextAsync(preview, games.Append("bh3_cn"), Check);
        }
        finally { window.Close(); }
        return checks.ToArray();
    }

    private static async Task VerifyButtonTextAsync(Grid preview, IEnumerable<string> games, Action<bool, string> check)
    {
        var badge = new PlayTimeButton { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var action = new StartGameButton { GameState = GameState.StartGame, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        preview.Children.Clear();
        preview.ColumnDefinitions.Clear();
        preview.Children.Add(badge);
        preview.Children.Add(action);
        preview.UpdateLayout();
        await Task.Delay(180);
        var label = (TextBlock)badge.FindName("DurationText");
        var clock = (FontIcon)badge.FindName("ClockIcon");
        var caption = (TextBlock)action.FindName("TextBlock_StartGame");
        var previous = (TextBlock)action.FindName("TextBlock_PreviousAction");
        check(previous.TextLineBounds == caption.TextLineBounds, "Outgoing and incoming action captions share line bounds");
        foreach (string game in games)
        {
            GameTypography.Apply(preview, game);
            foreach (int minutes in new[] { 0, 9800, 740759 })
            {
                badge.PlayTimeTotal = TimeSpan.FromMinutes(minutes);
                preview.UpdateLayout();
                double offset = await InkCenterAsync(label, badge) - await InkCenterAsync(clock, badge);
                check(Math.Abs(offset) <= 1.5 && !label.IsTextTrimmed, $"Duration {game} {label.Text}: ink offset {offset:F2} DIP");
            }
            foreach (string text in new[] { "开始游戏", "安装游戏", "Play game" })
            {
                caption.Text = text;
                preview.UpdateLayout();
                double offset = await InkCenterAsync(caption, action) - action.ActualHeight / 2;
                check(Math.Abs(offset) <= 2 && !caption.IsTextTrimmed, $"Action {game} {text}: ink offset {offset:F2} DIP");
                // Render the parent with room for ascenders and descenders, including ink outside the tight line box.
                var parent = (FrameworkElement)caption.Parent;
                var tight = await InkAreaAsync(parent);
                var bounds = caption.TextLineBounds;
                caption.TextLineBounds = TextLineBounds.Full;
                preview.UpdateLayout();
                var full = await InkAreaAsync(parent);

                caption.TextLineBounds = bounds;
                check(full > 0 && tight >= full * .92, $"Action {game} {text} preserves glyph coverage ({tight}/{full})");
            }
        }
        GameTypography.Apply(preview, null);
    }

    private static async Task<int> InkAreaAsync(FrameworkElement element)
    {
        var image = new RenderTargetBitmap();
        await image.RenderAsync(element);
        var pixels = (await image.GetPixelsAsync()).ToArray();
        int area = 0;
        for (int i = 3; i < pixels.Length; i += 4) area += pixels[i];
        return area;
    }
    private static async Task<double> InkCenterAsync(FrameworkElement element, FrameworkElement host)
    {
        var row = (FrameworkElement)element.Parent;
        var image = new RenderTargetBitmap();
        await image.RenderAsync(row);
        var pixels = (await image.GetPixelsAsync()).ToArray();
        double left = element.TransformToVisual(row).TransformPoint(default).X;
        double scaleX = image.PixelWidth / row.ActualWidth;
        int first = int.MaxValue, last = -1;
        for (int offset = 0; offset < pixels.Length; offset += 4)
        {
            if (pixels[offset + 3] < 60) continue;
            int x = offset / 4 % image.PixelWidth;
            if (x < left * scaleX - 1 || x > (left + element.ActualWidth) * scaleX + 1) continue;
            int y = offset / 4 / image.PixelWidth;
            first = Math.Min(first, y);
            last = Math.Max(last, y);
        }
        if (last < first) throw new InvalidOperationException($"Ink missing on {element.Name}");
        double localCenter = (first + last + 1) * .5 * row.ActualHeight / image.PixelHeight;
        return row.TransformToVisual(host).TransformPoint(new Windows.Foundation.Point(0, localCenter)).Y;
    }

    private static async Task SavePreviewAsync(FrameworkElement preview)
    {
        var image = new RenderTargetBitmap(); await image.RenderAsync(preview);
        using var output = File.Create(Path.Combine(AppConfig.CacheFolder, "plus-font-preview.png"));
        using var stream = output.AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)image.PixelWidth, (uint)image.PixelHeight, 96, 96, (await image.GetPixelsAsync()).ToArray());
        await encoder.FlushAsync();
    }
}
