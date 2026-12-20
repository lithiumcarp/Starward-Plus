using CommunityToolkit.Mvvm.Messaging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Starward.Core;
using Starward.Core.GameRecord;
using Starward.Core.HoYoPlay;
using Starward.Features.Passport;
using Starward.Features.ViewHost;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Starward.Features.GameRecord.DailyNote;

public sealed partial class DailyNoteCard : UserControl
{
    private readonly DispatcherTimer _local = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly DispatcherQueueTimer _timer;
    private CancellationTokenSource? _request;
    private long _generation;
    private DateTimeOffset _nextRefresh;
    private int _refreshMinutes;
    private DateTimeOffset _lastManual;
    private DailyNoteSnapshot? _snapshot;
    private PassportUserInfoModel? _passport;
    private bool _active = true, _selecting, _busy, _needsLogin;
    private readonly List<TextBlock> _metricValues = new(3);
    private const string HomeItemsPreference = "DailyNoteHomeItems";
    private static readonly SolidColorBrush SecondaryText = new(Microsoft.UI.ColorHelper.FromArgb(255, 224, 213, 193));
    private static readonly SolidColorBrush PrimaryText = new(Microsoft.UI.ColorHelper.FromArgb(255, 255, 247, 231));
    private static readonly SolidColorBrush DividerBrush = new(Microsoft.UI.ColorHelper.FromArgb(48, 255, 255, 255));
    private IReadOnlyList<NoteField> Fields => NoteFields.ForGame(CurrentGameId?.GameBiz.Game);
    private NoteField[] SelectedFields => NoteFields.Selected(Fields, AppConfig.GetValue("", HomeItemsPreference, CurrentGameId?.GameBiz.Game ?? ""));

    // Native verification can substitute only the data boundary.
    internal Func<GameId, PassportUserInfoModel, bool, CancellationToken, Task<DailyNoteSnapshot>> LoadAsync { get; set; }
    internal Func<PassportUserInfoModel?> Account { get; set; }
    internal bool IsPolling => _timer.IsRunning;
    internal string? DisplayedValue => _metricValues.FirstOrDefault()?.Text;

    public DailyNoteCard()
    {
        InitializeComponent();
        _local.Tick += (_,_) => UpdateEstimate();
        Account = ResolveAccount;
        LoadAsync = AppConfig.GetService<DailyNoteCardService>().LoadAsync;
        _refreshMinutes = DailyNoteCardService.RefreshMinutes;
        _timer = DispatcherQueue.CreateTimer();
        _timer.IsRepeating = false;
        _timer.Tick += (_, _) => RefreshWhenDue();
    }

    public GameId? CurrentGameId
    {
        get;
        set { if (Equals(field, value)) return; field = value; if (IsLoaded) ResetContext(); }
    }

    private PassportUserInfoModel? ResolveAccount()
    {
        var current = MainView.Current.CurrentPassportUser;
        if (CurrentGameId?.GameBiz.IsBilibili() == true && current is null)
            return PassportService.GetPassportUserInfos(ServerRegion.miHoYo).FirstOrDefault(x => x.Aid == AppConfig.GetLastPassportUserAid(ServerRegion.miHoYo));
        return current;
    }

    private void Card_Loaded(object sender, RoutedEventArgs e)
    {
        MainView.Current.PropertyChanged += AccountChanged;
        MainWindow.Current.Activated += Window_Activated;
        WeakReferenceMessenger.Default.Register<MainWindowStateChangedMessage>(this, (_, message) =>
        {
            if (message.Hide || message.SessionLock) SetActive(false);
            else if (message.Activate) SetActive(true);
        });
        ResetContext();
    }

    private void Card_Unloaded(object sender, RoutedEventArgs e)
    {
        _local.Stop();
        MainView.Current.PropertyChanged -= AccountChanged;
        MainWindow.Current.Activated -= Window_Activated;
        if (_passport is not null) _passport.PropertyChanged -= PassportChanged;
        _passport = null;
        WeakReferenceMessenger.Default.UnregisterAll(this);
        _timer.Stop();
        CancelRequest();
        _snapshot = null;
        DetailFlyout.Hide();
        RefreshSettings.Hide();
    }

    private void AccountChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainView.CurrentPassportUser)) ResetContext();
    }
    private void PassportChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PassportUserInfoModel.ErrorType)) ResetContext();
    }
    private void Window_Activated(object sender, WindowActivatedEventArgs args) => SetActive(args.WindowActivationState != WindowActivationState.Deactivated);
    internal void SetActive(bool active)
    {
        _active = active;
        if (!active) { _local.Stop(); _timer.Stop(); CancelRequest(); DetailFlyout.Hide(); }
        else { UpdateEstimate(); RefreshWhenDue(); }
    }

    private bool CanRefresh => IsLoaded && _active && Visibility == Visibility.Visible
        && CurrentGameId is not null && _passport?.ErrorType == PassportErrorType.Success;

    private void RefreshWhenDue()
    {
        _timer.Stop();
        if (!CanRefresh || _refreshMinutes == 0 || _needsLogin || _busy) return;
        var remaining = _nextRefresh - DateTimeOffset.Now;
        if (remaining <= TimeSpan.Zero)
        {
            _ = RefreshAsync(false);
            return;
        }
        _timer.Interval = remaining;
        _timer.Start();
    }

    private bool _loadingAlert;
    private void Alerts_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loadingAlert || CurrentGameId is not { } id || !RefreshSettings.IsOpen) return;
        string game = id.GameBiz.Game;
        var original = ReminderOptions.Read(game);
        if (!(original with { Enabled = EnableAlerts.IsOn }).Save(game))
        {
            _loadingAlert = true;
            EnableAlerts.IsOn = original.Enabled;
            _loadingAlert = false;
            AlertError.Text = "提醒开关未保存，请检查数据目录。";
            AlertError.Visibility = Visibility.Visible;
        }
        else AlertError.Visibility = Visibility.Collapsed;
    }

    private void OpenAlerts_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentGameId is not { } id) return;
        RefreshSettings.Hide();
        MainView.Current.NavigateTo(typeof(Setting.SettingPage), new Setting.ReminderTarget(id.GameBiz.Game));
    }

    private void RefreshSettings_Opening(object sender, object e)
    {
        var game = CurrentGameId?.GameBiz.Game ?? "";
        var opt=ReminderOptions.Read(game);
        Alerts.Visibility=game==GameBiz.hyg ? Visibility.Collapsed : Visibility.Visible;
        _loadingAlert = true;
        EnableAlerts.IsOn = opt.Enabled;
        _loadingAlert = false;
        AlertError.Visibility=Visibility.Collapsed;
        var selected = SelectedFields;
        SelectionMessage.Visibility = Visibility.Collapsed;
        MetricChoices.Children.Clear();
        MetricChoices.RowDefinitions.Clear();
        foreach (var field in Fields)
        {
            var choice = new CheckBox
            {
                Content = field.Label, Tag = field.Key, IsChecked = selected.Contains(field),
                Foreground = PrimaryText, MinHeight = 26, FontSize = 12,
            };
            int index = MetricChoices.Children.Count;
            if (index % 2 == 0)
                MetricChoices.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(choice, index % 2);
            Grid.SetRow(choice, index / 2);
            MetricChoices.Children.Add(choice);
        }
        AutomaticRefresh.IsChecked = _refreshMinutes != 0;
        RefreshMinutes.Value = _refreshMinutes == 0 ? DailyNoteCardService.DefaultRefreshMinutes : _refreshMinutes;
        RefreshMinutes.IsEnabled = _refreshMinutes != 0;
    }

    private void AutomaticRefresh_Changed(object sender, RoutedEventArgs e)
    {
        if (RefreshMinutes is not null) RefreshMinutes.IsEnabled = AutomaticRefresh.IsChecked == true;
    }

    private void SaveRefreshSettings_Click(object sender, RoutedEventArgs e)
    {
        var keys = MetricChoices.Children.OfType<CheckBox>().Where(x => x.IsChecked == true).Select(x => (string)x.Tag).ToArray();
        if (!SetHomeItems(keys))
        {
            SelectionMessage.Text = keys.Length is < 1 or > 3 ? "请选择 1–3 个项目" : "设置未保存，请检查数据目录后重试";
            SelectionMessage.Visibility = Visibility.Visible;
            return;
        }
        double minutes = RefreshMinutes.Value;
        if (double.IsNaN(minutes)) minutes = DailyNoteCardService.DefaultRefreshMinutes;
        int interval = AutomaticRefresh.IsChecked == true ? (int)Math.Clamp(Math.Round(minutes), 5, 1440) : 0;
        if (interval != _refreshMinutes) SetRefreshMinutes(interval);
        if (interval != _refreshMinutes)
        {
            SelectionMessage.Text = "刷新频率尚未保存，请重试";
            SelectionMessage.Visibility = Visibility.Visible;
            return;
        }
        RefreshSettings.Hide();
    }

    internal bool SetHomeItems(string[] keys)
    {
        if (keys.Length is < 1 or > 3 || keys.Distinct().Count() != keys.Length ||
            CurrentGameId?.GameBiz.Game is not { } game || keys.Any(key => !Fields.Any(field => field.Key == key))) return false;
        if (!AppConfig.TrySetValue(string.Join(",", keys), HomeItemsPreference, game)) return false;
        UpdateHomeItems();
        return true;
    }

    internal void SetRefreshMinutes(int minutes)
    {
        DailyNoteCardService.RefreshMinutes = minutes;
        _refreshMinutes = DailyNoteCardService.RefreshMinutes;
        if (_refreshMinutes != minutes) return;
        _timer.Stop();
        CancelRequest();
        _nextRefresh = DateTimeOffset.Now.AddMinutes(minutes);
        if (_snapshot is null && CanRefresh)
            ShowNotice(minutes == 0 ? "仅手动刷新，点击刷新图标获取数据" : "等待下次自动刷新，也可手动刷新", false);
        UpdateTimestamp();
        RefreshWhenDue();
    }
    private void CancelRequest()
    {
        _generation++;
        _request?.Cancel();
        _request?.Dispose();
        _request = null;
        _busy = false;
        RefreshButton.IsEnabled = true;
    }
    private void ResetContext()
    {
        CancelRequest();
        _timer.Stop();
        DetailFlyout.Hide();
        RefreshSettings.Hide();
        _local.Stop();
        _snapshot = null;
        _lastManual = DateTimeOffset.MinValue;
        RoleText.Text = "";
        RoleMetaText.Text = "";
        DetailRows.Children.Clear();
        DetailText.Text = "";
        DetailText.Visibility = Visibility.Collapsed;
        Roles.ItemsSource = null;
        if (_passport is not null) _passport.PropertyChanged -= PassportChanged;
        _passport = Account();
        _needsLogin = _passport is null || _passport.ErrorType != PassportErrorType.Success;
        ReLoginButton.Visibility = Visibility.Collapsed;
        if (_passport is not null) _passport.PropertyChanged += PassportChanged;
        bool supported = CurrentGameId?.GameBiz.Game is GameBiz.hk4e or GameBiz.hkrpg or GameBiz.nap or GameBiz.bh3 or GameBiz.hyg;
        Visibility = supported ? Visibility.Visible : Visibility.Collapsed;
        if (!supported) return;
        SetPalette();
        UpdateHomeItems();
        _refreshMinutes = DailyNoteCardService.RefreshMinutes;
        bool planet = CurrentGameId!.GameBiz.Game == GameBiz.hyg;
        Heading.Text = planet ? "星球名片" : "实时便笺";
        DetailsButton.IsEnabled = false;
        Metrics.Visibility = Visibility.Collapsed;
        if (_passport is null || _passport.ErrorType != PassportErrorType.Success)
        {
            ShowNotice("登录后查看当前角色的游戏数据", true);
            UpdatedText.Text = "";
            return;
        }
        UpdatedText.Text = _refreshMinutes == 0 ? "仅手动刷新" : "待同步";
        ShowNotice(_refreshMinutes == 0 ? "点击刷新图标获取数据" : "正在同步角色…", false);
        _nextRefresh = DateTimeOffset.MinValue;
        RefreshWhenDue();
    }

    internal async Task RefreshAsync(bool force)
    {
        if (_busy || !CanRefresh || (!force && (_refreshMinutes == 0 || _needsLogin || DateTimeOffset.Now < _nextRefresh))) return;
        if (force && DateTimeOffset.Now - _lastManual < TimeSpan.FromSeconds(10)) return;
        if (force) _lastManual = DateTimeOffset.Now;
        _busy = true;
        RefreshButton.IsEnabled = false;
        var game = CurrentGameId!;
        var passport = _passport!;
        _nextRefresh = DateTimeOffset.Now.AddMinutes(_refreshMinutes);
        long generation = ++_generation;
        _request?.Dispose();
        var request = _request = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        bool Current() => generation == _generation && IsLoaded && _active && Equals(CurrentGameId, game) && Account() is { } current && current.Aid == passport.Aid && current.Region == passport.Region;
        try
        {
            // Coalesce rapid navigation before touching the database or network.
            await Task.Delay(180, request.Token);
            var snapshot = await LoadAsync(game, passport, force, request.Token);
            if (!Current()) return;
            if (snapshot.Role.Aid != passport.Aid)
                throw new InvalidOperationException("角色归属已变化，请重新选择角色");
            ShowSnapshot(snapshot);
        }
        catch (OperationCanceledException)
        {
            if (Current()) ShowFailure("同步超时，稍后重试");
        }
        catch (Exception ex)
        {
            if (!Current()) return;
            _needsLogin = ex is miHoYoApiException expired && expired.ReturnCode is -100 or 10001;
            string message = ex switch
            {
                miHoYoApiException api when api.ReturnCode is -100 or 10001 => "登录已失效，请重新登录",
                miHoYoApiException api when api.ReturnCode == 10041 => "新设备验证中，请稍后重试",
                miHoYoApiException api => $"便笺暂不可用（{api.ReturnCode}），可前往战绩确认授权",
                InvalidOperationException invalid => invalid.Message,
                _ => "暂时无法同步，请检查网络",
            };
            if (_needsLogin) ReminderCenter.Forget(DailyNoteCardService.Normalize(game.GameBiz).Value);
            ShowFailure(message);
            if (ex is miHoYoApiException { ReturnCode: 10041 })
                _nextRefresh = DateTimeOffset.Now.AddMinutes(Math.Max(_refreshMinutes, 60));
        }
        finally
        {
            if (generation == _generation)
            {
                _busy = false;
                RefreshButton.IsEnabled = true;
                request.Dispose();
                _request = null;
                RefreshWhenDue();
            }
        }
    }

    internal void ShowSnapshot(DailyNoteSnapshot snapshot)
    {
        _snapshot = snapshot;
        if (_active && snapshot.Full != null) _local.Start();
        _needsLogin = false;
        ReLoginButton.Visibility = Visibility.Collapsed;
        ToolTipService.SetToolTip(UpdatedText, null);
        Metrics.Visibility = Visibility.Visible;
        Notice.Visibility = Visibility.Collapsed;
        DetailsButton.IsEnabled = true;
        UpdateHomeItems();
        RoleText.Text = snapshot.Role.Nickname;
        RoleMetaText.Text = $"{snapshot.Role.RegionName} · UID {snapshot.Role.Uid}";
        DetailText.Visibility = Visibility.Collapsed;
        if (DetailFlyout.IsOpen) RenderDetailRows(snapshot);
        UpdateTimestamp();
    }

    private void UpdateEstimate()
    {
        if (_snapshot?.Full == null || !_active || !IsLoaded || _needsLogin) { _local.Stop(); return; }
        UpdateHomeItems();
        if(DetailFlyout.IsOpen) RenderDetailRows(_snapshot);
        if (!ReminderCenter.CanEstimate(_snapshot) || DateTimeOffset.Now-_snapshot.Updated>TimeSpan.FromDays(1))
            _local.Stop();
        else _local.Start();
    }

    private static NoteMetric? Metric(DailyNoteSnapshot snapshot,string key) =>
        ReminderCenter.CanEstimate(snapshot) ? snapshot.Estimate(key,DateTimeOffset.Now) : snapshot.Get(key);

    private void UpdateHomeItems()
    {
        var selected = SelectedFields;
        Width = selected.Length switch { 1 => 198, 3 => 302, _ => 228 };
        _metricValues.Clear();
        Metrics.Children.Clear();
        Metrics.ColumnDefinitions.Clear();
        if (_snapshot is null) return;

        for (int index = 0; index < selected.Length; index++)
        {
            var field = selected[index];
            var metric = Metric(_snapshot,field.Key);
            var column = new StackPanel { Spacing = 4 };
            column.Children.Add(new TextBlock
            {
                Text = field.Label, FontSize = 11, Foreground = SecondaryText, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var valueLine = new Grid { ColumnSpacing = 4, Height = 26 };
            valueLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            valueLine.ColumnDefinitions.Add(new ColumnDefinition());
            bool numeric = metric?.Progress is not null || !string.IsNullOrEmpty(metric?.Limit);
            var value = new TextBlock
            {
                Text = metric?.Value ?? "—",
                FontSize = numeric ? (selected.Length == 3 ? 19 : 23) : 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextLineBounds = TextLineBounds.Tight,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = index == 0 ? Heading.Foreground : PrimaryText,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            if (numeric)
            {
                var limit = new TextBlock
                {
                    Text = metric!.Limit, FontSize = 10, Foreground = SecondaryText,
                    VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                };
                Grid.SetColumn(limit, 1);
                valueLine.Children.Add(limit);
            }
            else Grid.SetColumnSpan(value, 2);
            valueLine.Children.Add(value);
            column.Children.Add(valueLine);
            if (metric?.Progress is double progress)
            {
                column.Children.Add(new ProgressBar
                {
                    Height = 3, MinHeight = 3, Maximum = 100, Value = progress,
                    Foreground = index == 0 ? Heading.Foreground : SecondaryText, Background = DividerBrush,
                });
            }
            ToolTipService.SetToolTip(column, $"{field.Label}  {metric?.DisplayValue ?? "—"}");
            var divider = new Border
            {
                Child = column, Padding = new Thickness(index == 0 ? 0 : 7, 0, 0, 0),
                BorderThickness = new Thickness(index == 0 ? 0 : 1, 0, 0, 0), BorderBrush = DividerBrush,
            };
            Grid.SetColumn(divider, index);
            Metrics.ColumnDefinitions.Add(new ColumnDefinition());
            Metrics.Children.Add(divider);
            _metricValues.Add(value);
        }
    }

    private void RenderDetailRows(DailyNoteSnapshot snapshot)
    {
        DetailRows.Children.Clear();
        var selected = SelectedFields;
        foreach (var field in Fields.Where(field => !selected.Contains(field)))
        {
            var row = new Grid { ColumnSpacing = 16, Padding = new Thickness(0, 10, 0, 10) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new TextBlock
            {
                Text = field.Label, FontSize = 12, Foreground = SecondaryText,
                TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            });
            var value = new TextBlock
            {
                Text = Metric(snapshot,field.Key)?.DisplayValue ?? "暂不可用", FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = PrimaryText,
                TextAlignment = TextAlignment.Right, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(value, 1);
            row.Children.Add(value);
            DetailRows.Children.Add(new Border
            {
                Child = row, BorderThickness = new Thickness(0, 0, 0, 1),
                BorderBrush = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(25, 255, 255, 255)),
            });
        }
    }
    private void UpdateTimestamp()
    {
        if (_snapshot is null)
        {
            if (_refreshMinutes == 0) UpdatedText.Text = "仅手动刷新";
            return;
        }
        UpdatedText.Text = _snapshot.Updated.LocalDateTime.Date == DateTime.Today
            ? _snapshot.Updated.ToString("HH:mm")
            : _snapshot.Updated.ToString("M/d HH:mm");
        ToolTipService.SetToolTip(UpdatedText, $"更新于 {_snapshot.Updated:yyyy-MM-dd HH:mm}");
    }
    private void ShowNotice(string message, bool login)
    {
        Notice.Visibility = Visibility.Visible;
        NoticeText.Text = message;
        LoginButton.Visibility = login ? Visibility.Visible : Visibility.Collapsed;
    }
    private void ShowFailure(string message)
    {
        UpdateTimestamp();
        if (_snapshot is null) UpdatedText.Text = "待同步";
        if (_snapshot is null)
        {
            ShowNotice(message, true);
            LoginButton.Content = _needsLogin ? "重新登录通行证" : "打开游戏战绩";
        }
        else
        {
            ToolTipService.SetToolTip(UpdatedText, message + "\n" + UpdatedText.Text);
            UpdatedText.Text = "更新失败";
            DetailText.Text = message;
            DetailText.Visibility = Visibility.Visible;
            ReLoginButton.Visibility = _needsLogin ? Visibility.Visible : Visibility.Collapsed;
        }
        DetailsButton.IsEnabled = true;
    }
    private void SetPalette()
    {
        var (accent, background) = CurrentGameId?.GameBiz.Game switch
        {
            GameBiz.hkrpg => (Microsoft.UI.ColorHelper.FromArgb(255, 200, 213, 255), Microsoft.UI.ColorHelper.FromArgb(236, 28, 31, 54)),
            GameBiz.nap => (Microsoft.UI.ColorHelper.FromArgb(255, 216, 243, 150), Microsoft.UI.ColorHelper.FromArgb(236, 37, 43, 26)),
            GameBiz.bh3 => (Microsoft.UI.ColorHelper.FromArgb(255, 246, 191, 209), Microsoft.UI.ColorHelper.FromArgb(236, 50, 28, 43)),
            GameBiz.hyg => (Microsoft.UI.ColorHelper.FromArgb(255, 191, 232, 213), Microsoft.UI.ColorHelper.FromArgb(236, 23, 44, 37)),
            _ => (Microsoft.UI.ColorHelper.FromArgb(255, 247, 218, 157), Microsoft.UI.ColorHelper.FromArgb(236, 43, 35, 22)),
        };
        Heading.Foreground = new SolidColorBrush(accent);
        var acrylic = (AcrylicBrush)Resources["NoteAcrylic"];
        acrylic.TintColor = Microsoft.UI.ColorHelper.FromArgb(255, background.R, background.G, background.B);
        acrylic.FallbackColor = acrylic.TintColor;
    }
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync(true);
    private async void Login_Click(object sender, RoutedEventArgs e)
    {
        if (_needsLogin || _passport is null || _passport.ErrorType != PassportErrorType.Success)
        {
            await MainView.Current.LoginPassportAsync(CurrentGameId?.GameBiz.IsGlobalServer() == true ? ServerRegion.HoYoverse : ServerRegion.miHoYo);
            if (IsLoaded) ResetContext();
        }
        else Records_Click(sender, e);
    }
    private void Records_Click(object sender, RoutedEventArgs e)
    {
        DetailFlyout.Hide();
        if (_snapshot is not null && CurrentGameId is not null)
            AppConfig.SetLastSelectGameRecordRole(DailyNoteCardService.Normalize(CurrentGameId.GameBiz), _snapshot.Role.Uid);
        var recordGame = CurrentGameId is null ? null : new GameId(CurrentGameId.Id, DailyNoteCardService.Normalize(CurrentGameId.GameBiz));
        MainView.Current.NavigateTo(typeof(GameRecordPage), recordGame);
    }
    private void DetailFlyout_Opening(object sender, object e)
    {
        Starward.Helpers.GameTypography.Apply((FrameworkElement)DetailFlyout.Content, CurrentGameId?.GameBiz.Value);
        _selecting = true;
        try
        {
            if (_passport is null || CurrentGameId is null) return;
            GameBiz biz = DailyNoteCardService.Normalize(CurrentGameId.GameBiz);
            var roles = GameRecordRoleService.GetGameRoles(biz).Where(x => x.Aid == _passport.Aid).ToList();
            Roles.ItemsSource = roles;

            Roles.SelectedItem = roles.FirstOrDefault(x => x.Uid == _snapshot?.Role.Uid && x.Region == _snapshot.Role.Region);
            Roles.Visibility = roles.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (_snapshot is null) { RoleText.Text = "当前账号"; DetailText.Text = NoticeText.Text; DetailText.Visibility = Visibility.Visible; }
            else RenderDetailRows(_snapshot);
        }
        finally { _selecting = false; }
    }
    private void Roles_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_selecting || CurrentGameId is null || _passport is null || Roles.SelectedItem is not GameRecordRole role) return;
        ReminderCenter.Forget(DailyNoteCardService.Normalize(CurrentGameId.GameBiz).Value);
        AppConfig.SetValue(role.Uid.ToString(), DailyNoteCardService.Preference(DailyNoteCardService.Normalize(CurrentGameId.GameBiz), _passport.Aid));
        ResetContext();
    }
}
