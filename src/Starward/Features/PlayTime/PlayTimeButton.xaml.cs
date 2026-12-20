using Starward.Helpers;
using Dapper;
using System.Linq;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Starward.Core;
using Starward.Features.Database;
using System;
using System.Threading.Tasks;


namespace Starward.Features.PlayTime;

[INotifyPropertyChanged]
public sealed partial class PlayTimeButton : UserControl
{


    public GameBiz CurrentGameBiz { get; set; }


    private readonly ILogger<PlayTimeButton> _logger = AppConfig.GetLogger<PlayTimeButton>();



    public PlayTimeButton()
    {
        this.InitializeComponent();
        _refreshTimer.Tick += (_, _) =>
        {
            if (IsLoaded && XamlRoot?.IsHostVisible == true) InitializePlayTime();
        };
        Unloaded += (_, _) =>
        {
            RuntimeBudget.Changed -= ApplyBudget;
            _refreshTimer.Stop();
            _pulse?.Stop();
            _pulse = null;
        };
    }

    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(5) };



    public TimeSpan PlayTimeTotal { get; set => SetProperty(ref field, value); }



    private void UserControl_Loaded(object sender, RoutedEventArgs e)
    {
        RuntimeBudget.Changed += ApplyBudget;
        ApplyBudget();
    }



    private Storyboard? _pulse;
    private void ApplyBudget()
    {
        if (RuntimeBudget.Reduced)
        {
            _refreshTimer.Stop();
            _pulse?.Stop();
            _pulse = null;
        }
        else { InitializePlayTime(); _refreshTimer.Start(); }
    }

    private void UpdateStatus(GameBiz game)
    {
        var live = RuntimeBudget.Sessions.FirstOrDefault(s=>s.Biz == game.Value);
        bool running = false;
        string? message = null;
        if (live != null)
        {
            using var db = DatabaseService.CreateConnection();
            var now = DateTimeOffset.Now;
            var last = db.ExecuteScalar<long>("SELECT COALESCE(MAX(TimeStamp),0) FROM PlayTimeItem WHERE GameBiz=@Biz AND Pid=@Pid AND TimeStamp>=@Start AND State IN (1,2)", live);
            var age = now.ToUnixTimeMilliseconds() - live.Start;
            running = last > 0 && now.ToUnixTimeMilliseconds()-last < 65000 &&
                App.FindInstanceForKey($"StarwardPlus.PlayTime.{PlusIdentity.Paths.InstanceSuffix}.{live.Pid}") != null;
            var color = running ? (byte)0 : age > 65000 ? (byte)1 : (byte)2;
            StatusDot.Fill = new SolidColorBrush(color switch
            {
                0 => Windows.UI.Color.FromArgb(255,132,229,175),
                1 => Windows.UI.Color.FromArgb(255,255,180,102),
                _ => Windows.UI.Color.FromArgb(255,229,221,202)
            });
            var begin = GameSelector.GameOverviewPanel.TodayStart(now);
            var today = AppConfig.GetService<PlayTimeStatsService>().GetPlayTimeInRange(game,begin,now).Sum(x=>x.EndTime-x.StartTime);
            message = (running ? "正在记录游玩时间" : color==1 ? "未检测到近期计时记录，请检查权限" : "正在确认计时") +
                $"\n本次  {TimeSpanToString(TimeSpan.FromMilliseconds(age))}    今日已记录  {TimeSpanToString(TimeSpan.FromMilliseconds(today))}\n开始  {PlayTimeStatsService.Local(live.Start):HH:mm}    累计  {TimeSpanToString(PlayTimeTotal)}";
        }
        StatusDot.Visibility = live == null ? Visibility.Collapsed : Visibility.Visible;
        if (message == null) ToolTipService.SetToolTip(Border_Playtime,null);
        else if (ToolTipService.GetToolTip(Border_Playtime) is ToolTip hint) hint.Content = message;
        else ToolTipService.SetToolTip(Border_Playtime,new ToolTip { Content=message,CornerRadius=new CornerRadius(12),Padding=new Thickness(14,10,14,10),Background=(Brush)Application.Current.Resources["CustomOverlayAcrylicBrush"] });
        if (running && MotionPreferences.Full && _pulse == null)
        {
            var fade = new DoubleAnimation { From=1,To=.42,Duration=new Duration(TimeSpan.FromSeconds(1.2)),AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever };
            Storyboard.SetTarget(fade,StatusDot);
            Storyboard.SetTargetProperty(fade,"Opacity");
            _pulse=new Storyboard();
            _pulse.Children.Add(fade);
            _pulse.Begin();
        }
        else if (!running || !MotionPreferences.Full) { _pulse?.Stop(); _pulse=null; }
    }

    private void InitializePlayTime()
    {
        try
        {
            GameBiz gameBiz = CurrentGameBiz.IsBilibili() ? $"{CurrentGameBiz.Game}_cn" : CurrentGameBiz;
            PlayTimeTotal = DatabaseService.GetValue<TimeSpan>($"playtime_total_{gameBiz}", out _);
            UpdateStatus(gameBiz);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Initialize play time");
        }
    }



    public static string TimeSpanToString(TimeSpan timeSpan)
    {
        int totalMinutes = (int)Math.Round(timeSpan.TotalMinutes);
        int hours = totalMinutes / 60, minutes = totalMinutes % 60;
        return $"{hours}h {minutes}m";
    }


    [RelayCommand]
    private async Task OpenStatsDialogAsync()
    {
        await new PlayTimeStatsDialog
        {
            CurrentGameBiz = CurrentGameBiz,
            XamlRoot = this.XamlRoot,
        }.ShowWithMotionAsync(CurrentGameBiz);
        InitializePlayTime();
    }


}
