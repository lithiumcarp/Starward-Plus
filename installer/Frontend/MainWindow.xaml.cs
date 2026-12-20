using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace StarwardPlus.Installer;

public partial class MainWindow : Window
{
    private readonly EngineSession engine = new();
    private EngineSnapshot snapshot = new();
    private InstalledCopy? selected;
    private InstallRequest? installedRequest;
    private bool english = !CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
    private bool busy = true, changingCopy, success;
    private int page;
    private readonly System.Windows.Threading.DispatcherTimer logTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string T(string zh, string en) => english ? en : zh;

    public MainWindow()
    {
        InitializeComponent();
        engine.English = english;
        // Keep the window usable on a small screen or high DPI display.
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 24);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 24);
        MinWidth = Math.Min(MinWidth, Width);
        MinHeight = Math.Min(MinHeight, Height);
        logTimer.Tick += (_, _) => { if (LogExpander.IsExpanded) RefreshLog(); };
        Loaded += async (_, _) =>
        {
            ApplyLanguage();
            try { await engine.InitializeAsync(); await DetectAsync(); }
            catch (Exception error) { SetError(error.Message); DetectionTitle.Text = T("暂时无法完成检测", "Detection could not finish"); }
            finally { SetBusy(false); }
        };
        Closing += OnClosing;
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape && LicenseOverlay.Visibility == Visibility.Visible) { CloseLicense_Click(this, new RoutedEventArgs()); e.Handled = true; } };
        Closed += (_, _) => { logTimer.Stop(); engine.Dispose(); };
    }

    private void ApplyLanguage()
    {
        LanguageButton.Content = english ? "中文" : "EN";
        VersionLabel.Text = App.ProductVersion;
        BrandHeading.Text = T("下一段旅程，\n从这里开始。", "Your next journey\nstarts here.");
        BrandSubtitle.Text = T("让喜爱的游戏，\n拥有更舒适的开始。", "A thoughtful home\nfor the games you love.");
        IndependentLabel.Text = T("独立安装 · 数据持续保留", "Independent installation · Persistent data");
        BrowseCopy.Content = T("查找其他 Plus 副本", "Find another Plus copy");
        Rescan.Content = T("重新检测", "Scan again");
        ProgramLabel.Text = T("程序安装位置", "Application folder");
        DataLabel.Text = T("数据与资源位置", "Data and resource folder");
        BrowseProgram.Content = BrowseData.Content = T("浏览…", "Browse…");
        ShortcutCheck.Content = T("创建桌面快捷方式", "Create a desktop shortcut");
        ImportCheck.Content = T("导入原版 Starward 的兼容数据", "Import compatible Starward data");
        ImportExplanation.Text = T("可导入已验证的游戏时长、抽卡记录、部分设置和兼容资源。再次导入时自动跳过已有记录，只补充新增内容；Plus 中已有的设置与资源优先保留。", "Import validated playtime, warp history, selected preferences and compatible resources. Repeated imports skip existing records and add only new items. Existing Plus preferences and resources take priority.");
        BrowseOriginal.Content = T("选择原版数据目录…", "Choose original data folder…");
        LicenseCheck.Content = T("我已阅读并同意开源许可证", "I have read and accept the open-source license");
        LicenseButton.Content = T("阅读 MIT 开源许可证", "Read the MIT license");
        CloseLicense.Content = T("返回安装界面", "Back to setup");
        WaitHint.Text = T("安装期间请保持此窗口打开。数据备份与导入需要一些时间。", "Keep this window open during installation. Backup and import may take a moment.");
        LogExpander.Header = T("查看安装详情", "Installation details");
        OpenData.Content = T("打开数据资源目录", "Open data folder");
        OpenLog.Content = T("查看安装日志", "Open installation log");
        UpdateCopyDetails();
        ShowPage(page, false);
    }

    private async Task DetectAsync(string? folder = null, string? original = null)
    {
        DetectionTitle.Text = T("正在检测本地安装…", "Checking local installations…");
        var found = await engine.DiscoverAsync(folder, original);
        snapshot = found;
        changingCopy = true;
        CopyChoice.ItemsSource = snapshot.Copies;
        CopyChoice.SelectedIndex = snapshot.Selected >= 0 && snapshot.Selected < snapshot.Copies.Length ? snapshot.Selected : (snapshot.Copies.Length > 0 ? 0 : -1);
        selected = CopyChoice.SelectedItem as InstalledCopy;
        CopyChoice.Visibility = snapshot.Copies.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        changingCopy = false;
        SetCopyPaths();
        OriginalPath.Text = snapshot.OriginalSource;
        ImportCheck.IsChecked = false;
        UpdateCopyDetails();
        ShowPage(page, false);
        SetError("");
    }

    private void SetCopyPaths()
    {
        ProgramPath.Text = selected?.ProgramDir ?? snapshot.DefaultProgram;
        DataPath.Text = selected is { DataDir.Length: > 0 } ? selected.DataDir : snapshot.DefaultData;
        if (selected is { IsPortable: true, DataDir.Length: > 0 })
        {
            string program = Path.GetFullPath(selected.ProgramDir).TrimEnd('\\') + '\\';
            string data = Path.GetFullPath(selected.DataDir).TrimEnd('\\') + '\\';
            if (program.StartsWith(data, StringComparison.OrdinalIgnoreCase) || data.StartsWith(program, StringComparison.OrdinalIgnoreCase))
                ProgramPath.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Starward Plus");
        }
        bool locked = selected is { DataDir.Length: > 0 };
        DataPath.IsReadOnly = locked;
        BrowseData.IsEnabled = !locked && !busy;
        bool programLocked = selected is { IsPortable: false };
        ProgramPath.IsReadOnly = programLocked;
        BrowseProgram.IsEnabled = !programLocked && !busy;
        ShortcutCheck.IsChecked = false;
        ShortcutCheck.Visibility = selected is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private string ActionLabel => selected is null ? T("安装", "Install") : (selected.Version == snapshot.Version || selected.ExePath.Length == 0 ? T("修复", "Repair") : T("升级", "Upgrade"));
    private bool ReuseLocations => selected is { IsPortable: false, DataDir.Length: > 0 };

    private void UpdateCopyDetails()
    {
        DetectionTitle.Text = selected is null ? T("准备首次安装", "Ready for a fresh installation") : T("已找到 Starward Plus", "Starward Plus found");
        DetectionDetail.Text = selected is null
            ? T("安装程序与数据资源可分别存放。后续更新将继续使用你选择的数据位置。", "Choose separate locations for the application and its data. Future updates will reuse your data location.")
            : selected.ProgramDir;
        VersionComparison.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
        CurrentVersionLabel.Text = selected?.Version is { Length: > 0 } version ? version : T("已有副本", "Existing copy");
        TargetVersionLabel.Text = snapshot.Version;
        bool original = snapshot.OriginalSource.Length > 0 || snapshot.OriginalProgram.Length > 0;
        OriginalTitle.Text = original ? T("已找到原版 Starward", "Original Starward found") : T("原版 Starward 数据迁移", "Bring your Starward data");
        OriginalDetail.Text = original ? T("稍后可以选择导入兼容数据。原版程序和数据保留在原位置。", "You can choose to import compatible data later. The original application and data stay in place.") : T("尚未自动识别到原版，稍后仍可手动选择数据目录。", "No original copy was detected. You can still choose its data folder manually.");
        DataHint.Text = selected is { DataDir.Length: > 0 }
            ? T("沿用已有资源目录。更新与卸载均保留这里的数据。", "Keep the existing data location. Updates and uninstallation retain these files.")
            : T("保存设置、记录、壁纸和备份。后续更新沿用此位置，卸载保留数据。", "Stores settings, history, wallpapers and backups. Updates reuse this location; uninstalling keeps the data.");
        FolderSummary.Text = selected is null ? T(@"可选择同一父目录（如 D:\123），将分别创建 Starward Plus 和 Starward Plus Data 子文件夹。下一步可核对完整路径。", "You may use the same parent. Setup creates separate Starward Plus and Starward Plus Data folders. Review the final paths on the next page.") : T("已有桌面快捷方式将继续使用，安装前会检查并备份关键数据。", "Existing desktop shortcuts are kept. Important data is checked and backed up before installation.");
    }

    private void ShowPage(int value, bool animate = true)
    {
        page = value;
        PageScroll.ScrollToTop();
        var pages = new FrameworkElement[] { OverviewPage, FoldersPage, ImportPage, ProgressPage, ResultPage };
        for (int i = 0; i < pages.Length; i++) pages[i].Visibility = i == page ? Visibility.Visible : Visibility.Collapsed;
        Heading.Text = page switch
        {
            0 => T("欢迎，准备出发。", "Make yourself at home."),
            1 => T("为旅程安排空间。", "A place for everything."),
            2 => T("带上熟悉的记录。", "Bring your history along."),
            3 => T("正在为你准备。", "Getting things ready."),
            _ => success ? T("一切就绪，出发吧。", "All set. Enjoy the journey.") : T("安装尚未完成。", "Setup did not finish.")
        };
        Subtitle.Text = page switch
        {
            0 => T("先确认本地状态，再选择适合你的安装方式。", "Review your local installation before getting started."),
            1 => T("程序与数据各有归处，今后的更新也能安心接续。", "Separate application and data folders make future updates simpler."),
            2 => T("迁移完全可选。确认以下选项后即可继续。", "Importing is optional. Review your choices before continuing."),
            3 => T("安装进度由实际操作报告。", "Progress follows the actual installation stages."),
            _ => success ? T("你的游戏，即将拥有新的开始。", "A new home for your games is ready.") : T("查看下方说明，调整后可以重新尝试。", "Review the details below, then adjust your choices and retry.")
        };
        if (page == 2)
            ReadySummary.Text = $"{ActionLabel} Starward Plus {snapshot.Version}\n{T("程序", "Application")}  {ProgramPath.Text}\n{T("资源", "Data")}  {DataPath.Text}";
        BackButton.Content = page == 0 ? T("取消", "Cancel") : T("上一步", "Back");
        BackButton.Visibility = page is 3 or 4 ? Visibility.Collapsed : Visibility.Visible;
        NextButton.Content = page switch { 2 => ActionLabel + " Starward Plus", 3 => T("正在安装…", "Installing…"), 4 => success ? T("启动 Starward Plus", "Launch Starward Plus") : T("返回检查", "Review and retry"), _ => T("继续", "Continue") };
        int activeStep = Math.Min(page, 2);
        StepOne.Text = "01   " + T("确认安装", "Review installation");
        StepTwo.Text = "02   " + T("选择位置", "Choose locations");
        StepTwo.Visibility = ReuseLocations ? Visibility.Collapsed : Visibility.Visible;
        StepThree.Text = (ReuseLocations ? "02   " : "03   ") + T("准备就绪", "Get ready");
        var steps = new[] { StepOne, StepTwo, StepThree };
        for (int i = 0; i < steps.Length; i++) steps[i].Foreground = new SolidColorBrush(i == activeStep ? Color.FromRgb(220, 232, 255) : Color.FromRgb(130, 151, 181));
        SetBusy(busy);
        if (animate && SystemParameters.ClientAreaAnimation)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            PageContent.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(230)));
            var offset = new TranslateTransform();
            PageContent.RenderTransform = offset;
            offset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease });
        }
        if (page == 1) ProgramPath.Focus();
        if (page == 2) ImportCheck.Focus();
    }

    private void SetBusy(bool value)
    {
        busy = value;
        NextButton.IsEnabled = !busy && snapshot.Version.Length > 0 && (page != 2 || LicenseCheck.IsChecked == true);
        BackButton.IsEnabled = !busy;
        BrowseCopy.IsEnabled = Rescan.IsEnabled = CopyChoice.IsEnabled = LanguageButton.IsEnabled = !busy;
        ProgramPath.IsEnabled = DataPath.IsEnabled = !busy;
        BrowseProgram.IsEnabled = !busy && !ProgramPath.IsReadOnly;
        BrowseData.IsEnabled = !busy && !DataPath.IsReadOnly;
        ImportCheck.IsEnabled = BrowseOriginal.IsEnabled = ShortcutCheck.IsEnabled = LicenseCheck.IsEnabled = !busy;
        CloseButton.IsEnabled = !engine.IsInstalling;
    }

    private void SetError(string message)
    {
        ErrorText.Text = message;
        ErrorBox.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
    private InstallRequest Request() => new(ProgramPath.Text.Trim(), DataPath.Text.Trim(), selected, ShortcutCheck.IsChecked == true, ImportCheck.IsChecked == true, OriginalPath.Text);
    // Before the optional-import page, only validate locations. A disconnected source
    // must not prevent reaching the controls used to change or disable that source.
    private Task<string> ValidateLocationsAsync() => engine.ValidateAsync(Request() with { Import = false });

    private async void Next_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        SetError("");
        SetBusy(true);
        try
        {
            if (page == 0)
            {
                if (ReuseLocations)
                {
                    string error = await ValidateLocationsAsync();
                    if (error.Length > 0) { SetError(error); return; }
                    ShowPage(2);
                }
                else ShowPage(1);
                return;
            }
            if (page == 1)
            {
                if (selected is null)
                {
                    var program = EngineProtocol.Destination(ProgramPath.Text, snapshot.DefaultProgram, false);
                    var data = EngineProtocol.Destination(DataPath.Text, snapshot.DefaultData, true);
                    ProgramPath.Text = program;
                    DataPath.Text = data;
                }
                string error = await ValidateLocationsAsync();
                if (error.Length > 0) { SetError(error); return; }
                ShowPage(2); return;
            }
            if (page == 2)
            {
                if (LicenseCheck.IsChecked != true) return;
                var request = Request();
                string error = await engine.ValidateAsync(request);
                if (error.Length > 0) { SetError(error); return; }
                installedRequest = request;
                ShowPage(3);
                StageLabel.Text = T("正在检查安装条件", "Checking installation requirements");
                ProgressDetail.Text = T("即将开始，请稍候…", "Starting shortly…");
                InstallProgress.IsIndeterminate = true;
                logTimer.Start();
                // engine.IsInstalling becomes true before the first await; closure is then blocked.
                var pending = engine.InstallAsync(request, DisplayProgress);
                CloseButton.IsEnabled = false;
                var result = await pending;
                logTimer.Stop();
                RefreshLog();
                success = EngineProtocol.IsSuccessful(result.ExitCode, result.Status);
                ResultTitle.Text = success ? T("Starward Plus 已就绪", "Starward Plus is ready") : T("未完成本次安装", "Installation did not complete");
                ResultDetail.Text = success
                    ? $"{T("数据资源位置", "Data folder")}\n{result.Status!.DataDir}\n\n{result.Status.ImportSummary}"
                    : (result.Status?.Stage == "error" ? result.Status.Message : T("安装引擎未成功完成，请查看安装日志。退出码：", "The installation engine did not finish. See the log. Exit code: ") + result.ExitCode);
                OpenData.Visibility = success ? Visibility.Visible : Visibility.Collapsed;
                OpenLog.Visibility = engine.LogPath.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                ShowPage(4);
                return;
            }
            if (page == 4 && success)
            {
                var request = installedRequest ?? throw new IOException("Missing installed location.");
                string application = Path.Combine(request.ProgramDir, "StarwardPlus.Launch.exe");
                Process.Start(new ProcessStartInfo(application) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(application)! });
                FinishAndClose();
            }
            else if (page == 4) { ShowPage(ReuseLocations ? 0 : 1); }
        }
        catch (Exception error)
        {
            logTimer.Stop();
            if (page == 3) { success = false; ResultTitle.Text = T("安装暂时无法继续", "Setup could not continue"); ResultDetail.Text = error.Message; OpenData.Visibility = Visibility.Collapsed; OpenLog.Visibility = engine.LogPath.Length > 0 ? Visibility.Visible : Visibility.Collapsed; ShowPage(4); }
            else SetError(error.Message);
        }
        finally { SetBusy(false); }
    }

    private void DisplayProgress(EngineStatus status)
    {
        // "complete" is not displayed as success until the process also exits successfully.
        StageLabel.Text = status.Stage == "complete" ? T("正在完成最后检查", "Finishing final checks") : status.Message;
        InstallProgress.IsIndeterminate = status.Percent < 0;
        if (status.Percent >= 0) InstallProgress.Value = Math.Min(100, Math.Max(0, status.Percent));
        ProgressDetail.Text = status.Stage == "installing" && status.Percent >= 0 ? T("程序文件  ", "Application files  ") + status.Percent + "%" : T("请稍候，完成后将自动进入下一步。", "Please wait. Setup continues automatically.");
    }
    private void Back_Click(object sender, RoutedEventArgs e) { if (busy) return; SetError(""); if (page == 0) Close(); else ShowPage(page == 2 && ReuseLocations ? 0 : page - 1); }
    private void CopyChoice_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (changingCopy || !IsLoaded || busy) return; selected = CopyChoice.SelectedItem as InstalledCopy; SetCopyPaths(); UpdateCopyDetails(); ShowPage(page, false); }
    private string? PickFolder(string title, string? current = null)
    {
        try { return FolderPicker.Show(this, title, current); }
        catch (Exception error) { SetError(error.Message); return null; }
    }
    private void BrowseProgram_Click(object sender, RoutedEventArgs e) { var folder = PickFolder(T("选择程序位置", "Choose application folder"), ProgramPath.Text); if (folder is not null) ProgramPath.Text = folder; }
    private void BrowseData_Click(object sender, RoutedEventArgs e) { var folder = PickFolder(T("选择数据资源位置", "Choose data folder"), DataPath.Text); if (folder is not null) DataPath.Text = folder; }
    private async Task RunDetectionAsync(string? folder = null, string? original = null)
    {
        SetBusy(true); SetError("");
        try { await DetectAsync(folder, original); }
        catch (Exception error) { SetError(error.Message); UpdateCopyDetails(); }
        finally { SetBusy(false); }
    }
    private async void BrowseCopy_Click(object sender, RoutedEventArgs e) { var folder = PickFolder(T("选择已有 Plus 程序目录", "Choose an existing Plus folder")); if (folder is not null) await RunDetectionAsync(folder); }
    private async void Rescan_Click(object sender, RoutedEventArgs e) => await RunDetectionAsync();
    private async void BrowseOriginal_Click(object sender, RoutedEventArgs e)
    {
        var folder = PickFolder(T("选择包含 StarwardDatabase.db 的原版目录", "Choose the original folder containing StarwardDatabase.db"), OriginalPath.Text);
        if (folder is null) return;
        if (!File.Exists(Path.Combine(folder, "StarwardDatabase.db"))) { SetError(T("此目录未找到原版 StarwardDatabase.db，请选择数据库所在目录。", "StarwardDatabase.db was not found. Choose the folder containing the original database.")); return; }
        // Check source discovery without changing the selected Plus copy or user-edited destinations.
        SetBusy(true);
        try { var found = await engine.DiscoverAsync(selected?.ProgramDir, folder); snapshot = found; OriginalPath.Text = found.OriginalSource; ImportCheck.IsChecked = false; SetError(""); }
        catch (Exception error) { SetError(error.Message); }
        finally { SetBusy(false); }
    }
    private void License_Changed(object sender, RoutedEventArgs e) { if (IsLoaded) SetBusy(busy); }
    private void ImportCheck_Changed(object sender, RoutedEventArgs e) { if (IsLoaded && ImportCheck.IsChecked == true && OriginalPath.Text.Length == 0) SetError(T("请先选择原版数据目录，或取消导入后继续。", "Choose an original data folder first, or turn off importing.")); else if (IsLoaded) SetError(""); }
    private void License_Click(object sender, RoutedEventArgs e)
    {
        using var input = Assembly.GetExecutingAssembly().GetManifestResourceStream("Installer.License")!;
        using var reader = new StreamReader(input);
        LicenseText.Text = reader.ReadToEnd();
        LicenseOverlay.Visibility = Visibility.Visible;
        RightPanel.IsEnabled = false;
        LicenseText.Focus();
    }
    private void CloseLicense_Click(object sender, RoutedEventArgs e) { LicenseOverlay.Visibility = Visibility.Collapsed; RightPanel.IsEnabled = true; LicenseButton.Focus(); }
    private void Logs_Expanded(object sender, RoutedEventArgs e) => RefreshLog();
    private void RefreshLog() { LogText.Text = engine.ReadLogTail(); LogText.ScrollToEnd(); }
    private void OpenData_Click(object sender, RoutedEventArgs e) { try { if (installedRequest is not null) Process.Start(new ProcessStartInfo("explorer.exe") { Arguments = EngineSession.Quote(installedRequest.DataDir), UseShellExecute = true }); } catch (Exception error) { SetError(error.Message); } }
    private void OpenLog_Click(object sender, RoutedEventArgs e) { try { if (File.Exists(engine.LogPath)) Process.Start(new ProcessStartInfo("notepad.exe") { Arguments = EngineSession.Quote(engine.LogPath), UseShellExecute = true }); } catch (Exception error) { SetError(error.Message); } }
    private void Language_Click(object sender, RoutedEventArgs e) { english = !english; engine.English = english; ApplyLanguage(); }
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void FinishAndClose() { SetBusy(false); Close(); }
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (engine.IsInstalling || busy) { e.Cancel = true; SetError(T("正在处理，请等待当前操作结束。", "Please wait for the current operation to finish.")); }
    }
}
