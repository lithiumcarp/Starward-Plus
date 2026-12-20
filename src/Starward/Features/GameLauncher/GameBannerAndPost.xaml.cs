using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Starward.Core.HoYoPlay;
using Starward.Features.ViewHost;
using Starward.GameInstall;
using Starward.Helpers;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Threading;
using Vanara.PInvoke;
using Windows.System;


namespace Starward.Features.GameLauncher;

[INotifyPropertyChanged]
public sealed partial class GameBannerAndPost : UserControl
{


    private Microsoft.UI.Dispatching.DispatcherQueueTimer _bannerTimer;


    private readonly ILogger<GameBannerAndPost> _logger = AppConfig.GetLogger<GameBannerAndPost>();


    private readonly HoYoPlayService _hoYoPlayService = AppConfig.GetService<HoYoPlayService>();


    private readonly GameNoticeService _gameNoticeService = AppConfig.GetService<GameNoticeService>();
    private readonly Func<GameId, CancellationToken, Task<GameContent?>> _fetchContent;
    private readonly Func<GameId, CancellationToken, Task<GameContent?>> _refreshContent;


    private int _loadVersion;
    private CancellationTokenSource? _contentCancellation;
    private bool _suspended;
    private bool _pointerOverBanner;
    public bool IsContentLoading { get; set { if (SetProperty(ref field, value)) OnPropertyChanged(nameof(AnimateLoading)); } }
    public bool AnimateLoading => IsContentLoading && MotionPreferences.Enabled;
    private void MotionChanged(object? sender, EventArgs e) => OnPropertyChanged(nameof(AnimateLoading));
    public bool ShowLoadFailure { get; set => SetProperty(ref field, value); }
    public string? LoadStatusText { get; set => SetProperty(ref field, value); }
    public string LoadingAccessibilityText => Lang.ResourceManager.GetString("PlusNews_Loading", Lang.Culture) ?? "Loading news";

    public GameId CurrentGameId { get; set; }



    public GameBannerAndPost() : this(null) { }

    internal GameBannerAndPost(Func<GameId, CancellationToken, Task<GameContent?>>? fetchContent)
    {
        _fetchContent = fetchContent ?? _hoYoPlayService.GetGameContentAsync;
        _refreshContent = fetchContent ?? _hoYoPlayService.RefreshGameContentAsync;
        this.InitializeComponent();
        this.Loaded += GameBannerAndPost_Loaded;
        this.Unloaded += GameBannerAndPost_Unloaded;
        _bannerTimer = DispatcherQueue.CreateTimer();
        _bannerTimer.Interval = TimeSpan.FromSeconds(5);
        _bannerTimer.IsRepeating = true;
    }






    private async void GameBannerAndPost_Loaded(object sender, RoutedEventArgs e)
    {
        ++_loadVersion;
        MotionPreferences.Changed -= MotionChanged;
        MotionPreferences.Changed += MotionChanged;
        _contentCancellation?.Cancel();
        _contentCancellation?.Dispose();
        _contentCancellation = null;
        Opacity = AppConfig.EnableBannerAndPost ? 1 : 0;
        IsHitTestVisible = AppConfig.EnableBannerAndPost;
        _pointerOverBanner = false;
        _bannerTimer.Tick += _bannerTimer_Tick;
        RuntimeBudget.Changed += UpdateBannerTimer;
        WeakReferenceMessenger.Default.Register<MainWindowStateChangedMessage>(this, OnMainWindowStateChanged);
        WeakReferenceMessenger.Default.Register<GameNoticeWindowClosedMessage>(this, OnGameNoticeWindowClosed);
        WeakReferenceMessenger.Default.Register<GameAnnouncementSettingChangedMessage>(this, OnGameAnnouncementSettingChanged);
        await UpdateGameContentAsync();
        await UpdateGameNoticeAlertAsync();
    }


    private void GameBannerAndPost_Unloaded(object sender, RoutedEventArgs e)
    {
        MotionPreferences.Changed -= MotionChanged;
        ++_loadVersion;
        _contentCancellation?.Cancel();
        _contentCancellation?.Dispose();
        _contentCancellation = null;
        IsContentLoading = false;
        ShowLoadFailure = false;
        WeakReferenceMessenger.Default.UnregisterAll(this);
        _bannerTimer.Stop();
        _bannerTimer.Tick -= _bannerTimer_Tick;
        RuntimeBudget.Changed -= UpdateBannerTimer;
        Banners = null;
        PostGroups = null;
        IsGameNoticesAlert = false;
        ShowBannerAndPost = false;
    }



    private void OnMainWindowStateChanged(object _, MainWindowStateChangedMessage message)
    {
        try
        {
            if (message.Activate)
            {
                _suspended = false;
                UpdateBannerTimer();
            }
            else if (message.Hide || message.SessionLock)
            {
                _suspended = true;
                _bannerTimer.Stop();
            }
        }
        catch { }
    }



    private async void OnGameNoticeWindowClosed(object _, GameNoticeWindowClosedMessage message)
    {
        if (!IsLoaded || XamlRoot is null) return;
        User32.SetForegroundWindow(XamlRoot.GetWindowHandle());
        await UpdateGameNoticeAlertAsync();
    }



    private async void OnGameAnnouncementSettingChanged(object _, GameAnnouncementSettingChangedMessage message)
    {
        if (AppConfig.EnableBannerAndPost)
        {
            ShowBannerAndPost = true;
            await UpdateGameContentAsync();
            if (AppConfig.DisableGameNoticeRedHot)
            {
                IsGameNoticesAlert = false;
            }
            else
            {
                await UpdateGameNoticeAlertAsync();
            }
        }
        else
        {
            ++_loadVersion;
            _contentCancellation?.Cancel();
            IsContentLoading = false;
            ShowLoadFailure = false;
            ShowBannerAndPost = false;
        }
    }



    public List<GameBanner>? Banners { get; set => SetProperty(ref field, value); }





    public List<GamePostGroup>? PostGroups { get; set => SetProperty(ref field, value); }





    public bool IsGameNoticesAlert { get; set => SetProperty(ref field, value); }




    public bool ShowBannerAndPost
    {
        get => this.Opacity == 1;
        set
        {
            if (value && Banners?.Count > 0 && PostGroups?.Count > 0)
            {
                UpdateBannerTimer();
                this.Opacity = 1;
                this.IsHitTestVisible = true;
            }
            else
            {
                _bannerTimer.Stop();
                this.Opacity = AppConfig.EnableBannerAndPost && IsLoaded ? 1 : 0;
                this.IsHitTestVisible = this.Opacity == 1;
            }
        }
    }




    private async Task UpdateGameContentAsync(bool refresh = false)
    {
        var game = CurrentGameId;
        int version = ++_loadVersion;
        _contentCancellation?.Cancel();
        _contentCancellation?.Dispose();
        _contentCancellation = new();
        var token = _contentCancellation.Token;
        ShowLoadFailure = false;
        IsContentLoading = false;
        bool IsCurrent() => IsLoaded && version == _loadVersion && game == CurrentGameId && !token.IsCancellationRequested && AppConfig.EnableBannerAndPost;
        bool HasContent() => Banners?.Count > 0 && PostGroups?.Count > 0;
        bool ApplyContent(GameContent? content)
        {
            if (content is null || (content.GameId is { Id.Length: > 0 } owner && owner != game) ||
                content.Banners?.Count is not > 0 || content.Posts?.Count is not > 0) return false;
            Banners = content.Banners;
            PostGroups = GamePostGroup.FromGameContent(content);
            ShowBannerAndPost = true;
            return true;
        }
        try
        {
            if (!IsCurrent()) return;
            ApplyContent(_hoYoPlayService.GetCachedGameContent(game));
            if (!refresh && HasContent()) await Task.Delay(160, token);
            var request = refresh ? _refreshContent(game, token) : _fetchContent(game, token);
            if (!HasContent() && await Task.WhenAny(request, Task.Delay(180, token)) != request && IsCurrent())
                IsContentLoading = true;
            var content = await request;
            if (!IsCurrent()) return;
            if (!ApplyContent(content) && !HasContent())
            {
                LoadStatusText = Lang.HoyolabToolboxPage_NoData;
                ShowLoadFailure = true;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (IsCurrent() && !HasContent())
            {
                LoadStatusText = Lang.Common_Failed;
                ShowLoadFailure = true;
            }
            _logger.LogError(ex, "Get game launcher content ({CurrentGameId})", CurrentGameId);
        }
        finally { if (version == _loadVersion) IsContentLoading = false; }
    }

    [RelayCommand]
    private Task RetryContentAsync() => UpdateGameContentAsync(true);

    private void UpdateBannerTimer()
    {
        if (IsLoaded && !RuntimeBudget.Reduced && !_suspended && !_pointerOverBanner && AppConfig.EnableBannerAndPost && Banners?.Count > 1)
            _bannerTimer.Start();
        else _bannerTimer.Stop();
    }




    private async Task UpdateGameNoticeAlertAsync()
    {
        if (!IsLoaded || !AppConfig.EnableBannerAndPost) return;
        try
        {
            if (GameFeatureConfig.FromGameId(CurrentGameId).InGameNoticesWindow)
            {
                Button_InGameNotices.Visibility = Visibility.Visible;
            }
            else
            {
                Button_InGameNotices.Visibility = Visibility.Collapsed;
                return;
            }
            if (AppConfig.DisableGameNoticeRedHot)
            {
                IsGameNoticesAlert = false;
            }
            else
            {
                var game = CurrentGameId;
                int version = _loadVersion;
                var token = _contentCancellation?.Token ?? default;
                bool alert = await _gameNoticeService.IsNoticeAlertAsync(game.GameBiz, token);
                if (IsLoaded && version == _loadVersion && game == CurrentGameId) IsGameNoticesAlert = alert;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Get game launcher content ({CurrentGameId})", CurrentGameId);
        }
    }




    private void _bannerTimer_Tick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        try
        {
            if (Banners?.Count > 0)
            {
                FlipView_Banner.SelectedIndex = (FlipView_Banner.SelectedIndex + 1) % Banners.Count;
            }
        }
        catch { }
    }



    private async void Image_Banner_Tapped(object sender, TappedRoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement fe && fe.DataContext is GameBanner banner)
            {
                await Launcher.LaunchUriAsync(new Uri(banner.Image.Link));
            }
        }
        catch { }
    }



    /// <summary>
    /// 隐藏 FilpView 中自动出现的翻页按键
    /// </summary>
    /// <param name="sender"></param>
    /// <param name="e"></param>
    private void FlipView_Banner_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var grid = VisualTreeHelper.GetChild(FlipView_Banner, 0);
            if (grid != null)
            {
                var count = VisualTreeHelper.GetChildrenCount(grid);
                if (count > 0)
                {
                    for (int i = 0; i < count; i++)
                    {
                        var child = VisualTreeHelper.GetChild(grid, i);
                        if (child is Button button)
                        {

                            button.IsHitTestVisible = false;
                            button.Opacity = 0;
                        }
                    }
                }
            }
        }
        catch { }
    }




    private void Grid_BannerContainer_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _pointerOverBanner = true;
        _bannerTimer.Stop();
        Border_PipsPager.Visibility = Visibility.Visible;
    }



    private void Grid_BannerContainer_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _pointerOverBanner = false;
        UpdateBannerTimer();
        Border_PipsPager.Visibility = Visibility.Collapsed;
    }






    [RelayCommand]
    private void OpenGameNoticeWindow()
    {
        try
        {
            new GameNoticeWindow
            {
                CurrentGameBiz = CurrentGameId.GameBiz,
                ParentWindowHandle = (nint)this.XamlRoot.ContentIslandEnvironment.AppWindowId.Value
            }.Activate();
        }
        catch { }
    }





    public static string AddOne(int number)
    {
        return (number + 1).ToString();
    }




}
