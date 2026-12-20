using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using System;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Starward.Helpers;


namespace Starward.Features.Setting;

internal sealed record ReminderTarget(string Game);

public sealed partial class SettingPage : PageBase
{


    private readonly ILogger<SettingPage> _logger = AppConfig.GetLogger<SettingPage>();


    public SettingPage()
    {
        this.InitializeComponent();
        Frame_Setting.IsNavigationStackEnabled = false;
        WeakReferenceMessenger.Default.Register<LanguageChangedMessage>(this, (_, _) => this.Bindings.Update());
    }



    private string? _game;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _game = CurrentGameBiz.Game;
        if (e.Parameter is ReminderTarget target)
        {
            _game = target.Game;
            Sections.SelectedItem = ReminderItem;
            NavigateSection(typeof(ReminderSetting));
        }
        else
        {
            Sections.SelectedItem = Sections.MenuItems[0];
            NavigateSection(typeof(AboutSetting));
        }
    }

    private void NavigateSection(Type type)
    {
        if (Frame_Setting.Content?.GetType() == type) return;
        Frame_Setting.Navigate(type, type == typeof(ReminderSetting) ? _game : null, new SuppressNavigationTransitionInfo());
        if (IsLoaded) PlusMotion.Reveal(Frame_Setting, MotionPreferences.Duration(190, 95), 0, 7);
    }

    private void NavigationView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        try
        {
            Type? type = args.InvokedItemContainer?.Tag switch
            {
                nameof(AboutSetting) => typeof(AboutSetting),
                nameof(GeneralSetting) => typeof(GeneralSetting),
                nameof(ReminderSetting) => typeof(ReminderSetting),
                nameof(DownloadSetting) => typeof(DownloadSetting),
                nameof(FileManageSetting) => typeof(FileManageSetting),
                nameof(ScreenshotSetting) => typeof(ScreenshotSetting),
                nameof(AdvancedSetting) => typeof(AdvancedSetting),
                nameof(ToolboxSetting) => typeof(ToolboxSetting),
                nameof(HotkeySetting) => typeof(HotkeySetting),
                nameof(GamepadControlSetting) => typeof(GamepadControlSetting),
                _ => null,
            };
            if (type is not null)
            {
                NavigateSection(type);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Setting page navigate.");
        }
    }



    protected override void OnUnloaded()
    {
        WeakReferenceMessenger.Default.UnregisterAll(this);
    }



}
