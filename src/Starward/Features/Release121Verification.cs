using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Starward.Core;
using Starward.Features.GameRecord.DailyNote;
using Starward.Features.Setting;
using Starward.Helpers;

namespace Starward.Features;

internal static class Release121Verification
{
    internal static async Task<List<string>> RunAsync()
    {
        List<string> results = [];
        void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
            results.Add(description);
        }

        var frame = new Frame();
        var root = new Grid { Width=1080, Height=560, RequestedTheme=ElementTheme.Dark,
            Background=new SolidColorBrush(Windows.UI.Color.FromArgb(255,23,34,50)) };
        root.Children.Add(frame);
        var window = new Window { Content=root, Title="Starward Plus · 1.2.1 设置验证" };
        async Task Capture(string name)
        {
            await Task.Delay(320);
            root.UpdateLayout();
            var image = new RenderTargetBitmap();
            await image.RenderAsync(root);
            await Release110Verification.SaveImageAsync(image,"plus121-"+name+".png");
        }
        var previous=ReminderOptions.Read(GameBiz.hkrpg);
        var genshin=ReminderOptions.Read(GameBiz.hk4e);
        try
        {
            window.AppWindow.Resize(new Windows.Graphics.SizeInt32(1720,998));
            window.Activate();
            frame.Navigate(typeof(SettingPage), new ReminderTarget(GameBiz.hkrpg));
            await Capture("alerts");
            var page=(SettingPage)frame.Content;
            var host=(Frame)page.FindName("Frame_Setting");
            var panel=(ReminderSetting)host.Content;
            var game=(ComboBox)panel.FindName("Game");
            Check(game.SelectedIndex==1 && ((NavigationViewItem)page.FindName("ReminderItem")).IsSelected,
                "Reminder shortcut selects active game and matching navigation item");
            var lead=(NumberBox)panel.FindName("LeadMinutes");
            var at=(TimePicker)panel.FindName("TaskAt");
            lead.Value=45;
            at.Time=new TimeSpan(20,35,0);
            await Task.Delay(100);
            Check(ReminderOptions.Read(GameBiz.hkrpg)==(previous with { Lead=45, Daily=1235 }),
                "Detail edits preserve switch and unrelated preferences");
            game.SelectedIndex=2;
            Check(((Grid)panel.FindName("DispatchPanel")).Visibility==Visibility.Collapsed,
                "Games without dispatch data do not show dispatch reminders");
            game.SelectedIndex=1;
            Check(lead.Value==45 && at.Time==new TimeSpan(20,35,0) && ReminderOptions.Read(GameBiz.hk4e)==genshin,
                "Switching between game preferences restores per-game times");
            var scroll=(ScrollViewer)panel.FindName("Scroll");
            scroll.ChangeView(null,scroll.ScrollableHeight,null,true);
            await Capture("quiet");
            Check(((TimePicker)panel.FindName("QuietUntil")).ActualWidth>0,"Quiet hours render with a native time picker");
            var sections=(NavigationView)page.FindName("Sections");
            sections.SelectedItem=sections.MenuItems[1];
            host.Navigate(typeof(GeneralSetting));
            await Capture("general");
            var general=(GeneralSetting)host.Content;
            foreach(int width in new[]{1080,880})
            {
                root.Width=width;
                root.UpdateLayout();
                var motion=(ComboBox)general.FindName("ComboBox_Motion");
                var budget=(ComboBox)general.FindName("Budget");
                double Y(UIElement element)=>element.TransformToVisual(root).TransformPoint(default).Y;
                Check(motion.ActualWidth>0 && budget.ActualWidth>0 && Y(budget)>Y(motion)+motion.ActualHeight,
                    $"Motion and budget controls have separate bounds at {width}");
                Check(motion.SelectedIndex==(int)MotionPreferences.Mode && budget.SelectedIndex==RuntimeBudget.Mode,
                    $"Motion and budget show independent saved preferences at {width}");
            }
            sections.SelectedItem=sections.MenuItems[4];
            host.Navigate(typeof(FileManageSetting));
            await Capture("storage");
            var storage=(FileManageSetting)host.Content;
            Check(((Grid)storage.FindName("Bar")).ActualWidth>0 && ((Button)storage.FindName("Review")).ActualWidth>0,
                "Storage and maintenance page fits compact window");
            if (Environment.GetEnvironmentVariable("PLUS_TEST_DISK_CACHE")=="1" &&
                Environment.GetCommandLineArgs().Any(x=>x.StartsWith("--plus-root64=")) && StorageCare.Entry==null)
            {
                await storage.ClearDiskCacheAsync();
                Check(true,"Isolated WebView2 DiskCache clear completed");
            }
            results.AddRange(await Task.Run(StorageVerification.Run));
        }
        finally
        {
            previous.Save(GameBiz.hkrpg);
            window.Close();
        }
        return results;
    }
}
