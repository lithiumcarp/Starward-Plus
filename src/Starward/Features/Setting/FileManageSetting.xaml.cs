using Starward.Helpers;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
using SharpSevenZip;
using Starward.Features.Database;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.System;


namespace Starward.Features.Setting;

public sealed partial class FileManageSetting : PageBase
{

    private readonly ILogger<FileManageSetting> _logger = AppConfig.GetLogger<FileManageSetting>();


    public FileManageSetting()
    {
        this.InitializeComponent();
    }



    protected override void OnLoaded()
    {
        GetLastBackupTime();
        _loading=true;
        AutoVersions.IsOn=StorageCare.AutoVersions;
        AutoSnapshots.IsOn=StorageCare.AutoSnapshots;
        AutoImages.IsOn=StorageCare.AutoImages;
        AutoVersions.IsEnabled=Verify.IsEnabled=Repair.IsEnabled=StorageCare.Entry!=null;
        if (!Verify.IsEnabled) Status.Text="固定入口维护仅适用于已安装的当前版本。";
        _loading=false;
        _ = RefreshAsync();
    }




    #region 数据文件夹



    /// <summary>
    /// 修改数据文件夹
    /// </summary>
    /// <returns></returns>
    [RelayCommand]
    private async Task ChangeUserDataFolderAsync()
    {
        await new ContentDialog
        {
            Title = "Starward Plus",
            Content = $"Starward Plus 使用独立的数据目录。安装版在首次安装时选择资源位置，以后更新和重装会继续引用它；移动程序文件夹不会移动该位置。请保留原数据目录。\n\n当前资源目录：\n{PlusIdentity.Paths.Root}",
            CloseButtonText = Lang.Common_Cancel,
            XamlRoot = this.XamlRoot,
        }.ShowWithMotionAsync();
    }

    /// <summary>
    /// 打开数据文件夹
    /// </summary>
    /// <returns></returns>
    [RelayCommand]
    private async Task OpenUserDataFolderAsync()
    {
        try
        {
            if (Directory.Exists(AppConfig.UserDataFolder))
            {
                await Launcher.LaunchUriAsync(new Uri(AppConfig.UserDataFolder));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Open user data folder");
        }
    }


    /// <summary>
    /// 删除所有设置
    /// </summary>
    /// <returns></returns>
    [RelayCommand]
    private async Task DeleteAllSettingAsync()
    {
        try
        {
            var dialog = new ContentDialog
            {
                Title = Lang.SettingPage_DeleteAllSettings,
                // 删除完成后，将自动重启软件。
                Content = Lang.SettingPage_AfterDeletingTheSoftwareWillBeRestartedAutomatically,
                PrimaryButtonText = Lang.Common_Delete,
                SecondaryButtonText = Lang.Common_Cancel,
                DefaultButton = ContentDialogButton.Secondary,
                XamlRoot = this.XamlRoot,
            };
            var result = await dialog.ShowWithMotionAsync();
            if (result == ContentDialogResult.Primary)
            {
                AppConfig.DeleteAllSettings();
                AppInstance.GetCurrent().UnregisterKey();
                Process.Start(new ProcessStartInfo(AppConfig.StarwardExecutePath) { Arguments = PlusIdentity.ChildRootArgument });
                App.Current.Exit(true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Delete all setting");
        }

    }


    #endregion




    #region 备份数据库



    public string LastDatabaseBackupTime { get; set => SetProperty(ref field, value); }


    private void GetLastBackupTime()
    {
        try
        {
            if (DatabaseService.TryGetValue("LastBackupDatabase", out string? file, out DateTime time))
            {
                file = Path.Join(PlusIdentity.Paths.Backups, file);
                if (File.Exists(file))
                {
                    LastDatabaseBackupTime = $"{Lang.SettingPage_LastBackup}  {time:yyyy-MM-dd HH:mm:ss}";
                }
                else
                {
                    _logger.LogWarning("Last backup database file not found: {file}", file);
                }
            }
        }
        catch { }
    }



    [RelayCommand]
    private async Task BackupDatabaseAsync()
    {
        try
        {
            if (Directory.Exists(AppConfig.UserDataFolder))
            {
                var folder = PlusIdentity.Paths.Backups;
                Directory.CreateDirectory(folder);
                DateTime time = DateTime.Now;
                await Task.Run(() =>
                {
                    string file = Path.Combine(folder, $"StarwardDatabase_{time:yyyyMMdd_HHmmss}.db");
                    string archive = Path.ChangeExtension(file, ".7z");
                    DatabaseService.BackupDatabase(file);
                    new SharpSevenZipCompressor().CompressFiles(archive, file);
                    DatabaseService.SetValue("LastBackupDatabase", Path.GetFileName(archive), time);
                    File.Delete(file);
                });
                LastDatabaseBackupTime = $"{Lang.SettingPage_LastBackup}  {time:yyyy-MM-dd HH:mm:ss}";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Backup database");
            LastDatabaseBackupTime = ex.Message;
        }
    }



    [RelayCommand]
    private async Task OpenLastBackupDatabaseAsync()
    {
        try
        {
            if (DatabaseService.TryGetValue("LastBackupDatabase", out string? file, out DateTime time))
            {
                file = Path.Join(PlusIdentity.Paths.Backups, file);
                if (File.Exists(file))
                {
                    var item = await StorageFile.GetFileFromPathAsync(file);
                    var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(file));
                    var options = new FolderLauncherOptions
                    {
                        ItemsToSelect = { item }
                    };
                    await Launcher.LaunchFolderAsync(folder, options);
                }
                else
                {
                    _logger.LogWarning("Last backup database file not found: {file}", file);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Open last backup database");
        }
    }







    #endregion




    #region Log



    /// <summary>
    /// 打开日志文件夹
    /// </summary>
    /// <returns></returns>
    [RelayCommand]
    private async Task OpenLogFolderAsync()
    {
        try
        {
            if (File.Exists(AppConfig.LogFile))
            {
                var item = await StorageFile.GetFileFromPathAsync(AppConfig.LogFile);
                var options = new FolderLauncherOptions();
                options.ItemsToSelect.Add(item);
                await Launcher.LaunchFolderPathAsync(Path.GetDirectoryName(AppConfig.LogFile), options);
            }
            else
            {
                await Launcher.LaunchFolderPathAsync(PlusIdentity.Paths.Logs);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Open log folder");
        }
    }



    #endregion




    private bool _loading;
    private bool _busy;
    private List<StorageCare.Item> _items=[];

    private void PolicyChanged(object sender,RoutedEventArgs args)
    {
        if (_loading || !IsLoaded || sender is not ToggleSwitch toggle) return;
        if (!AppConfig.TrySetValue(toggle.IsOn,toggle.Name))
        {
            _loading=true;
            toggle.IsOn=!toggle.IsOn;
            _loading=false;
            InAppToast.MainWindow?.Warning("未能保存自动管理偏好。");
        }
    }

    private async void ShowBackups(object sender,RoutedEventArgs args)
    {
        try { await Launcher.LaunchFolderPathAsync(PlusIdentity.Paths.Backups); }
        catch (Exception e) { InAppToast.MainWindow?.Error(e); }
    }

    private async void CompressClicked(object sender,RoutedEventArgs args)
    {
        if (_busy) return;
        Compress.IsEnabled=false;
        try
        {
            var confirm=new ContentDialog { Title="压缩历史安装备份", XamlRoot=XamlRoot,
                Content="保留最新一份原始备份。其余可识别的安装前备份（含早期安装器创建的备份）将逐一压缩，解压校验一致后替换为 Snapshot.zip。手动备份和待确认备份会跳过。",
                PrimaryButtonText="压缩",CloseButtonText="取消",DefaultButton=ContentDialogButton.Close };
            if (await confirm.ShowWithMotionAsync()!=ContentDialogResult.Primary) return;
            CareMessage.Text="正在压缩并逐个校验备份…";
            Review.IsEnabled=Rescan.IsEnabled=false;
            var result=await Task.Run(()=>StorageCare.CompressSnapshots(PlusIdentity.Paths,true));
            CareMessage.Text=$"已压缩 {result.Count} 份，节省 {Size(result.Saved)}。"+(result.Failed>0?$" 有 {result.Failed} 份未完成，请保留原目录。":"");
        }
        catch (Exception ex) { CareMessage.Text=ex.Message; }
        finally { Compress.IsEnabled=true; if (IsLoaded) await RefreshAsync(); }
    }

    internal async Task ClearDiskCacheAsync()
    {
        var browser=new WebView2 { IsTabStop=false };
        WebHost.Children.Add(browser);
        try
        {
            await browser.EnsureCoreWebView2Async();
            await browser.CoreWebView2.Profile.ClearBrowsingDataAsync(
                Microsoft.Web.WebView2.Core.CoreWebView2BrowsingDataKinds.DiskCache);
        }
        finally { browser.Close(); WebHost.Children.Remove(browser); }
    }

    private async void ClearWebClicked(object sender,RoutedEventArgs args)
    {
        ClearWeb.IsEnabled=false;
        try
        {
            CareMessage.Text="正在清理网页磁盘缓存…";
            await ClearDiskCacheAsync();
            CareMessage.Text="已清理网页磁盘缓存，登录信息和站点数据已保留。";
            if (IsLoaded) await RefreshAsync();
        }
        catch (Exception ex) { CareMessage.Text="网页缓存清理未完成。"+ex.Message; }
        finally { ClearWeb.IsEnabled=true; }
    }

    private async void MaintainClicked(object sender,RoutedEventArgs args)
    {
        bool repair=ReferenceEquals(sender,Repair);
        Verify.IsEnabled=Repair.IsEnabled=false;
        Status.Text=repair?"正在检查快捷方式…":"正在逐项核对程序文件…";
        try
        {
            bool ok=await StorageCare.RunEntryAsync(repair?"--repair":"--verify-files "+PlusIdentity.Version);
            Status.Text=repair ? (ok?"已检查桌面和开始菜单。若任务栏仍显示旧图标，请从开始菜单重新固定。":"部分入口无法更新，请检查是否有同名快捷方式或重新固定。")
                : (ok?"程序文件与安装清单一致。":"程序文件缺失或被修改，请重新运行安装包修复。");
        }
        catch(Exception e) { Status.Text=e.Message; }
        finally { Verify.IsEnabled=Repair.IsEnabled=StorageCare.Entry!=null; }
    }

    private static string Size(long bytes) => bytes >= 1073741824 ? $"{bytes/1073741824d:N2} GiB" : $"{bytes/1048576d:N2} MiB";
    private async void ScanClicked(object sender,RoutedEventArgs args) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        if (_busy) return;
        _busy=true;
        Rescan.IsEnabled=Review.IsEnabled=false;
        Estimate.Text="正在检查可清理项目…";
        try
        {
            var summary=await Task.Run(()=>StorageCare.Scan());
            if (!IsLoaded) return;
            var sum=summary.Sizes.Sum();
            Total.Text="文件合计   "+Size(sum);
            string[] names=["程序文件","用户数据","缓存与壁纸","备份","网页数据与日志"];
            Windows.UI.Color[] colors=[ColorHelper.FromArgb(255,143,185,244),ColorHelper.FromArgb(255,144,209,190),
                ColorHelper.FromArgb(255,239,197,133),ColorHelper.FromArgb(255,188,169,236),ColorHelper.FromArgb(255,159,172,188)];
            Bar.Children.Clear();
            Bar.ColumnDefinitions.Clear();
            Legend.Children.Clear();
            for(int i=0;i<names.Length;i++)
            {
                var brush=new SolidColorBrush(colors[i]);
                Bar.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength((double)summary.Sizes[i]/Math.Max(1,sum),GridUnitType.Star)});
                var segment=new Border {Background=brush};
                Grid.SetColumn(segment,i);
                Bar.Children.Add(segment);
                var row=new Grid();
                row.Children.Add(new Border {Background=brush,Width=9,Height=9,CornerRadius=new CornerRadius(5),HorizontalAlignment=HorizontalAlignment.Left});
                row.Children.Add(new TextBlock {Text=names[i],Margin=new Thickness(20,0,0,0)});
                row.Children.Add(new TextBlock {Text=Size(summary.Sizes[i]),HorizontalAlignment=HorizontalAlignment.Right});
                Legend.Children.Add(row);
            }
            _items=summary.Items;
            Estimate.Text=(_items.Count==0?"暂无可安全清理的项目。":$"预计可清理 {Size(_items.Sum(x=>x.Bytes))}，确认前不会删除。")+
                (summary.Skipped>0?$" 已跳过 {summary.Skipped} 个无法确认的目录。":"");
            Review.IsEnabled=_items.Count>0;
            PlusMotion.Reveal(Bar,MotionPreferences.Duration(230,100),0,3);
        }
        catch(Exception e) { Estimate.Text="扫描未完成，未删除文件。"+e.Message; }
        finally { _busy=false; Rescan.IsEnabled=true; }
    }

    private async void ReviewClicked(object sender,RoutedEventArgs args)
    {
        try
        {
            var list=new StackPanel {Spacing=8};
            var choices=new List<CheckBox>();
            foreach(var group in _items.GroupBy(i=>i.Kind))
            {
                var box=new CheckBox { Content=$"{group.Key} · {group.Count()} 项   {Size(group.Sum(x=>x.Bytes))}",
                    IsChecked=group.Key is not (StorageCare.History or StorageCare.Wallpapers), Tag=group.Key };
                list.Children.Add(box);
                choices.Add(box);
                if (group.Key!=StorageCare.Images)
                    list.Children.Add(new TextBlock { Text=string.Join("\n",group.Select(i=>Path.GetFileName(i.Folder))),FontSize=12,Opacity=.8 });
            }
            list.Children.Add(new TextBlock {Text="历史备份来自早期安装器，未记录升级结果。请核对后再勾选。清理无法撤销，正在使用或已变化的文件会跳过。",TextWrapping=TextWrapping.Wrap});
            var dialog=new ContentDialog {Title="确认清理范围",Content=new ScrollViewer {Content=list,MaxHeight=340},
                PrimaryButtonText="清理所选",CloseButtonText="取消",DefaultButton=ContentDialogButton.Close,XamlRoot=XamlRoot};
            if (await dialog.ShowWithMotionAsync()!=ContentDialogResult.Primary) return;
            var selected=_items.Where(x=>choices.Any(b=>b.IsChecked==true && (string)b.Tag==x.Kind)).ToList();
            Review.IsEnabled=Rescan.IsEnabled=false;
            var removed=await Task.Run(()=>StorageCare.Clean(selected,true));
            await RefreshAsync();
            Estimate.Text="已清理 "+Size(removed)+"。 "+Estimate.Text;
        }
        catch(Exception e) { InAppToast.MainWindow?.Error(e); await RefreshAsync(); }
    }
}
