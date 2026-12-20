using System;
using Starward.Helpers;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Starward.Features.GameSelector;

namespace Starward.Features.PlayTime;

internal static class PlayTimeComparison
{
    internal static async Task ShowAsync(XamlRoot root, InstalledGameModel[] games)
    {
        var dialog=await CreateAsync(root,games);
        await dialog.ShowWithMotionAsync();
    }

    internal static async Task<ContentDialog> CreateAsync(XamlRoot root, InstalledGameModel[] games)
    {
        var now = DateTimeOffset.Now;
        int offset = Math.Clamp(AppConfig.PlayTimeDayStartHour,-23,23);
        var day = now.LocalDateTime.AddHours(-offset);
        var start = new DateTime(day.Year,day.Month,1).AddHours(offset);
        var stats = AppConfig.GetService<PlayTimeStatsService>();
        var unique = games.DistinctBy(g=>PlayTimeStatsService.Canonical(g.GameId.GameBiz)).ToArray();
        var totals = await Task.Run(()=>unique.Select(g=>(g.GameName,Ms:stats.GetPlayTimeInRange(g.GameId.GameBiz,start,now).Sum(s=>s.EndTime-s.StartTime))).OrderByDescending(x=>x.Ms).ToArray());
        var total = totals.Sum(x=>x.Ms);
        var body = new StackPanel { Spacing=20, Width=370 };
        var chart = new Grid { Width=176,Height=176 };
        chart.Children.Add(new Ellipse {Stroke=new SolidColorBrush(Windows.UI.Color.FromArgb(40,140,150,160)),StrokeThickness=16});
        var list = new StackPanel {Spacing=12};
        double degrees = -90;
        int index=0;
        foreach(var row in totals)
        {
            double share = row.Ms/(double)Math.Max(1,total);
            uint rgb = new uint[]{0x84B9EF,0xE9BB78,0x7DD1B9,0xC6A0E2,0xEC9494,0x98CB76,0x9CA7E7}[index++%7];
            var color = new SolidColorBrush(Windows.UI.Color.FromArgb(255,(byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb));
            if(share>0)
            {
                chart.Children.Add(new Ellipse
                {
                    Stroke=color,StrokeThickness=16,
                    StrokeDashArray=new DoubleCollection { share*10*Math.PI, 32 },
                    RenderTransform=new RotateTransform {Angle=degrees,CenterX=88,CenterY=88}
                });
                degrees+=share*360;
            }
            var entry = new Grid();
            entry.Children.Add(new Ellipse {Width=10,Height=10,Fill=color,HorizontalAlignment=HorizontalAlignment.Left});
            entry.Children.Add(new TextBlock {Text=row.GameName,Margin=new Thickness(22,0,165,0),TextTrimming=TextTrimming.CharacterEllipsis});
            entry.Children.Add(new TextBlock {Text=$"{PlayTimeButton.TimeSpanToString(TimeSpan.FromMilliseconds(row.Ms))}     {share:P1}", HorizontalAlignment=HorizontalAlignment.Right});
            list.Children.Add(entry);
            entry.Loaded += (_,_) => PlusMotion.Reveal(entry, MotionPreferences.Duration(230,100), 0, 8,
                MotionPreferences.Duration(45 + Math.Min(6,list.Children.IndexOf(entry))*26,0));
        }
        chart.Children.Add(new TextBlock {Text=PlayTimeButton.TimeSpanToString(TimeSpan.FromMilliseconds(total)),FontSize=19,FontWeight=Microsoft.UI.Text.FontWeights.SemiBold,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center});
        chart.Loaded += (_,_) => PlusMotion.Reveal(chart, MotionPreferences.Duration(320,130), 0, 10);
        body.Children.Add(chart);
        body.Children.Add(new ScrollViewer {Content=list,MaxHeight=184,Padding=new Thickness(0,0,12,0)});
        body.Children.Add(new TextBlock {Text="按已安装游戏统计，同一计时渠道仅计算一次。",FontSize=12,Opacity=.7});
        return new ContentDialog {XamlRoot=root,Title=$"{day:yyyy 年 M 月}   ·   综合统计",Content=body,CloseButtonText="关闭"};
    }
}
