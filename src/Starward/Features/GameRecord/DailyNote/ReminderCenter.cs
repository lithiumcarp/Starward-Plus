using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Starward.Core;
using Starward.Features.Passport;
using Starward.Helpers;
using Starward.Features.Database;

namespace Starward.Features.GameRecord.DailyNote;

// Runs on the main dispatcher. This scheduler has no API client or refresh path.
internal static class ReminderCenter
{
    private sealed record Entry(DailyNoteSnapshot Note, ServerRegion Region, ReminderOptions Options);
    private static readonly Dictionary<string, Entry> Tracked = [];
    private static readonly Dictionary<string,DateTimeOffset> LastPlay = [];
    private static readonly DispatcherTimer Timer = new() { Interval=TimeSpan.FromMinutes(1) };
    private static readonly Dictionary<string,(string Text,DateTimeOffset Sent)> Pending = [];
    private static DispatcherQueue? _dispatcher;
    private static bool _registered;

    static ReminderCenter() => Timer.Tick += (_,_)=>Check();

    internal static bool CanEstimate(DailyNoteSnapshot note) =>
        !LastPlay.TryGetValue(note.Role.GameBiz ?? "",out var played) || note.Updated>played;

    internal static void GamesChanged(RunningSession[] sessions)
    {
        foreach (var session in sessions)
        {
            LastPlay[session.Biz]=DateTimeOffset.Now;
            Forget(session.Biz);
        }
    }

    internal static void Forget(string biz)
    {
        Tracked.Remove(biz);
        Pending.Remove(biz);
        if (Tracked.Count==0) Timer.Stop();
    }

    internal static void ForgetGame(string game)
    {
        foreach (var biz in Tracked.Keys.Where(x => new GameBiz(x).Game == game).ToArray())
            Forget(biz);
    }

    internal static void Reapply(DailyNoteSnapshot note)
    {
        var biz = new GameBiz(note.Role.GameBiz);
        if (Tracked.ContainsKey(biz.Value) || !CanEstimate(note) || DateTimeOffset.Now-note.Updated > TimeSpan.FromDays(1)) return;
        var entry = new Entry(note, biz.IsGlobalServer() ? ServerRegion.HoYoverse : ServerRegion.miHoYo, ReminderOptions.Read(biz.Game));
        if (!entry.Options.Enabled || !Selected(entry)) return;
        Tracked[biz.Value] = entry;
        Timer.Start();
        Check();
    }

    internal static void Track(DailyNoteSnapshot note,PassportUserInfoModel user)
    {
        var biz = note.Role.GameBiz;
        if (string.IsNullOrEmpty(biz) || note.Role.Aid!=user.Aid) return;
        Forget(biz);
        var options=ReminderOptions.Read(new GameBiz(biz).Game);
        if (!options.Enabled || !CanEstimate(note)) return;
        Tracked[biz]=new(note,user.Region,options);
        Timer.Start();
        Check();
    }

    private static bool Selected(Entry entry)
    {
        var role=entry.Note.Role;
        if (AppConfig.GetLastPassportUserAid(entry.Region)!=role.Aid) return false;
        string? uid=AppConfig.GetValue("",DailyNoteCardService.Preference(role.GameBiz,role.Aid));
        var selected=DailyNoteCardService.SelectRole(GameRecordRoleService.GetGameRoles(role.GameBiz),role.GameBiz,role.Aid,uid);
        return selected?.Uid==role.Uid && selected.Region==role.Region &&
            PassportService.GetPassportUserInfos(entry.Region).Any(x=>x.Aid==role.Aid && x.ErrorType==PassportErrorType.Success);
    }

    internal static bool Duplicate(DateTimeOffset due, long previous) =>
        previous>0 && Math.Abs(due.ToUnixTimeSeconds()-previous)<120;

    private static void Check()
    {
        var now=DateTimeOffset.Now;
        foreach(var (biz,entry) in Tracked.ToArray())
        {
            try
            {
                var note=entry.Note;
                if(now-note.Updated>TimeSpan.FromDays(1)) { Forget(biz); continue; }
                var due=entry.Options.Due(note,now).ToArray();
                if(due.Length==0) continue;
                if(!Selected(entry)) { Forget(biz); continue; }
                bool muted=entry.Options.Muted((int)now.TimeOfDay.TotalMinutes,RuntimeBudget.Sessions.Length!=0);
                List<string> alerts=[];
                foreach(var item in due)
                {
                    string key=$"note120_{biz}_{note.Role.Aid}_{note.Role.Region}_{note.Role.Uid}_{item.Type}";
                    if(Duplicate(item.Due,DatabaseService.GetValue<long>(key,out _))) continue;
                    DatabaseService.SetValue(key,item.Due.ToUnixTimeSeconds());
                    if(!muted) alerts.Add(item.Text);
                }
                if(alerts.Count>0) Deliver(biz,string.Join(" · ",alerts));
            }
            catch (Exception) { Forget(biz); }
        }
    }

    private static string Title(string biz) => new GameBiz(biz).Game switch
    {
        GameBiz.hk4e => "原神", GameBiz.hkrpg=>"崩坏：星穹铁道",GameBiz.nap=>"绝区零",GameBiz.bh3=>"崩坏3",_=>"实时便笺"
    };
    private static void Deliver(string biz, string text)
    {
        if (!AppConfig.IsAdmin)
        {
            try
            {
                var manager=AppNotificationManager.Default;
                if(!_registered)
                {
                    _dispatcher=DispatcherQueue.GetForCurrentThread();
                    manager.NotificationInvoked-=Invoked;
                    manager.NotificationInvoked+=Invoked;
                    manager.Register();
                    _registered=true;
                }
                if(manager.Setting==AppNotificationSetting.Enabled)
                {
                    var notification=new AppNotificationBuilder().AddText(Title(biz)+" · 实时便笺").AddText(text).BuildNotification();
                    notification.Expiration=DateTimeOffset.Now.AddMinutes(15);
                    manager.Show(notification);
                    if(notification.Id!=0) return;
                }
            }
            catch (Exception) { /* Local fallback below also works for elevated launches. */ }
        }
        Pending[biz]=(text,DateTimeOffset.Now);
        if(RuntimeBudget.Active) Resume();
    }
    private static void Invoked(AppNotificationManager sender,AppNotificationActivatedEventArgs args) =>
        _dispatcher?.TryEnqueue(()=>App.Current.EnsureMainWindow());

    internal static void Resume()
    {
        if(InAppToast.MainWindow==null) return;
        foreach(var (biz,alert) in Pending.ToArray())
        {
            Pending.Remove(biz);
            try
            {
                if(DateTimeOffset.Now-alert.Sent<TimeSpan.FromMinutes(15) && Tracked.TryGetValue(biz,out var entry) && Selected(entry))
                    InAppToast.MainWindow.Information(Title(biz),alert.Text,6000);
            }
            catch(Exception) { }
        }
    }

    internal static void Stop()
    {
        Timer.Stop();
        Tracked.Clear();
        Pending.Clear();
        if(!_registered) return;
        try
        {
            AppNotificationManager.Default.NotificationInvoked-=Invoked;
            AppNotificationManager.Default.Unregister();
        }
        catch(Exception) { }
        _registered=false;
    }
}
