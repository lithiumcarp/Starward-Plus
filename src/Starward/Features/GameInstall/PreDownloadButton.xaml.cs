using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Starward.GameInstall;
using System.Windows.Input;


namespace Starward.Features.GameInstall;

[INotifyPropertyChanged]
public sealed partial class PreDownloadButton : UserControl
{



    public PreDownloadButton()
    {
        this.InitializeComponent();
        InitializeDownloadHover();
        Loaded += (_, _) => SubscribeDownloadLifecycle();
        Unloaded += (_, _) => { UnsubscribeDownloadLifecycle(); CloseProgressPopup(); };
    }





    public ICommand PredownloadCommand { get; set => SetProperty(ref field, value); }

    public RunnerState State { get; set { if (SetProperty(ref field, value)) { UpdateButtonState(); } } }

    public RunnerStep Step { get; set { if (SetProperty(ref field, value)) { UpdateButtonState(); } } }

    public bool IsPredownloadFinished { get; set { if (SetProperty(ref field, value)) { UpdateButtonState(); } } }

    public bool PointerOver { get; set => SetProperty(ref field, value); }

    public string? ProgressPercentText
    {
        get => IsPredownloadFinished || State == RunnerState.Finish ? "100%" : field;
        set => SetProperty(ref field, value);
    }

    public string? DownloadBytesText { get; set => SetProperty(ref field, value); }

    public string? DownloadSpeedText { get; set => SetProperty(ref field, value); }

    public string? RemainTimeText { get; set => SetProperty(ref field, value); }

    public string? ErrorMessage { get; set => SetProperty(ref field, value); }


    public bool IsButtonEnabled => !(IsPredownloadFinished || State is RunnerState.Finish);


    public string ButtonIcon => GetButtonIcon();

    public string GetButtonIcon()
    {
        if (IsPredownloadFinished || State is RunnerState.Finish)
        {
            // Download Icon
            return "\uEBD3";
        }
        if (PointerOver && State is RunnerState.Paused or RunnerState.Error or RunnerState.Queue)
        {
            // Play Icon
            return "\uF5B0";
        }
        else if (PointerOver && State is RunnerState.Running)
        {
            // Pause Icon
            return "\uE62E";
        }
        else
        {
            // Download Icon
            return "\uEBD3";
        }
    }


    public string ButtonText => GetButtonText();

    public string GetButtonText()
    {
        if (IsPredownloadFinished || State is RunnerState.Finish)
        {
            // 完成标志优先于任务状态，避免完成瞬间仍显示运行/清理状态。
            return Lang.DownloadGamePage_Finished;
        }
        if (State is RunnerState.Stop)
        {
            // 预下载
            return Lang.LauncherPage_PreInstall;
        }
        if (State is RunnerState.Queue)
        {
            // 排队中
            return Lang.StartGameButton_InQueue;
        }
        if (State is RunnerState.Running)
        {
            if (Step is RunnerStep.Cleaning)
            {
                // 预下载的清理阶段已无进度，按键固定显示 100%。
                return "100%";
            }
            if (Step is RunnerStep.Downloading)
            {
                // 下载阶段按键只显示百分比，完整阶段信息显示在浮层。
                return ProgressPercentText ?? "";
            }
            string phase = GameInstallProgressDisplay.GetPhaseText(State, Step);
            return string.IsNullOrEmpty(ProgressPercentText) ? phase : $"{phase} {ProgressPercentText}";
        }
        if (State is RunnerState.Paused)
        {
            // 已暂停
            return Lang.DownloadGamePage_Paused;
        }
        if (State is RunnerState.Error)
        {
            // 出错了
            return Lang.Common_Error;
        }
        return "";
    }


    public string InstallStateText
    {
        get => IsPredownloadFinished || State is RunnerState.Finish ? Lang.PreDownloadButton_PreInstallFinished : field;
        set => SetProperty(ref field, value);
    }



    private void Grid_Root_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        PointerOver = true;
        UpdateButtonState();
        if (IsPredownloadFinished || State is not RunnerState.Stop)
        {
            OpenProgressPopup();
        }
    }



    private void Grid_Root_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        PointerOver = false;
        UpdateButtonState();
        CheckDownloadHover();
    }



    private void UpdateButtonState()
    {
        OnPropertyChanged(nameof(IsButtonEnabled));
        OnPropertyChanged(nameof(ButtonIcon));
        OnPropertyChanged(nameof(ButtonText));
        OnPropertyChanged(nameof(InstallStateText));
        OnPropertyChanged(nameof(InstallOperationText));
        OnPropertyChanged(nameof(InstallStepPhaseText));
        OnPropertyChanged(nameof(ProgressRingValue));
        OnPropertyChanged(nameof(ProgressPercentText));
        OnPropertyChanged(nameof(InstallProgressIsIndeterminate));
        if (!HasDownloadInfo) CloseProgressPopup();
    }



    public void UpdateGameInstallTaskState(GameInstallProgress task)
    {
        UpdateTelemetry(task);
        if (!ShouldUpdateDownloadDisplay(task)) return;
        State = task.State;
        Step = task.Step;
        InstallStateText = GameInstallProgressDisplay.GetOperationPhaseText(task);

        bool hasPercent = GameInstallProgressDisplay.TryGetPercent(task, out double percent);
        _progressValue = hasPercent ? percent : 0;
        InstallProgressIsIndeterminate = task.State == RunnerState.Running && !hasPercent;
        OnPropertyChanged(nameof(ProgressRingValue));
        ProgressPercentText = hasPercent ? GameInstallProgressDisplay.ToPercentText(percent) : null;
        var phase = GameInstallProgressDisplay.GetPhaseText(task.State, task.Step);
        var stepText = GameInstallProgressDisplay.GetStepText(task);
        _stepPhase = string.IsNullOrWhiteSpace(stepText) ? phase : $"{stepText} · {phase}";
        OnPropertyChanged(nameof(InstallStepPhaseText));

        DownloadBytesText = null;
        DownloadSpeedText = null;
        RemainTimeText = null;
        ErrorMessage = null;
        InstallBytesText = null;
        HardLinkBytesText = null;

        if (task.ProgressDisplay.HasFlag(ProgressDisplay.NetworkBytes))
        {
            DownloadBytesText = GameInstallProgressDisplay.ToBytesText(task.NetworkFinishedBytes, task.NetworkTotalBytes);
        }
        if (task.State is RunnerState.Running
            && task.Step is RunnerStep.Downloading or RunnerStep.Patching
            && task.ProgressDisplay.HasFlag(ProgressDisplay.NetworkSpeed))
        {
            DownloadSpeedText = GameInstallProgressDisplay.ToSpeedText(task.NetworkDownloadSpeed);
        }
        if (task.State is RunnerState.Running
            && task.Step is RunnerStep.Downloading
            && task.ProgressDisplay.HasFlag(ProgressDisplay.NetworkSpeed))
        {
            RemainTimeText = GameInstallProgressDisplay.ToRemainTimeText(task.RemainTimeSeconds);
        }
        if (task.State is RunnerState.Error)
        {
            ErrorMessage = string.IsNullOrWhiteSpace(task.ErrorMessage) ? Lang.DownloadGamePage_UnknownError : task.ErrorMessage;
        }

        if (task.ProgressDisplay.HasFlag(ProgressDisplay.StorageBytes))
        {
            InstallBytesText = GameInstallProgressDisplay.ToBytesText(task.StorageFinishedBytes, task.StorageTotalBytes);
            InstallBytesLabel = task.Step == RunnerStep.Verifying ? Lang.StartGameButton_Verify : "资源处理";
        }
        if (task.HardLinkBytes > 0) HardLinkBytesText = GameInstallProgressDisplay.FormatBytes(task.HardLinkBytes);

        UpdateButtonState();
    }

    private double _progressValue;
    private string _stepPhase = "";
    public string InstallOperationText => Lang.LauncherPage_PreInstall;
    public string InstallStepPhaseText => IsPredownloadFinished || State == RunnerState.Finish
        ? Lang.PreDownloadButton_PreInstallFinished : _stepPhase;
    public double ProgressRingValue => IsPredownloadFinished || State == RunnerState.Finish ? 100 : _progressValue;
    public bool InstallProgressIsIndeterminate
    {
        get => !IsPredownloadFinished && State != RunnerState.Finish && field;
        set => SetProperty(ref field, value);
    }
    public bool CanShowDownloadDetails => _latestTask is not null;
    public string? InstallBytesText { get; set => SetProperty(ref field, value); }
    public string? InstallBytesLabel { get; set => SetProperty(ref field, value); }
    public string? HardLinkBytesText { get; set => SetProperty(ref field, value); }





}
