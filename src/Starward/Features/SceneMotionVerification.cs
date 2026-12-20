using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Composition;
using Starward.Core;
using Starward.Core.HoYoPlay;
using Starward.Features.GameLauncher;
using Starward.Features.GameSelector;
using Starward.Features.Setting;
using Starward.Features.PlayTime;
using Starward.Features.ViewHost;
using Starward.Helpers;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Starward.Features;

internal static class SceneMotionVerification
{
    internal static async Task<string[]> RunAsync()
    {
        var results = new List<string>();
        void Check(bool ok, string name) { if (!ok) throw new InvalidOperationException(name); results.Add(name); }
        var saved = MotionPreferences.Mode;
        var root = new Grid { Width = 640, Height = 400 };
        var info = new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.SteelBlue), Width = 260, Height = 140, VerticalAlignment = VerticalAlignment.Top };
        var action = new StartGameButton { GameState = GameState.StartGame, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        root.Children.Add(info); root.Children.Add(action);
        var overlay = new Border { IsHitTestVisible = false };
        root.Children.Add(overlay);
        var window = new Window { Title = "Starward Plus · 四项动效验证", Content = root };
        try
        {
            MotionPreferences.Mode = MotionMode.Full;
            window.Activate(); await Task.Delay(160);
            using (var entrance = new GamePageEntrance(info, action))
            {
                entrance.Play();
                entrance.Dispose();
                Check(ElementCompositionPreview.GetElementVisual(action).Opacity == 1 && action.Translation.Y == 0, "Delayed action entrance cancels to its final pose on unload");
            }
            MotionPreferences.Mode = MotionMode.Off;
            using (var off = new GamePageEntrance(info, action))
            {
                off.Play();
                Check(ElementCompositionPreview.GetElementVisual(action).Opacity == 1 && info.Translation == System.Numerics.Vector3.Zero, "Off entrance is immediate");
            }
            using (var focus = new BackgroundFocusMotion(overlay))
            {
                Check(focus.SurfaceSize.X == overlay.ActualWidth && focus.SurfaceSize.Y == overlay.ActualHeight && focus.SurfaceSize.X > 0, "Focus composition surface follows actual XAML layout size");
                focus.Set(true);
                Check(focus.BlurAvailable && focus.Focused && focus.StoredOpacity == 1 && !overlay.IsHitTestVisible, "Native GPU focus effect attached to non-interactive dim overlay");
                Check(focus.StoredBlur == focus.TargetBlur && focus.StoredBlur > 0, "Off focus commits actual blur shader property immediately");
                MotionPreferences.Mode = MotionMode.Light; focus.Set(false); focus.Set(true);
                await Task.Delay(190);
                Check(focus.Focused, "Rapid focus reversal retains latest target");
                MotionPreferences.Mode = MotionMode.Off;
                focus.Set(false);
                Check(focus.StoredBlur == 0 && focus.StoredOpacity == 0, "Leaving focus clears native blur and dim in Off");
            }
            var main = MainView.Current;
            Check(((UIElement)main.FindName("Border_OverlayMask")).Opacity == 1, "Production focus host stays visible to XAML composition rendering");
            foreach (var mode in new[] { MotionMode.Full, MotionMode.Light, MotionMode.Off })
            foreach (var settingType in new[] { typeof(GeneralSetting), typeof(DownloadSetting), typeof(FileManageSetting) })
            {
                MotionPreferences.Mode = mode;
                main.NavigateTo(typeof(SettingPage));
                await Task.Delay(70);
                var settings = (SettingPage)((Frame)main.FindName("MainView_Frame")).Content;
                ((Frame)settings.FindName("Frame_Setting")).Navigate(settingType);
                await Task.Delay(70);
                Check(FocusManager.FindFirstFocusableElement(settings) is Control settingControl
                    && settingControl.Focus(FocusState.Programmatic), $"Focus real {settingType.Name} before return");
                main.NavigateTo(typeof(GameLauncherPage), new GameId("scene-probe", GameBiz.hyg_cn));
                Check(!main.SceneFocused, $"Leaving focused {settingType.Name} clears production background focus in {mode}");
            }
            MotionPreferences.Mode = MotionMode.Off;
            main.NavigateTo(typeof(SettingPage));
            Check(main.SceneFocused && main.FocusBlurAvailable, "Content navigation uses production blur controller");
            using (main.AcquireDialogFocus()) { }
            Check(main.SceneFocused, "Closing dialog preserves content-page focus");
            main.NavigateTo(typeof(GameLauncherPage), new GameId("scene-probe", GameBiz.hyg_cn));
            Check(!main.SceneFocused, "Returning to launcher restores production focus target");
            var sceneGrid = (Grid)VisualTreeHelper.GetChild(main, 0);
            Check(main.FindName("DialogFocusHost") is Border dialogHost
                && sceneGrid.Children.IndexOf(dialogHost) > sceneGrid.Children.IndexOf((UIElement)main.FindName("GameSwitcher")),
                "Dialog backdrop covers cards, action modules and navigation together");
            var opened = new TaskCompletionSource<bool>();
            var dialog = new ContentDialog { Title = "聚焦恢复验证", CloseButtonText = "关闭", XamlRoot = main.XamlRoot };
            dialog.Opened += (_, _) => opened.TrySetResult(true);
            var showing = dialog.ShowWithMotionAsync();
            try { await opened.Task.WaitAsync(TimeSpan.FromSeconds(4)); Check(main.SceneFocused, "Actual ContentDialog acquires background focus"); }
            finally { dialog.Hide(); await showing; }
            Check(!main.SceneFocused, "Actual ContentDialog close releases background focus");
            var modalHost = (Border)main.FindName("DialogFocusHost");
            var wallpaperHost = (Border)main.FindName("Border_OverlayMask");
            Check(ElementCompositionPreview.GetElementVisual(modalHost).Opacity == 0,
                "Closing dialog clears whole-interface blur overlay");
            var statsOpened = new TaskCompletionSource<bool>();
            var stats = new PlayTimeStatsDialog { CurrentGameBiz = GameBiz.nap_cn, XamlRoot = main.XamlRoot };
            stats.Opened += (_, _) => statsOpened.TrySetResult(true);
            var statsShowing = stats.ShowWithMotionAsync(GameBiz.nap_cn);
            try
            {
                await statsOpened.Task.WaitAsync(TimeSpan.FromSeconds(4));
                float blur = 0;
                if (ElementCompositionPreview.GetElementChildVisual(modalHost) is ContainerVisual layers)
                    foreach (var layer in layers.Children)
                        if (layer is SpriteVisual { Brush: CompositionEffectBrush brush })
                            brush.Properties.TryGetScalar("FocusBlur.BlurAmount", out blur);
                Check(ElementCompositionPreview.GetElementVisual(modalHost).Opacity == 1 && blur > 0
                    && ElementCompositionPreview.GetElementVisual(wallpaperHost).Opacity == 0,
                    "Real play-time dialog blurs whole interface instead of only wallpaper");
            }
            finally { stats.Hide(); await statsShowing; }
            Check(!main.SceneFocused && ElementCompositionPreview.GetElementVisual(modalHost).Opacity == 0,
                "Closing real play-time dialog restores unblurred launcher");
            // Load the real production card template, retaining keyboard/click wiring.
            var catalogue = (LauncherConfigView)main.FindName("LauncherConfigView");
            catalogue.Open(null);
            Check(main.SceneFocused, "Opening the game overview recedes the wallpaper");
            using (main.AcquireDialogFocus()) { }
            Check(main.SceneFocused, "Dismissing a nested dialog keeps overview depth");
            catalogue.GoBack();
            Check(!main.SceneFocused, "Overview back restores wallpaper depth");
            var cards = (GridView)catalogue.FindName("GridView_GameInfos");
            var card = (Grid)cards.ItemTemplate.LoadContent();
            card.DataContext = new GameInfoModel(new GameInfo { Id = "scene-card", GameBiz = GameBiz.hk4e_cn, Display = new GameInfoDisplay { Name = "原神" } });
            root.Children.Add(card);
            await Task.Delay(60);
            var feedback = GameCardMotion.Attach(card);
            MotionPreferences.Mode = MotionMode.Full;
            feedback.Select(true); feedback.SetHoverForVerification(true);
            Check(feedback.Selected && (!MotionPreferences.Full || feedback.TargetLift == -3), "Production card selects and targets subtle lift");
            MotionPreferences.Mode = MotionMode.Off;
            Check(card.Translation.Y == 0 && ((UIElement)card.FindName("MotionCardGlow")).Opacity > 0, "Off card retains static selection without lift");
            Check(!((UIElement)card.FindName("MotionCardSweep")).IsHitTestVisible, "Card sweep never intercepts pointer input");
            root.Children.Remove(card);
            await Task.Delay(30);
            action.GameState = GameState.None; action.IsChecking = true;
            Check(action.FeedbackPhase == LaunchPhase.Checking && action.IsGameActionCommandRunning && !action.ShowBusyMotion && !string.IsNullOrWhiteSpace(action.StartGameButtonText), "Real check flag is readable without spinning in Off");
            action.GameState = GameState.StartGame;
            Check(((Button)action.FindName("Button_GameAction")).IsEnabled && action.FeedbackPhase == LaunchPhase.Idle, "Resolved local launch stays actionable during background network checking");
            action.IsChecking = false;
            MotionPreferences.Mode = MotionMode.Full;
            var gate = new TaskCompletionSource<bool>();
            int executions = 0;
            var command = new AsyncRelayCommand(async () =>
            {
                executions++; action.IsPreparing = true;
                try { await gate.Task; action.GameState = GameState.GameIsRunning; }
                finally { action.IsPreparing = false; }
            });
            action.GameCommand = command;
            var execution = command.ExecuteAsync(null);
            Check(action.FeedbackPhase == LaunchPhase.Preparing && !command.CanExecute(null) && executions == 1, "Async launch command exposes actual pending phase and prevents concurrent input");
            gate.SetResult(true); await execution;
            await Task.Yield();
            Check(action.FeedbackPhase == LaunchPhase.Running && !action.IsPreparing, "Reported running state wins after successful command completion");
            Check(((ProgressRing)action.FindName("BusyIndicator")).Visibility == Visibility.Collapsed, "Actual busy indicator clears after async command completion");
            int transitions = action.StatusTransitionCount;
            action.RunningGameTime = "00:01"; action.RunningGameTime = "00:02";
            Check(action.StatusTransitionCount == transitions, "Running clock ticks do not repeat status animations");
            action.GameState = GameState.StartGame; action.IsPreparing = true; action.IsPreparing = false;
            Check(action.FeedbackPhase == LaunchPhase.Idle && !action.IsGameActionCommandRunning, "Cancelled/failed prepare returns to real ready state");
            action.GameState = GameState.ComingSoon;
            Check(!action.IsGameActionCommandRunning, "Unavailable game does not fake a busy spinner");
            main.NavigateTo(typeof(SettingPage));
        }
        finally { window.Close(); MotionPreferences.Mode = saved; }
        return results.ToArray();
    }
}
