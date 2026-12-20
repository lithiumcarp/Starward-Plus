using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using Starward.Helpers;
using System.Globalization;
using System.Linq;
using static Starward.Features.PlayTime.PlayTimeStatsService;

namespace Starward.Features.PlayTime;

public sealed partial class PlayTimeStatsDialog
{
    private DateTime _month;
    private int Offset => Math.Clamp(AppConfig.PlayTimeDayStartHour,-23,23);
    private DateTime CurrentMonth => MonthOf(DateTime.Now.AddHours(-Offset));
    private static DateTime MonthOf(DateTime d) => new(d.Year,d.Month,1);
    private static string Duration(long ms) => PlayTimeButton.TimeSpanToString(TimeSpan.FromMilliseconds(ms));
    private static TextBlock Label(string title, double size = 14, double opacity = 1) => new()
    {
        Text = title, FontSize = size, Opacity = opacity, VerticalAlignment = VerticalAlignment.Center,
        FontWeight = size > 15 ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal
    };
    private static StackPanel Line(int spacing = 12) => new() { Orientation = Orientation.Horizontal, Spacing = spacing, VerticalAlignment = VerticalAlignment.Center };
    private static Border Tile(UIElement child) => new()
    {
        CornerRadius = new CornerRadius(12), Padding = new Thickness(18,12,18,12), Child = child,
        Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(22,150,160,180))
    };

    private void PreviousMonth(object sender, RoutedEventArgs e) => SetMonth(_month.AddMonths(-1));
    private void NextMonth(object sender, RoutedEventArgs e) => SetMonth(_month.AddMonths(1));
    private void ClearFilter(object sender, RoutedEventArgs e) => SetMonth(_month);
    private void SetMonth(DateTime month)
    {
        if (month.Year < 1970 || month > CurrentMonth) return;
        _month = month;
        Filter.Date = null;
        RenderSection();
    }
    private void FilterChanged(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args)
    {
        if (args.NewDate is { } date) _month = MonthOf(date.Date);
        RenderSection();
    }
    private void SectionChanged(object sender, SelectionChangedEventArgs e) => RenderSection();

    private void RenderSection()
    {
        if (!_playTimeLoaded) return;
        bool overview = Section.SelectedIndex == 0;
        Summary.Visibility = overview ? Visibility.Visible : Visibility.Collapsed;
        Journal.Visibility = overview ? Visibility.Collapsed : Visibility.Visible;
        Records.Children.Clear();
        if (overview)
        {
            PlusMotion.Reveal(Summary, MotionPreferences.Duration(200, 100), 0, 7);
            return;
        }
        PlusMotion.Reveal(Records, MotionPreferences.Duration(205, 95), 0, 8);
        bool history = Section.SelectedIndex == 1;
        Add.Visibility = Clear.Visibility = Filter.Visibility = history ? Visibility.Visible : Visibility.Collapsed;
        Filter.MaxDate = CurrentMonth.AddMonths(1).AddDays(-1);
        Period.Text = _month.ToString("yyyy 年 M 月");
        Next.IsEnabled = _month < CurrentMonth;
        try
        {
            if (!history) { ShowReport(); return; }
            var first = (Filter.Date?.Date ?? _month).AddHours(Offset);
            var until = Filter.Date is null ? first.AddMonths(1) : first.AddDays(1);
            // Keep original edges so editing a cross-month entry never truncates it.
            var rows = _playTimeStatsService.GetPlayTimeInRange(CurrentGameBiz, DateTimeOffset.UnixEpoch, DateTimeOffset.Now, originals:true)
                .Where(x => Local(x.EndTime) > first && Local(x.StartTime) < until).Reverse().ToArray();
            if (rows.Length == 0) Records.Children.Add(Label("这段时间暂无游玩记录。",14,.75));
            if (rows.Any(x=>x.Manual)) Records.Children.Add(Label("补录与自动记录重叠时，仅统计未覆盖的时段。",12,.75));
            void Page(int skip)
            {
                foreach (var r in rows.Skip(skip).Take(40))
                {
                    var start = Local(r.StartTime);
                    var end = Local(r.EndTime);
                    var line = Line(24);
                    var times=Label($"{start:MM/dd  HH:mm}    →    {end:MM/dd  HH:mm}");
                    times.Width=248;
                    line.Children.Add(times);
                    var duration = Label(Duration(r.EndTime - r.StartTime),17);
                    duration.Width = 126;
                    line.Children.Add(duration);
                    var active = RuntimeBudget.Sessions.Any(s => s.Pid == r.Pid && s.Start == r.StartTime);
                    line.Children.Add(Label(r.Manual ? "手动补录" : active ? "记录中" : r.Interruption ? "中断" : "正常",12,.7));
                    var grid = new Grid();
                    grid.Children.Add(line);
                    if (r.Manual)
                    {
                        var actions = Line();
                        actions.HorizontalAlignment = HorizontalAlignment.Right;
                        var edit = new Button { Content="编辑" };
                        edit.Click += (_,_) => Editor(r);
                        var undo = new Button { Content="撤销" };
                        undo.Click += (_,_) => Editor(r,true);
                        actions.Children.Add(edit);
                        actions.Children.Add(undo);
                        grid.Children.Add(actions);
                    }
                    var tile = Tile(grid);
                    Records.Children.Add(tile);
                    if (Records.Children.Count <= skip + 6)
                        PlusMotion.Reveal(tile, MotionPreferences.Duration(220, 95), 0, 6,
                            MotionPreferences.Duration((Records.Children.Count-skip)*19, 0));
                }
                if (skip + 40 >= rows.Length) return;
                var more = new Button {Content="更多记录"};
                more.Click += (_,_) => { Records.Children.Remove(more); Page(skip+40); };
                Records.Children.Add(more);
            }
            Page(0);
        }
        catch (Exception) { Records.Children.Add(Label("暂时无法读取记录，请稍后再试。")); }
    }

    private void AddRecord(object sender, RoutedEventArgs e) => Editor(null);
    private void Editor(PlayTimeStats? row, bool remove = false)
    {
        Records.Children.Clear();
        var form = new StackPanel {Spacing=14};
        form.Children.Add(Label(remove ? "确认撤销这条补录？" : "补录游玩时间",20));
        var when = Filter.Date?.Date ?? (_month == CurrentMonth ? DateTime.Today : _month);
        var finish = row == null ? when + DateTime.Now.TimeOfDay : Local(row.EndTime).LocalDateTime;
        var start = row == null ? finish.AddHours(-1) : Local(row.StartTime).LocalDateTime;
        Func<DateTimeOffset> Picker(string name, DateTime time)
        {
            var line = Line();
            var date = new CalendarDatePicker { Date = time.Date };
            var clock = new TextBox { Text=time.ToString("HH:mm"), MaxLength=5, Width=96, PlaceholderText="HH:mm" };
            line.Children.Add(Label(name));
            line.Children.Add(date);
            line.Children.Add(clock);
            line.IsHitTestVisible = !remove;
            date.IsEnabled = clock.IsEnabled = !remove;
            form.Children.Add(line);
            return () =>
            {
                if (date.Date == null || !TimeOnly.TryParseExact(clock.Text,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var t))
                    throw new InvalidOperationException("请选择日期，并按 24 小时制输入时间，例如 19:30。");
                DateTime value = date.Date.Value.Date + t.ToTimeSpan();
                if (TimeZoneInfo.Local.IsInvalidTime(value) || TimeZoneInfo.Local.IsAmbiguousTime(value))
                    throw new InvalidOperationException("该时间处于夏令时切换区间，请调整时间。");
                return new DateTimeOffset(value);
            };
        }
        var from = Picker("开始", start);
        var to = Picker("结束", finish);
        var note = Label("按本地时间填写。跨天时请选择对应的结束日期。",13,.8);
        form.Children.Add(note);
        var actions = Line();
        var save = new Button {Content = remove ? "确认撤销" : "保存记录"};
        var cancel = new Button {Content="取消"};
        cancel.Click += (_,_) => RenderSection();
        save.Click += (_,_) =>
        {
            try
            {
                var a = remove ? new DateTimeOffset(start) : from();
                _playTimeStatsService.SaveManual(CurrentGameBiz,a.ToUnixTimeMilliseconds(),remove ? 0 : to().ToUnixTimeMilliseconds(),row?.Id ?? 0,remove);
                LoadPlayTimeStats();
                SetMonth(MonthOf(a.LocalDateTime.AddHours(-Offset)));
            }
            catch (InvalidOperationException ex) { note.Text=ex.Message; }
            catch (Exception) { note.Text="写入失败，请检查数据目录。"; }
        };
        actions.Children.Add(save);
        actions.Children.Add(cancel);
        form.Children.Add(actions);
        Records.Children.Add(Tile(form));
        PlusMotion.Reveal(form, MotionPreferences.Duration(210, 95), 0, 9);
    }

    private void ShowReport()
    {
        var begin = _month.AddHours(Offset);
        var now = DateTime.Now;
        var end = _month == CurrentMonth ? now : begin.AddMonths(1);
        var previous = begin.AddMonths(-1);
        var today = now.AddHours(-Offset);
        var previousEnd = _month == CurrentMonth && today.Day<=DateTime.DaysInMonth(previous.AddHours(-Offset).Year,previous.AddHours(-Offset).Month)
            ? today.AddMonths(-1).AddHours(Offset) : begin;
        var month = _playTimeStatsService.GetPlayTimeInRange(CurrentGameBiz, begin,end);
        long total = month.Sum(x => x.EndTime-x.StartTime);
        long prior = _playTimeStatsService.GetPlayTimeInRange(CurrentGameBiz,previous,previousEnd).Sum(x=>x.EndTime-x.StartTime);
        var days = _playTimePerDay.Where(x => x.Key.Month==_month.Month && x.Key.Year==_month.Year && x.Value>0).OrderBy(x=>x.Key).ToList();
        int streak = 0, best = 0, last = -2;
        foreach (var d in days)
        {
            streak = d.Key.DayNumber == last + 1 ? streak + 1 : 1;
            last = d.Key.DayNumber;
            best = Math.Max(best,streak);
        }
        var peak = days.MaxBy(x=>x.Value);
        var hours = Hours(month);
        int hour = Array.IndexOf(hours,hours.Max());
        var grid = new Grid { ColumnSpacing=12 };
        void Metric(string label,string value)
        {
            var stack = new StackPanel {Spacing=8};
            stack.Children.Add(Label(label,12,.72));
            stack.Children.Add(Label(value,21));
            var tile = Tile(stack);
            Grid.SetColumn(tile,grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.Children.Add(tile);
            PlusMotion.Reveal(tile, MotionPreferences.Duration(230, 100), 0, 7,
                MotionPreferences.Duration((grid.Children.Count-1)*28,0));
        }
        Metric("累计游玩",Duration(total));
        Metric("较上月同期",prior == 0 ? "—" : $"{(total-prior)*100d/prior:+0.0;-0.0;0}%");
        Metric("活跃天数",$"{days.Count} 天");
        Metric("最长连续",$"{best} 天");
        Records.Children.Add(grid);
        Records.Children.Add(Tile(Label(days.Count==0 ? "本月暂无记录" : $"单日最长    {peak.Key:M/d}   ·   {Duration(peak.Value)}               最常游玩    {hour:00}:00 – {hour+1:00}:00",16)));
        Records.Children.Add(Label("按当地时间分布",14,.8));
        var graph = Line(6);
        for (int i=0;i<24;i++)
        {
            var col = new StackPanel {Width=32,Spacing=6,VerticalAlignment=VerticalAlignment.Bottom};
            var bar = new Border {Height=Math.Max(2,hours[i]*146d/Math.Max(1,hours.Max())),CornerRadius=new CornerRadius(6),Background=(Brush)Application.Current.Resources["AccentFillColorDefaultBrush"],Opacity=hours[i]==0?.2:1};
            ToolTipService.SetToolTip(col,$"{i:00}:00  ·  {Duration(hours[i])}");
            col.Children.Add(bar);
            if (hours[i] > 0) PlusMotion.RiseBar(bar, i);
            col.Children.Add(Label($"{i:00}",11,.75));
            graph.Children.Add(col);
        }
        Records.Children.Add(graph);
    }
}
