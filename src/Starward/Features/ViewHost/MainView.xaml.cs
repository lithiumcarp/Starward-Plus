using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using NuGet.Versioning;
using Starward.Core;
using Starward.Core.HoYoPlay;
using Starward.Features.Gacha;
using Starward.Features.GameLauncher;
using Starward.Features.GamepadControl;
using Starward.Features.GameRecord;
using Starward.Features.GameSelector;
using Starward.Features.Passport;
using Starward.Features.Screenshot;
using Starward.Features.SelfQuery;
using Starward.Features.Setting;
using Starward.Features.Update;
using Starward.GameInstall;
using Starward.Helpers;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;


namespace Starward.Features.ViewHost;

[INotifyPropertyChanged]
public sealed partial class MainView : UserControl
{

    public static MainView Current { get; private set; }


    private readonly ILogger<MainView> _logger = AppConfig.GetLogger<MainView>();

    private readonly PassportService _passportService = AppConfig.GetService<PassportService>();

    private readonly HoYoPlayService _hoYoPlayService = AppConfig.GetService<HoYoPlayService>();

    private readonly WindowsDeviceFpService _windowsDeviceFpService = AppConfig.GetService<WindowsDeviceFpService>();


    public GameId? CurrentGameId { get; private set => SetProperty(ref field, value); }

    public LauncherConfigModel? CurrentLauncherConfig { get; private set => SetProperty(ref field, value); }

    private GameFeatureConfig CurrentGameFeatureConfig { get; set; }



    public MainView()
    {
        Current = this;
        try
        {
            this.InitializeComponent();
            InitializeMainView();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Construct Plus MainView: {Detail}", ex.ToString());
            throw;
        }
    }

    private readonly NavigationRequestState _navigation = new();
    private IDisposable? _feedbackScope;
    private string? _lastNavigationGame;
    private int _lastNavigationOrder;
    internal FrameworkElement MotionContentHost => ContentMotionHost;
    private readonly SceneFocusState _sceneFocus = new();
    private BackgroundFocusMotion? _backgroundFocus;
    private BackgroundFocusMotion? _dialogFocus;
    internal IDisposable AcquireDialogFocus() => _sceneFocus.Acquire();
    internal bool SceneFocused => _sceneFocus.Focused;
    internal bool FocusBlurAvailable => _backgroundFocus?.BlurAvailable == true && _dialogFocus?.BlurAvailable == true;
    private void UpdateSceneFocus()
    {
        _backgroundFocus?.Set(_sceneFocus.PageFocused);
        _dialogFocus?.Set(_sceneFocus.DialogFocused);
        AppBackground.SetDepth(_sceneFocus.Focused);
    }
    private static int NavigationOrder(Type page) => page.Name switch
    {
        nameof(BlankPage) or nameof(GameLauncherPage) => 0,
        nameof(ScreenshotPage) => 1, nameof(GachaLogPage) => 2,
        nameof(GameRecordPage) => 3, nameof(SelfQueryPage) => 4,
        nameof(GenshinBeyondGachaPage) => 5, _ => 6,
    };
    private bool IsWithinPage(DependencyObject? item)
    {
        while (item is not null)
        {
            if (ReferenceEquals(item, MainView_Frame)) return true;
            item = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(item);
        }
        return false;
    }
    private void OnMotionLoaded(object sender, RoutedEventArgs e)
    {
        _backgroundFocus ??= new BackgroundFocusMotion(Border_OverlayMask);
        // ContentDialog supplies its own smoke layer; add only a gentle tint
        // here, above all main-view content and below the dialog's popup.
        _dialogFocus ??= new BackgroundFocusMotion(DialogFocusHost, 32);
        _sceneFocus.Changed -= UpdateSceneFocus;
        _sceneFocus.Changed += UpdateSceneFocus;
        _backgroundFocus.Set(_sceneFocus.PageFocused, false);
        _dialogFocus.Set(_sceneFocus.DialogFocused, false);
        AppBackground.SetDepth(_sceneFocus.Focused, false);
        _feedbackScope ??= PlusMotion.Attach(this);
        MotionPreferences.Changed -= OnMotionChanged;
        MotionPreferences.Changed += OnMotionChanged;
        OnMotionChanged(null, EventArgs.Empty);
    }
    private void OnMotionChanged(object? sender, EventArgs e)
    {
        PlusMotion.Settle(ContentMotionHost);
        LauncherConfigView.OpacityTransition = MotionPreferences.Enabled ? new ScalarTransition { Duration = MotionPreferences.Duration(230, 110) } : null;
    }
    private void OnMotionUnloaded(object sender, RoutedEventArgs e)
    {
        _sceneFocus.Changed -= UpdateSceneFocus;
        _backgroundFocus?.Dispose(); _backgroundFocus = null;
        _dialogFocus?.Dispose(); _dialogFocus = null;
        MotionPreferences.Changed -= OnMotionChanged;
        _feedbackScope?.Dispose();
        _feedbackScope = null;
        PlusMotion.Settle(ContentMotionHost);
        CancelPendingHome();
        _navigation.Invalidate();
    }



    private void InitializeMainView()
    {
        LauncherConfigView.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) =>
            _sceneFocus.Overview = LauncherConfigView.Visibility == Visibility.Visible);
        this.Loaded += MainView_Loaded;
        this.Loaded += OnMotionLoaded;
        this.Unloaded += OnMotionUnloaded;
        WeakReferenceMessenger.Default.Register<MainViewNavigateMessage>(this, OnMainViewNavigateMessageReceived);
        WeakReferenceMessenger.Default.Register<BH3GlobalGameServerChangedMessage>(this, OnBH3GlobalGameServerChanged);
        WeakReferenceMessenger.Default.Register<EnabledLauncherConfigChangedMessage>(this, OnEnabledLauncherConfigChanged);
        GameId? gameId = GameSwitcher.CurrentGameIcon?.GameId;
        if (gameId?.GameBiz == GameBiz.bh3_global)
        {
            string? id = AppConfig.LastGameIdOfBH3Global;
            if (!string.IsNullOrWhiteSpace(id))
            {
                gameId = new GameId(id, GameBiz.bh3_global);
            }
        }
        CurrentGameId = gameId;
        CurrentLauncherConfig = LauncherConfigModel.FromId(GameSwitcher.CurrentGameIcon?.LauncherId);
        UpdateNavigationView();
        InitializePassportUser();
        if (CurrentGameId is null)
        {
            ShowLauncherConfigView();
        }
    }




    private async void MainView_Loaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        CheckSystemProxy();
        HotkeyManager.InitializeHotkey(this.XamlRoot.GetWindowHandle());
        if (AppConfig.EnableGamepadController)
        {
            await Task.Delay(1000);
            var queue = Content.DispatcherQueue;
            _ = Task.Run(() => GamepadController.Initialize(queue));
        }
    }


    private async void CheckSystemProxy()
    {
        try
        {
            await Task.Delay(1500);
            Uri? proxy = HttpClient.DefaultProxy.GetProxy(new Uri("https://starward.scighost.com"));
            if (proxy is not null)
            {
                InAppToast.MainWindow?.Information(Lang.MainView_CheckSystemProxy_SystemProxyIsEnabled, proxy.ToString(), 5000);
            }
        }
        catch { }
    }


    private int _homeGeneration;
    private long _lastIconPress;
    private GameLauncherPage? _retiring;
    internal bool SwitchingHome => _retiring != null;
    internal bool CurrentHomeReady => !SwitchingHome && MainView_Frame.Content is GameLauncherPage
        { IsEnabled:true, IsLoaded:true, Opacity:1 } page && page.CurrentGameId == CurrentGameId;

    private void CancelPendingHome()
    {
        ++_homeGeneration;
        if (_retiring is not { } page) return;
        _retiring = null;
        if (page.CurrentGameId != CurrentGameId || !MotionPreferences.Enabled)
            page.OpacityTransition = null;
        page.Opacity = 1;
        page.IsEnabled = true;
    }

    private async Task CommitHomeAsync(int ticket)
    {
        await Task.Delay(235);
        if (ticket != _homeGeneration || !IsLoaded) return;
        CancelPendingHome();
        UpdateNavigationView();
    }

    private void GameSwitcher_CurrentGameChanged(object? sender, PinnedGameIcon icon)
    {
        GameId gameId = icon.GameId;
        if (icon.GameId.GameBiz == GameBiz.bh3_global)
        {
            string? id = AppConfig.LastGameIdOfBH3Global;
            if (!string.IsNullOrWhiteSpace(id))
            {
                gameId = new GameId(id, GameBiz.bh3_global);
            }
        }
        CurrentGameId = gameId;
        var newConfig = LauncherConfigModel.FromId(icon.LauncherId);
        if (CurrentLauncherConfig != newConfig)
        {
            CurrentLauncherConfig = newConfig;
            InitializePassportUser();
        }
        long now = Environment.TickCount64;
        bool burst = _lastIconPress != 0 && now - _lastIconPress < 340;
        _lastIconPress = now;
        if (burst && MainView_Frame.Content is GameLauncherPage previous && previous.CurrentGameId != gameId)
        {
            // The icon, wallpaper and title have already changed. Avoid creating
            // controls for transient selections; never leave old commands live.
            if (_retiring is null)
            {
                _retiring = previous;
                previous.IsEnabled = false;
                previous.OpacityTransition = MotionPreferences.Enabled
                    ? new ScalarTransition { Duration = MotionPreferences.Duration(130,70) } : null;
                previous.Opacity = 0;
            }
            CurrentGameFeatureConfig = GameFeatureConfig.FromGameId(gameId);
            _ = CommitHomeAsync(++_homeGeneration);
        }
        else
        {
            CancelPendingHome();
            UpdateNavigationView();
        }
        HideLauncherConfigView();
        UpdateDragableArea();
    }


    private void OnBH3GlobalGameServerChanged(object _, BH3GlobalGameServerChangedMessage message)
    {
        if (CurrentGameId?.GameBiz == GameBiz.bh3_global && CurrentGameId.Id != message.GameId)
        {
            CurrentGameId = new(message.GameId, GameBiz.bh3_global);
            NavigateTo(typeof(GameLauncherPage), CurrentGameId, new SuppressNavigationTransitionInfo());
        }
    }



    #region UI


    [RelayCommand]
    private void ShowLauncherConfigView()
    {
        var trigger = XamlRoot is null ? null : Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot) as Control;
        LauncherConfigView.Open(trigger);
    }



    private void HideLauncherConfigView()
    {
        LauncherConfigView.Close();
    }


    /// <summary>
    /// 更新窗口拖拽区域
    /// </summary>
    private void GameSwitcher_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateDragableArea();
    }



    private void UpdateDragableArea()
    {
        try
        {
            double x = GameSwitcher.ActualWidth + 62;
            this.XamlRoot.SetWindowDragRectangles([new Rect(x, 0, 10000, 48)]);
        }
        catch { }
    }


    #endregion



    #region Navigation





    private void UpdateNavigationView()
    {
        CurrentGameFeatureConfig = GameFeatureConfig.FromGameId(CurrentGameId);

        NavigationViewItem_Launcher.Visibility = CurrentGameFeatureConfig.SupportedPages.Contains(nameof(GameLauncherPage)).ToVisibility();
        NavigationViewItem_Screenshot.Visibility = CurrentGameFeatureConfig.SupportedPages.Contains(nameof(ScreenshotPage)).ToVisibility();
        NavigationViewItem_GachaLog.Visibility = CurrentGameFeatureConfig.SupportedPages.Contains(nameof(GachaLogPage)).ToVisibility();
        NavigationViewItem_HoyolabToolbox.Visibility = CurrentGameFeatureConfig.SupportedPages.Contains(nameof(GameRecordPage)).ToVisibility();
        NavigationViewItem_SelfQuery.Visibility = CurrentGameFeatureConfig.SupportedPages.Contains(nameof(SelfQueryPage)).ToVisibility();
        NavigationViewItem_GenshinBeyondGacha.Visibility = CurrentGameFeatureConfig.SupportedPages.Contains(nameof(GenshinBeyondGachaPage)).ToVisibility();

        if (CurrentGameId?.GameBiz.IsChinaServer() ?? false)
        {
            ToolTipService.SetToolTip(NavigationViewItem_HoyolabToolbox, Lang.HyperionToolbox);
            TextBlock_HoyolabToolbox.Text = Lang.HyperionToolbox;
        }
        if (CurrentGameId?.GameBiz.IsGlobalServer() ?? false)
        {
            ToolTipService.SetToolTip(NavigationViewItem_HoyolabToolbox, Lang.HoYoLABToolbox);
            TextBlock_HoyolabToolbox.Text = Lang.HoYoLABToolbox;
        }

        if (CurrentGameId is null)
        {
            NavigateTo(typeof(BlankPage));
        }
        else if (MainView_Frame.SourcePageType?.Name is not nameof(SettingPage))
        {
            NavigateTo(MainView_Frame.SourcePageType);
        }
    }



    private void NavigationView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        try
        {
            if (args.InvokedItemContainer?.IsSelected ?? false)
            {
                return;
            }
            if (args.IsSettingsInvoked)
            {
                NavigateTo(typeof(SettingPage));
            }
            else
            {
                if (args.InvokedItemContainer is NavigationViewItem item)
                {
                    var type = item.Tag switch
                    {
                        nameof(GameLauncherPage) => typeof(GameLauncherPage),
                        nameof(ScreenshotPage) => typeof(ScreenshotPage),
                        nameof(GachaLogPage) => typeof(GachaLogPage),
                        nameof(GameRecordPage) => typeof(GameRecordPage),
                        nameof(SelfQueryPage) => typeof(SelfQueryPage),
                        nameof(GenshinBeyondGachaPage) => typeof(GenshinBeyondGachaPage),
                        _ => null,
                    };
                    NavigateTo(type);
                }
            }
        }
        catch (Exception ex) { _logger.LogError(ex, "Navigate from main navigation item"); }
    }



    internal void NavigateTo(Type? page, object? param = null, NavigationTransitionInfo? infoOverride = null)
    {
        CancelPendingHome();
        page ??= typeof(GameLauncherPage);
        if (page.Name is nameof(BlankPage) && CurrentGameId is null)
        {

        }
        else if (page.Name is not nameof(SettingPage) && !CurrentGameFeatureConfig.SupportedPages.Contains(page.Name))
        {
            page = typeof(GameLauncherPage);
        }
        if (page.Name is nameof(GameLauncherPage))
        {
            MainView_NavigationView.SelectedItem = NavigationViewItem_Launcher;
        }
        object? parameter = param ?? CurrentGameId;
        if (!_navigation.Request(page.FullName!, parameter?.ToString())) return;
        bool gameChanged = _lastNavigationGame != CurrentGameId?.ToString();
        int order = NavigationOrder(page);
        int direction = order < _lastNavigationOrder ? -1 : 1;
        _lastNavigationOrder = order;
        _lastNavigationGame = CurrentGameId?.ToString();
        MainView_NavigationView.SelectedItem = page == typeof(SettingPage)
            ? MainView_NavigationView.SettingsItem
            : MainView_NavigationView.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(x => x.Tag as string == page.Name);
        bool moveFocus = XamlRoot is not null && IsWithinPage(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot) as DependencyObject);
        PlusMotion.Settle(ContentMotionHost);
        MainView_Frame.Navigate(page, parameter, new SuppressNavigationTransitionInfo());
        _sceneFocus.PageFocused = MainView_Frame.Content is not BlankPage and not GameLauncherPage;
        if (page != typeof(GameLauncherPage)) PlusMotion.Enter(ContentMotionHost, gameChanged, direction);
        if (moveFocus && MainView_Frame.Content is FrameworkElement content)
            content.DispatcherQueue.TryEnqueue(() =>
            {
                if (ReferenceEquals(MainView_Frame.Content, content) && content.IsLoaded
                    && Microsoft.UI.Xaml.Input.FocusManager.FindFirstFocusableElement(content) is Control target)
                    target.Focus(FocusState.Programmatic);
            });
    }



    private void OnMainViewNavigateMessageReceived(object _, MainViewNavigateMessage message)
    {
        if (message.GameId is not null)
        {
            CurrentGameId = message.GameId;
            UpdateNavigationView();
            var launcher = _hoYoPlayService.GetLauncherConfig(message.GameId);
            if (launcher is not null)
            {
                var newConfig = LauncherConfigModel.FromId(launcher.Id);
                if (CurrentLauncherConfig != newConfig)
                {
                    CurrentLauncherConfig = newConfig;
                    InitializePassportUser();
                }
            }
            else
            {
                CurrentLauncherConfig = null;
            }
        }
        NavigateTo(message.Page, message.GameId);
        HideLauncherConfigView();
    }



    private async void OnEnabledLauncherConfigChanged(object _, EnabledLauncherConfigChangedMessage message)
    {
        await Task.Delay(300);
        CurrentGameId = GameSwitcher.CurrentGameIcon?.GameId;
        if (GameSwitcher.CurrentGameIcon is not null)
        {
            var newConfig = LauncherConfigModel.FromId(GameSwitcher.CurrentGameIcon.LauncherId);
            if (CurrentLauncherConfig != newConfig)
            {
                CurrentLauncherConfig = newConfig;
                InitializePassportUser();
            }
        }
        else
        {
            CurrentLauncherConfig = null;
        }
        UpdateNavigationView();
    }




    #endregion



    #region Passport


    [ObservableProperty]
    public partial PassportUserInfoModel? CurrentPassportUser { get; set; }

    public ObservableCollection<PassportUserInfoModel>? PassportUsers { get; set => SetProperty(ref field, value); }

    public bool AuthLoginGameByPassportAccount
    {
        get; set
        {
            if (SetProperty(ref field, value))
            {
                AppConfig.AuthLoginGameByPassportAccount = value;
            }
        }
    } = AppConfig.AuthLoginGameByPassportAccount;


    private void InitializePassportUser()
    {
        try
        {
            CurrentPassportUser = null;
            PassportUsers = null;
            UpdateHypFlyoutLayout();
            if (CurrentLauncherConfig?.CanLogin ?? false)
            {
                _ = _windowsDeviceFpService.InitializeDeviceFpAsync(CurrentLauncherConfig.Region);
                PassportUsers = new(PassportService.GetPassportUserInfos(CurrentLauncherConfig.Region));
                if (PassportUsers.Count > 0)
                {
                    CurrentPassportUser = PassportUsers.FirstOrDefault(x => x.Aid == AppConfig.GetLastPassportUserAid(CurrentLauncherConfig.Region));
                    CurrentPassportUser ??= PassportUsers.FirstOrDefault();
                    UpdateHypFlyoutLayout();
                    _ = VerifyPassportSessionAsync(PassportUsers);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Initialize passport user");
        }
    }


    private async Task VerifyPassportSessionAsync(IEnumerable<PassportUserInfoModel> list)
    {
        try
        {
            await Task.WhenAll(list.Select(x => _passportService.VerifySessionAsync(x)));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Verfiy passport session");
        }
    }


    partial void OnCurrentPassportUserChanged(PassportUserInfoModel? value)
    {
        _hoYoPlayService.PassportUserInfo = value;
        if (value is not null)
        {
            AppConfig.SetLastPassportUserAid(value.Region, value.Aid);
        }
    }


    [RelayCommand]
    public Task<PassportUserInfoModel?> HypLoginAsync() =>
        LoginPassportAsync(CurrentLauncherConfig?.CanLogin == true ? CurrentLauncherConfig.Region : null);

    internal async Task<PassportUserInfoModel?> LoginPassportAsync(ServerRegion? requestedRegion)
    {
        try
        {
            if (requestedRegion is { } region)
            {
                var model = await new HypLoginWindow
                {
                    ParentWindowHandle = MainWindow.Current.WindowHandle,
                    ServerRegion = region
                }.LoginAsync();
                if (model is not null)
                {
                    PassportUsers ??= new();
                    if (PassportUsers.FirstOrDefault(x => x.Aid == model.Aid) is PassportUserInfoModel oldModel)
                    {
                        int index = PassportUsers.IndexOf(oldModel);
                        PassportUsers.Remove(oldModel);
                        PassportUsers.Insert(index, model);
                    }
                    else
                    {
                        PassportUsers.Add(model);
                    }
                    CurrentPassportUser = model;
                    UpdateHypFlyoutLayout();
                    PassportService.SavePassportUserInfo(model);
                    MainWindow.Current.Show();
                    await AppConfig.GetService<GameRecordRoleService>().UpdateGameRolesByPassportAsync(model);
                    return model;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Hyp login");
            InAppToast.MainWindow?.Error(ex, Lang.MainView_LoginFailed);
        }
        return null;
    }


    private void Button_HypLogout_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { DataContext: PassportUserInfoModel model })
            {
                PassportService.DeletePassportUserInfo(model);
                _ = _passportService.LogoutAsync(model);
                if (AppConfig.GetLastPassportUserAid(model.Region) == model.Aid)
                {
                    AppConfig.SetLastPassportUserAid(model.Region, 0);
                }
                if (CurrentPassportUser == model)
                {
                    PassportUsers?.Remove(model);
                    CurrentPassportUser = PassportUsers?.FirstOrDefault();
                }
                else
                {
                    PassportUsers?.Remove(model);
                }
                UpdateHypFlyoutLayout();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Hyp logout");
        }
    }


    [RelayCommand]
    private void HypLogout()
    {
        try
        {
            var model = CurrentPassportUser;
            if (model is null)
            {
                return;
            }
            PassportService.DeletePassportUserInfo(model);
            _ = _passportService.LogoutAsync(model);
            if (AppConfig.GetLastPassportUserAid(model.Region) == model.Aid)
            {
                AppConfig.SetLastPassportUserAid(model.Region, 0);
            }
            PassportUsers?.Remove(model);
            CurrentPassportUser = PassportUsers?.FirstOrDefault();
            UpdateHypFlyoutLayout();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Hyp logout");
        }
    }


    private void UpdateHypFlyoutLayout()
    {
        if (PassportUsers?.Count > 1)
        {
            ColumnDefinition_HypLoginColumn0.MaxWidth = 200;
            ListView_HypAccunt.Visibility = Visibility.Visible;
            Button_HypLogout.Visibility = Visibility.Collapsed;
        }
        else if (PassportUsers?.Count > 0)
        {
            ColumnDefinition_HypLoginColumn0.MaxWidth = double.PositiveInfinity;
            ListView_HypAccunt.Visibility = Visibility.Collapsed;
            Button_HypLogout.Visibility = Visibility.Visible;
        }
        else
        {
            ColumnDefinition_HypLoginColumn0.MaxWidth = double.PositiveInfinity;
            ListView_HypAccunt.Visibility = Visibility.Collapsed;
            Button_HypLogout.Visibility = Visibility.Collapsed;
        }
    }


    #endregion


}



file static class BoolToVisibilityExtension
{

    public static Visibility ToVisibility(this bool value)
    {
        return value ? Visibility.Visible : Visibility.Collapsed;
    }

}
