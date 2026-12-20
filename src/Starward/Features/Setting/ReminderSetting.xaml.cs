using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Starward.Core;
using Starward.Features.GameRecord.DailyNote;
using Starward.Helpers;

namespace Starward.Features.Setting;

public sealed partial class ReminderSetting : PageBase
{
    private static readonly (string Key, string Resource, string Task, string? Dispatch)[] Games =
    [
        (GameBiz.hk4e, "原粹树脂", "每日委托", "探索派遣"),
        (GameBiz.hkrpg, "开拓力", "每日实训", "委托派遣"),
        (GameBiz.nap, "电量", "今日活跃度", null),
        (GameBiz.bh3, "体力", "每日历练值", null)
    ];

    private bool _loading;
    private ReminderOptions _saved = new();

    public ReminderSetting()
    {
        InitializeComponent();
        Game.SelectionChanged += (_, _) => LoadGame();
        foreach (var toggle in new[] { EnabledSwitch, FullAlert, TaskAlert, DispatchAlert, GamingMute, NightMute })
            toggle.Toggled += (_, _) => Save();
        foreach (var time in new[] { TaskAt, QuietFrom, QuietUntil })
            time.TimeChanged += (_, _) => Save();
        LeadMinutes.ValueChanged += (_, _) => Save();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Game.SelectedIndex = Math.Max(0, Array.FindIndex(Games, item => item.Key == e.Parameter as string));
    }

    private void LoadGame()
    {
        if (Game.SelectedIndex < 0) return;
        var game = Games[Game.SelectedIndex];
        _saved = ReminderOptions.Read(game.Key);
        Heading.Text = $"{((ComboBoxItem)Game.SelectedItem).Content} · 提醒";
        ResourceTitle.Text = game.Resource + "回满";
        TaskTitle.Text = game.Task + "未完成";
        DispatchTitle.Text = game.Dispatch + "完成";
        DispatchPanel.Visibility = game.Dispatch == null ? Visibility.Collapsed : Visibility.Visible;
        Notice.Visibility = Visibility.Collapsed;
        Restore();
        if (IsLoaded)
        {
            Scroll.ChangeView(null, 0, null, true);
            PlusMotion.Reveal(Options, MotionPreferences.Duration(200, 95), 0, 7);
        }
    }

    private void Restore()
    {
        _loading = true;
        try
        {
            EnabledSwitch.IsOn = _saved.Enabled;
            FullAlert.IsOn = _saved.Resource;
            LeadMinutes.Value = _saved.Lead;
            TaskAlert.IsOn = _saved.Tasks;
            TaskAt.Time = TimeSpan.FromMinutes(_saved.Daily);
            DispatchAlert.IsOn = _saved.Expedition;
            GamingMute.IsOn = _saved.Gaming;
            NightMute.IsOn = _saved.Night;
            QuietFrom.Time = TimeSpan.FromMinutes(_saved.From);
            QuietUntil.Time = TimeSpan.FromMinutes(_saved.Until);
            Describe();
        }
        finally { _loading = false; }
    }

    private void Describe()
    {
        EnabledHint.Text = EnabledSwitch.IsOn ? "仅对当前游戏生效，修改后自动保存。" : "提醒已关闭。下方设置会自动保存，开启后生效。";
        LeadMinutes.IsEnabled = FullAlert.IsOn;
        TaskAt.IsEnabled = TaskAlert.IsOn;
        QuietFrom.IsEnabled = QuietUntil.IsEnabled = NightMute.IsOn;
        LeadHint.Text = _saved.Lead == 0 ? "预计回满时提醒。也可以提前 1–180 分钟收到提醒。"
            : $"预计 20:00 回满时，{DateTime.Today.AddHours(20).AddMinutes(-_saved.Lead):HH:mm} 提醒你。填 0 表示回满时提醒。";
        QuietHint.Text = _saved.From > _saved.Until ? "静音至次日结束时间，期间的提醒不会补发。" : "每天在这段时间静音，期间的提醒不会补发。";
    }

    private void Save()
    {
        if (_loading || Game.SelectedIndex < 0) return;
        var options = new ReminderOptions(EnabledSwitch.IsOn, FullAlert.IsOn,
            double.IsNaN(LeadMinutes.Value) ? _saved.Lead : (int)Math.Round(LeadMinutes.Value),
            TaskAlert.IsOn, (int)TaskAt.Time.TotalMinutes, DispatchAlert.IsOn, GamingMute.IsOn, NightMute.IsOn,
            (int)QuietFrom.Time.TotalMinutes, (int)QuietUntil.Time.TotalMinutes);
        bool invalid = options.Night && options.From == options.Until;
        if (invalid || options.Lead is < 0 or > 180 || !options.Save(Games[Game.SelectedIndex].Key))
        {
            Restore();
            Notice.Text = invalid ? "静音的开始和结束时间不能相同，已恢复上次设置。" : "保存失败，已恢复上次设置。";
            Notice.Visibility = Visibility.Visible;
            InAppToast.MainWindow?.Warning(Notice.Text);
            return;
        }
        Notice.Visibility = Visibility.Collapsed;
        bool changed = _saved.Enabled != options.Enabled;
        _saved = options;
        Restore();
        if (changed) PlusMotion.Reveal(Details, MotionPreferences.Duration(170, 85), 0, 5);
    }
}
