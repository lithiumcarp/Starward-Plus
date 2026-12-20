using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Starward.Features.ViewHost;
using Starward.GameInstall;
using Starward.Helpers;
using System;
using System.Globalization;
using Windows.System;


namespace Starward.Features.Setting;

public sealed partial class GeneralSetting : PageBase
{

    private readonly ILogger<GeneralSetting> _logger = AppConfig.GetLogger<GeneralSetting>();

    private readonly HoYoPlayService _hoYoPlayService = AppConfig.GetService<HoYoPlayService>();


    public GeneralSetting()
    {
        this.InitializeComponent();
    }



    protected override void OnLoaded()
    {
        _languageInitialized = false;
        Budget.SelectedIndex = RuntimeBudget.Mode;
        ComboBox_Motion.SelectedIndex = (int)MotionPreferences.Mode;
        InitializeLanguageSelector();
        InitializeCloseWindowOption();
        DescribeModes();
    }




    private void DescribeModes()
    {
        BudgetHint.Text = RuntimeBudget.Mode switch
        {
            1 => "游戏运行时切走 Plus，暂停壁纸和轮播，降低进度显示刷新频率。",
            2 => "每次切到其他窗口都暂停壁纸和轮播，降低进度显示刷新频率。",
            _ => "切换到其他窗口时保持正常刷新，适合双屏查看启动器。"
        };
        MotionHint.Text = MotionPreferences.Mode switch
        {
            MotionMode.Off => "立即显示页面和弹窗，动态壁纸停在静态画面。",
            MotionMode.Light => "缩短过渡、减少位移，动态壁纸停在静态画面。",
            _ => "使用完整的渐显、位移和背景景深，允许动态壁纸播放。"
        };
    }

    private void BudgetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Budget.SelectedIndex < 0 || Budget.SelectedIndex == RuntimeBudget.Mode) return;
        try
        {
            AppConfig.SetValue(Budget.SelectedIndex,"RuntimeBudgetMode");
            RuntimeBudget.Apply();
            DescribeModes();
            if (RuntimeBudget.Mode != Budget.SelectedIndex) throw new InvalidOperationException("资源模式未保存");
        }
        catch (Exception ex) { Budget.SelectedIndex = RuntimeBudget.Mode; InAppToast.MainWindow?.Error(ex); }
    }

    private void ComboBox_Motion_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ComboBox_Motion.SelectedIndex < 0) return;
        try { MotionPreferences.Mode = (MotionMode)ComboBox_Motion.SelectedIndex; DescribeModes(); }
        catch (Exception ex)
        {
            ComboBox_Motion.SelectedIndex = (int)MotionPreferences.Mode;
            InAppToast.MainWindow?.Error(ex);
        }
    }

    #region 语言



    private bool _languageInitialized;


    /// <summary>
    /// 语言
    /// </summary>
    private void InitializeLanguageSelector()
    {
        try
        {
            var lang = AppConfig.Language;
            ComboBox_Language.Items.Clear();
            ComboBox_Language.Items.Add(new ComboBoxItem
            {
                Content = Lang.ResourceManager.GetString(nameof(Lang.SettingPage_FollowSystem), CultureInfo.InstalledUICulture),
                Tag = "",
            });
            ComboBox_Language.SelectedIndex = 0;
            foreach (var (Title, LangCode) in Localization.LanguageList)
            {
                var box = new ComboBoxItem
                {
                    Content = Title,
                    Tag = LangCode,
                };
                ComboBox_Language.Items.Add(box);
                if (LangCode == lang)
                {
                    ComboBox_Language.SelectedItem = box;
                }
            }
        }
        finally
        {
            _languageInitialized = true;
        }
    }



    /// <summary>
    /// 语言切换
    /// </summary>
    /// <param name="sender"></param>
    /// <param name="e"></param>
    private void ComboBox_Language_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        try
        {
            if (ComboBox_Language.SelectedItem is ComboBoxItem item)
            {
                if (_languageInitialized)
                {
                    var lang = item.Tag as string;
                    _logger.LogInformation("Language change to {lang}", lang);
                    AppConfig.SetLanguage(lang);
                    _hoYoPlayService.ResetUILanguage();
                    this.Bindings.Update();
                    WeakReferenceMessenger.Default.Send(new LanguageChangedMessage());
                    AppConfig.SaveConfiguration();
                }
            }
        }
        catch (CultureNotFoundException)
        {
            AppConfig.SetLanguage(null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Change Language");
        }
    }



    #endregion



    #region 关闭窗口选项



    private bool _closeWindowOptionInitialized;



    /// <summary>
    /// 初始化关闭窗口选项
    /// </summary>
    private void InitializeCloseWindowOption()
    {
        try
        {
            var option = AppConfig.CloseWindowOption;
            if (option is MainWindowCloseOption.Hide)
            {
                RadioButton_CloseWindowOption_Hide.IsChecked = true;
            }
            else if (option is MainWindowCloseOption.Exit)
            {
                RadioButton_CloseWindowOption_Exit.IsChecked = true;
            }
            _closeWindowOptionInitialized = true;
        }
        catch { }
    }



    /// <summary>
    /// 关闭窗口选项切换
    /// </summary>
    /// <param name="sender"></param>
    /// <param name="e"></param>
    private void RadioButton_CloseWindowOption_Checked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_closeWindowOptionInitialized)
            {
                if (sender is FrameworkElement fe)
                {
                    AppConfig.CloseWindowOption = fe.Tag switch
                    {
                        MainWindowCloseOption option => option,
                        _ => 0,
                    };
                }
            }
        }
        catch { }
    }



    #endregion



    #region 系统视觉效果



    /// <summary>
    /// 透明/动画效果
    /// </summary>
    /// <param name="sender"></param>
    /// <param name="args"></param>
    private async void Hyperlink_VisualEffects_Click(Microsoft.UI.Xaml.Documents.Hyperlink sender, Microsoft.UI.Xaml.Documents.HyperlinkClickEventArgs args)
    {
        await Launcher.LaunchUriAsync(new Uri("ms-settings:easeofaccess-visualeffects"));
    }



    #endregion



}
