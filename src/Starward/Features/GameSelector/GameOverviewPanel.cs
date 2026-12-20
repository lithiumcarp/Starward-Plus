using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Automation;
using Starward.Core;
using Starward.Core.HoYoPlay;
using Starward.Features.GameRecord;
using Starward.Features.GameRecord.DailyNote;
using Starward.Features.Passport;
using Starward.Features.PlayTime;
using Starward.Features.ViewHost;
using Starward.Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using System.ComponentModel;

namespace Starward.Features.GameSelector;

public sealed class GameOverviewPanel : UserControl
{
    private readonly StackPanel _rows = new() { Spacing = 4 };
    private readonly DispatcherQueueTimer _timer;
    private CancellationTokenSource? _request;
    private InstalledGameModel[] _games = [];
    private int _tab;
    private bool _busy;
    private bool _enabled, _reloadPending;
    private DateTimeOffset _lastManual;
    private bool _animateNext;
    private DateTimeOffset _nextRefresh;
    private readonly HashSet<(ServerRegion, long)> _refreshedAccounts = new();
    internal Func<GameBiz, PassportUserInfoModel?> AccountProvider { get; set; } = Account;
    internal Func<GameId, PassportUserInfoModel, bool, CancellationToken, Task<DailyNoteSnapshot>> SnapshotProvider { get; set; }
        = (game, account, force, token) => AppConfig.GetService<DailyNoteCardService>().LoadAsync(game, account, force, token);

    public GameOverviewPanel()
    {
        Content = new ScrollViewer { Content = _rows, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMinutes(1);
        _timer.Tick += async (_, _) => { if (DailyNoteCardService.RefreshMinutes > 0 && DateTimeOffset.Now >= _nextRefresh) await RefreshAsync(false); };
        Loaded += Overview_Loaded;
        Unloaded += Overview_Unloaded;
    }

    private void Overview_Loaded(object sender, RoutedEventArgs e)
    {
        MainWindow.Current.Activated -= Window_Activated;
        MainWindow.Current.Activated += Window_Activated;
        MainView.Current.PropertyChanged -= Account_Changed;
        MainView.Current.PropertyChanged += Account_Changed;
    }

    private void Overview_Unloaded(object sender, RoutedEventArgs e)
    {
        Stop();
        MainWindow.Current.Activated -= Window_Activated;
        MainView.Current.PropertyChanged -= Account_Changed;
    }

    private void Window_Activated(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState == WindowActivationState.Deactivated) { _timer.Stop(); _request?.Cancel(); }
        else if (_enabled && IsLoaded && Visibility == Visibility.Visible) Show(_games, _tab);
    }

    private void Account_Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (_enabled && e.PropertyName == nameof(MainView.CurrentPassportUser)) Show(_games, _tab);
    }

    internal void Show(InstalledGameModel[] games, int tab)
    {
        _animateNext = _tab != tab;
        Stop();
        _games = games;
        _tab = tab;
        if (tab == 0 || Visibility != Visibility.Visible) return;
        _enabled = true;
        _reloadPending = _busy;
        _ = RefreshAsync(false);
        if (tab == 3) _timer.Start();
    }

    internal void Stop()
    {
        _timer.Stop();
        _enabled = false;
        _request?.Cancel();
    }

    private static TextBlock Text(string value, double size = 13) => new()
    {
        Text = value, FontSize = size, TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static PassportUserInfoModel? Account(GameBiz biz)
    {
        var region = biz.IsGlobalServer() ? ServerRegion.HoYoverse : ServerRegion.miHoYo;
        var aid = AppConfig.GetLastPassportUserAid(region);
        return PassportService.GetPassportUserInfos(region).FirstOrDefault(x => x.Aid == aid);
    }

    internal async Task RefreshAsync(bool force)
    {
        if (_busy || !_enabled || _tab == 0 || Visibility != Visibility.Visible) return;
        if (force && DateTimeOffset.Now - _lastManual < TimeSpan.FromSeconds(10)) return;
        if (force) _lastManual = DateTimeOffset.Now;
        _request?.Dispose();
        var request = _request = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        _busy = true;
        _refreshedAccounts.Clear();
        _nextRefresh = DateTimeOffset.Now.AddMinutes(Math.Max(1, DailyNoteCardService.RefreshMinutes));
        try
        {
            _rows.Children.Clear();
            foreach (var game in _games)
            {
                request.Token.ThrowIfCancellationRequested();
                var data = new StackPanel { Spacing = 6, MinWidth = 360 };
                var row = new Grid { ColumnSpacing = 24, Padding = new Thickness(0, 10, 0, 10), MinWidth = 620 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                var identity = new Grid { ColumnSpacing = 12 };
                identity.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                identity.ColumnDefinitions.Add(new ColumnDefinition());
                identity.Children.Add(new Controls.CachedImage { Source = game.GameIcon, Width = 40, Height = 40, CornerRadius = new CornerRadius(8) });
                var name = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
                name.Children.Add(Text(game.GameName, 15));
                name.Children.Add(Text(game.LauncherName, 11));
                Grid.SetColumn(name, 1);
                identity.Children.Add(name);
                row.Children.Add(identity);
                Grid.SetColumn(data, 1);
                row.Children.Add(data);
                _rows.Children.Add(new Border { Child = row, BorderBrush = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(28, 255, 255, 255)), BorderThickness = new Thickness(0, 0, 0, 1) });
                if (_animateNext)
                {
                    _animateNext = false;
                    PlusMotion.Reveal(_rows, MotionPreferences.Duration(160, 80), 0, 4);
                }
                try
                {
                    if (_tab == 1) await ShowTimeAsync(game, data, request.Token);
                    else await ShowRoleAsync(game, data, force, request.Token);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    data.Children.Add(Text(ex is InvalidOperationException ? ex.Message : "暂时无法读取，点击刷新重试", 12));
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            _busy = false;
            if (_reloadPending && _enabled && IsLoaded && Visibility == Visibility.Visible && _tab != 0)
            {
                _reloadPending = false;
                DispatcherQueue.TryEnqueue(() => _ = RefreshAsync(false));
            }
        }
    }

    private async Task ShowTimeAsync(InstalledGameModel game, StackPanel target, CancellationToken token)
    {
        var biz = game.GameId.GameBiz;
        var service = AppConfig.GetService<PlayTimeStatsService>();
        var now = DateTimeOffset.Now;
        var today = TodayStart(now);
        var start = today.AddDays(-6);
        var sessions = await Task.Run(() => service.GetPlayTimeInRange(biz, DateTimeOffset.UnixEpoch, now), token);
        token.ThrowIfCancellationRequested();
        double total = sessions.Sum(x => (double)(x.EndTime - x.StartTime));
        double week = sessions.Sum(x => Math.Max(0, x.EndTime - Math.Max(x.StartTime, start.ToUnixTimeMilliseconds())));
        double todayMs = sessions.Sum(x => Math.Max(0, x.EndTime - Math.Max(x.StartTime, today.ToUnixTimeMilliseconds())));
        var primary = new StackPanel { Spacing = 3 };
        primary.Children.Add(Text("今日游玩", 11));
        var todayValue = Text(PlayTimeButton.TimeSpanToString(TimeSpan.FromMilliseconds(todayMs)), 22);
        todayValue.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        ToolTipService.SetToolTip(todayValue, $"今日从 {today.LocalDateTime:g} 开始，与时长统计的每日起点一致");
        primary.Children.Add(todayValue);
        var summary = new StackPanel { Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        summary.Children.Add(Text($"累计 {PlayTimeButton.TimeSpanToString(TimeSpan.FromMilliseconds(total))}    近 7 天 {PlayTimeButton.TimeSpanToString(TimeSpan.FromMilliseconds(week))}", 12));
        var bars = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, Height = 16, VerticalAlignment = VerticalAlignment.Center };
        double[] daily = Enumerable.Range(0, 7).Select(day =>
        {
            long a = start.AddDays(day).ToUnixTimeMilliseconds(), b = start.AddDays(day + 1).ToUnixTimeMilliseconds();
            return sessions.Sum(s => (double)Math.Max(0, Math.Min(b, s.EndTime) - Math.Max(a, s.StartTime)));
        }).ToArray();
        for (int day = 0; day < 7; day++)
        {
            var bar = new Border { Width = 10, Height = Math.Max(2, daily[day] / Math.Max(1, daily.Max()) * 16), Opacity = daily[day] > 0 ? 1 : .25, Background = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"], VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(2) };
            ToolTipService.SetToolTip(bar, $"{start.AddDays(day):M/d}  {PlayTimeButton.TimeSpanToString(TimeSpan.FromMilliseconds(daily[day]))}");
            bars.Children.Add(bar);
        }
        var last = sessions.LastOrDefault();
        var history = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        history.Children.Add(bars);
        var lastText = Text(last is null ? "暂无游玩记录" : $"上次 {DateTimeOffset.FromUnixTimeMilliseconds(last.EndTime).LocalDateTime:M/d HH:mm}", 10);
        lastText.Opacity = .7;
        history.Children.Add(lastText);
        summary.Children.Add(history);
        var values = new Grid { ColumnSpacing = 22 };
        values.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        values.ColumnDefinitions.Add(new ColumnDefinition());
        values.Children.Add(primary);
        Grid.SetColumn(summary, 1);
        values.Children.Add(summary);
        var button = new Button { Content = "查看时长统计", Padding = new Thickness(10, 5, 10, 5), FontSize = 12 };
        button.Click += async (_, _) =>
        {
            await new PlayTimeStatsDialog { CurrentGameBiz = biz, XamlRoot = XamlRoot }.ShowWithMotionAsync(biz);
            if (_enabled && _tab == 1) await RefreshAsync(false);
        };
        target.Children.Add(WithAction(values, button));
    }

    internal static DateTimeOffset TodayStart(DateTimeOffset now)
    {
        int hour = AppConfig.PlayTimeDayStartHour;
        if (hour is < -23 or > 23) hour = 0;
        return new DateTimeOffset(now.LocalDateTime.AddHours(-hour).Date.AddHours(hour));
    }

    private static Grid WithAction(FrameworkElement content, Button action)
    {
        var line = new Grid { ColumnSpacing = 16 };
        line.ColumnDefinitions.Add(new ColumnDefinition());
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.Children.Add(content);
        Grid.SetColumn(action, 1);
        action.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(action);
        return line;
    }

    private async Task ShowRoleAsync(InstalledGameModel game, StackPanel target, bool force, CancellationToken token)
    {
        var biz = DailyNoteCardService.Normalize(game.GameId.GameBiz);
        var account = AccountProvider(biz);
        if (account is null || account.ErrorType != PassportErrorType.Success)
        {
            var login = new Button { Content = "登录通行证" };
            login.Click += async (_, _) => { await MainView.Current.LoginPassportAsync(biz.IsGlobalServer() ? ServerRegion.HoYoverse : ServerRegion.miHoYo); await RefreshAsync(false); };
            target.Children.Add(login);
            return;
        }
        if (force && _tab == 2 && _refreshedAccounts.Add((account.Region, account.Aid)))
            await AppConfig.GetService<GameRecordRoleService>().UpdateGameRolesByPassportAsync(account, token);
        token.ThrowIfCancellationRequested();
        var roles = GameRecordRoleService.GetGameRoles(biz).Where(x => x.Aid == account.Aid).ToList();
        var role = DailyNoteCardService.SelectRole(roles, biz, account.Aid, AppConfig.GetValue("", DailyNoteCardService.Preference(biz, account.Aid)));
        if (_tab == 2)
        {
            if (role is null) { target.Children.Add(Text("暂无已绑定角色，点击刷新同步角色信息")); return; }
            var choices = new ComboBox { MaxWidth = 400, HorizontalAlignment = HorizontalAlignment.Left, ItemsSource = roles.Select(x => $"{x.Nickname}   Lv.{x.Level}   {x.RegionName}").ToList(), SelectedIndex = roles.IndexOf(role), FontSize = 13 };
            AutomationProperties.SetName(choices, game.GameName + "角色");
            var uidText = Text($"UID {role.Uid}", 12);
            var copyText = Text("复制", 11);
            copyText.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
            var copyContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            copyContent.Children.Add(uidText);
            copyContent.Children.Add(copyText);
            var uid = new Button { Content = copyContent, Padding = new Thickness(8, 5, 8, 5), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0) };
            AutomationProperties.SetName(uid, "复制角色 UID");
            choices.SelectionChanged += (_, _) =>
            {
                if (choices.SelectedIndex < 0) return;
                var selectedRole = roles[choices.SelectedIndex];
                if (!AppConfig.TrySetValue(selectedRole.Uid.ToString(), DailyNoteCardService.Preference(biz, account.Aid)))
                {
                    choices.SelectedIndex = roles.IndexOf(role);
                    return;
                }
                ReminderCenter.Forget(biz.Value);
                role = selectedRole;
                uidText.Text = $"UID {role.Uid}";
                copyText.Text = "复制";
            };
            uid.Click += (_, _) => { var copy = new DataPackage(); copy.SetText(role.Uid.ToString()); Clipboard.SetContent(copy); copyText.Text = "已复制"; };
            target.Children.Add(WithAction(choices, uid));
            return;
        }
        var service = AppConfig.GetService<DailyNoteCardService>();
        var snapshot = service.Peek(game.GameId, account);
        if (force || DailyNoteCardService.RefreshMinutes > 0)
            snapshot = await SnapshotProvider(game.GameId, account, force, token);
        token.ThrowIfCancellationRequested();
        if (snapshot is null) { target.Children.Add(Text("暂无便笺缓存，点击刷新获取数据")); return; }
        var due = snapshot.Updated.AddMinutes(Math.Max(1, DailyNoteCardService.RefreshMinutes));
        if (due > DateTimeOffset.Now && due < _nextRefresh) _nextRefresh = due;
        var fields = NoteFields.ForGame(biz.Game);
        var selected = NoteFields.Selected(fields, AppConfig.GetValue("", "DailyNoteHomeItems", biz.Game));
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24 };
        foreach (var field in selected)
        {
            var metric = new StackPanel { Spacing = 6, MinWidth = 100 };
            metric.Children.Add(Text(field.Label, 11));
            var item = ReminderCenter.CanEstimate(snapshot) ? snapshot.Estimate(field.Key,DateTimeOffset.Now) : snapshot.Get(field.Key);
            var value = Text(item?.DisplayValue ?? "—", 20);
            value.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            metric.Children.Add(value);
            line.Children.Add(metric);
        }
        var details = new StackPanel { Spacing = 12, Width = 250 };
        foreach (var field in fields) details.Children.Add(Text($"{field.Label}    {snapshot.Get(field.Key)?.DisplayValue ?? "—"}"));
        target.Children.Add(WithAction(line, new Button { Content = "查看完整数据", FontSize = 12, Padding = new Thickness(10, 5, 10, 5), Flyout = new Flyout { Content = details } }));
        var context = Text($"{snapshot.Role.Nickname}  ·  {snapshot.Role.RegionName}  ·  更新于 {snapshot.Updated.LocalDateTime:g}", 11);
        context.Opacity = .7;
        target.Children.Add(context);
    }
}
