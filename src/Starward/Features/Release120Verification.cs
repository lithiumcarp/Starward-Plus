using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Collections.Generic;
using System.Linq;
using Dapper;
using Starward.Features.PlayTime;
using Starward.Features.Database;
using Starward.Features.GameRecord.DailyNote;
using Starward.Core.GameRecord;
using Starward.Core.GameRecord.Genshin.DailyNote;

namespace Starward.Features;

internal static class Release120Verification
{
    internal static async Task<List<string>> RunAsync()
    {
        List<string> ok = [];
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException(name);
            ok.Add(name);
        }
        var stats = AppConfig.GetService<PlayTimeStatsService>();
        using var db = DatabaseService.CreateConnection();
        const string biz = "hk4e_probe120";
        var at = DateTimeOffset.FromUnixTimeMilliseconds(86400000);
        try
        {
            db.Execute("INSERT INTO PlayTimeItem(TimeStamp,GameBiz,Pid,State,CursorPos) VALUES(86380000,@biz,52,@a,0),(86410000,@biz,52,@b,0),(86440000,@biz,52,@c,0)",
                new {biz, a=PlayTimeState.Start,b=PlayTimeState.Play,c=PlayTimeState.Stop});
            var slice = stats.GetPlayTimeInRange(biz, at, at.AddSeconds(25));
            Check(slice.Count == 1 && slice[0].StartTime == 86400000 && slice[0].EndTime == 86425000, "Live samples include both edges when clipped across days");
            bool Rejected(long a,long b,long id=0,bool undo=false)
            {
                try { stats.SaveManual(biz,a,b,id,undo); return false; }
                catch(InvalidOperationException) { return true; }
            }
            Check(Rejected(86390000,86400000),"Unarchived samples block overlapping edits");
            Check(Rejected(90000000,90000000),"Empty manual intervals rejected");
            Check(Rejected(90000000,DateTimeOffset.Now.AddDays(1).ToUnixTimeMilliseconds()),"Future corrections rejected");
            stats.SaveManual(biz,86440000,86500000);
            var manual=stats.GetPlayTimeInRange(biz,at,at.AddHours(1)).Single(x=>x.Manual);
            Check(manual.Id>0 && stats.GetPlayTimeTotal(biz).TotalSeconds==120,"Adjacent manual time counts once");
            Check(Rejected(86450000,86480000),"Nested correction rejected");
            Check(Rejected(86420000,86470000,manual.Id) && stats.GetPlayTimeTotal(biz).TotalSeconds==120,"Failed edit rolls back without losing original");
            stats.SaveManual(biz,86440000,86560000,manual.Id);
            Check(DatabaseService.GetValue<TimeSpan>("playtime_total_"+biz,out _).TotalSeconds==180,"Edit invalidates total");
            var corrected=stats.GetPlayTimeInRange(biz,at,at.AddHours(1)).Single(x=>x.Manual);
            stats.SaveManual(biz,0,0,corrected.Id,true);
            Check(stats.GetPlayTimeTotal(biz).TotalSeconds==60,"Undo preserves automatic time");
            db.Execute("INSERT INTO PlayTimeStats(GameBiz,Pid,StartTime,EndTime) VALUES(@biz,100,90000000,90010000)",new {biz});
            var autoId=db.ExecuteScalar<long>("SELECT Id FROM PlayTimeStats WHERE GameBiz=@biz",new {biz});
            Check(Rejected(0,0,autoId,true),"Automatic rows protected against undo");
            long start=DateTimeOffset.Now.AddMinutes(-30).ToUnixTimeMilliseconds();
            db.Execute("INSERT INTO PlayTimeItem(TimeStamp,GameBiz,Pid,State,CursorPos) VALUES(@ts,@biz,1234,1,0)",new {ts=start+1770000,biz});
            using(var rolling=new RecordingTotal(biz,1234,stats))
            {
                rolling.Tick();
                await Task.Delay(20);
                rolling.Tick();
                Check(DatabaseService.GetValue<TimeSpan>("playtime_total_"+biz,out _)==stats.GetPlayTimeTotal(biz),"Incremental heartbeat agrees with full replay");
                db.Execute("UPDATE PlayTimeStats SET EndTime=90020000 WHERE GameBiz=@biz",new {biz});
                rolling.Tick();
                Check(DatabaseService.GetValue<TimeSpan>("playtime_total_"+biz,out _)==stats.GetPlayTimeTotal(biz),"Concurrent database changes invalidate heartbeat cache");
            }
            stats.SaveManual(biz,start,start+900000);
            var beforeImport=stats.GetPlayTimeTotal(biz);
            db.Execute("INSERT INTO PlayTimeStats(GameBiz,Pid,StartTime,EndTime) VALUES(@biz,99,@s,@e)",new {biz,s=start+300000,e=start+960000});
            Check(stats.GetPlayTimeTotal(biz)==beforeImport+TimeSpan.FromMinutes(1),"Later automatic import overlaps manual entry only once");
            var hours=PlayTimeStatsService.Hours(stats.GetPlayTimeInRange(biz,at,at.AddSeconds(25)));
            Check(hours.Sum()==25000,"Hour buckets preserve clipped duration");
            var note = DailyNoteSnapshot.From(new GameRecordRole(), new GenshinDailyNote { CurrentResin=150, MaxResin=200, ResinRecoveryTime=TimeSpan.FromMinutes(400) });
            Check(note.Estimate("resin",note.Updated.AddMinutes(40))?.Value=="≈155","Resin forecast starts at sync time");
            Check(note.Estimate("resin",note.Updated.AddHours(7))?.Value=="≈200","Forecast stops at capacity");
            Check(note.Estimate("resin",note.Updated.AddDays(2))?.Value=="150","Stale snapshot stops estimation");
            var opt=new ReminderOptions(Enabled:true);
            Check(!new ReminderOptions().Due(note,note.Updated.AddMinutes(370)).Any(),"Alerts disabled by default");
            Check(opt.Due(note,note.Updated.AddMinutes(370)).Any(x=>x.Type=="full"),"Lead time schedules local reminder");
            Check(!opt.Due(note,note.Updated.AddMinutes(369)).Any(x=>x.Type=="full"),"No premature reminder");
            Check(opt.Muted(30,false)&&opt.Muted(1390,false)&&!opt.Muted(480,false)&&opt.Muted(800,true),"Quiet hours span midnight and games suppress reminders");
            Check(ReminderCenter.Duplicate(at,86410)&&!ReminderCenter.Duplicate(at,90000),"Refresh jitter cannot duplicate the event");
            var dispatch=DailyNoteSnapshot.From(new GameRecordRole(),new GenshinDailyNote { Expeditions=[new GenshinExpedition {Status="Ongoing",RemainedTime=TimeSpan.FromMinutes(12)}] });
            Check(opt.Due(dispatch,dispatch.Updated.AddMinutes(12)).Any(x=>x.Type=="dispatch"),"Local expedition deadline fires");
            var taskTime=new DateTimeOffset(DateTime.Today.AddHours(21));
            var tasks=new DailyNoteSnapshot(new GameRecordRole(),[NoteMetric.Ratio("training",1,5)],taskTime.AddMinutes(-5));
            Check(opt.Due(tasks,taskTime).Count()==1 && !opt.Due(tasks with {Items=[NoteMetric.Ratio("training",5,5)]},taskTime).Any(),"Only incomplete daily tasks qualify");
            Check(!RuntimeBudget.ShouldReduce(0,false,true) && !RuntimeBudget.ShouldReduce(1,true,true) && !RuntimeBudget.ShouldReduce(1,false,false),"Standard and foreground displays stay normal");
            Check(RuntimeBudget.ShouldReduce(1,false,true)&&RuntimeBudget.ShouldReduce(2,false,false),"Smart and saver budgets activate in background");
            var root = new Grid();
            var window=new Window {Content=root,Title="Starward Plus · 1.2.0 验证"};
            try
            {
                window.AppWindow.Resize(new Windows.Graphics.SizeInt32(1720,1020));
                window.Activate();
                await Task.Delay(90);
                var dialog = new PlayTimeStatsDialog { CurrentGameBiz=biz,XamlRoot=root.XamlRoot };
                var showing=dialog.ShowAsync();
                await Task.Delay(420);
                var selector=(ComboBox)dialog.FindName("Section");
                var filter=(CalendarDatePicker)dialog.FindName("Filter");
                filter.Date=DateTimeOffset.FromUnixTimeMilliseconds(start).LocalDateTime.AddHours(-AppConfig.PlayTimeDayStartHour).Date;
                foreach(int index in new[]{1,2})
                {
                    selector.SelectedIndex=index;
                    await Task.Delay(180);
                    var pane=(StackPanel)dialog.FindName("Records");
                    Check(pane.ActualWidth>500 && pane.Children.Count>0 && (index==1 ? pane.Children.OfType<Border>().Any() : pane.Children.Count==4),"Rendered time section "+index);
                    var image=new RenderTargetBitmap();
                    await image.RenderAsync((Grid)dialog.FindName("Journal"));
                    await Release110Verification.SaveImageAsync(image,"plus120-section"+index+".png");
                }
                dialog.Hide();
                await showing;
                var comparison=await PlayTimeComparison.CreateAsync(root.XamlRoot,
                    [new GameSelector.InstalledGameModel {GameName="测试",GameId=new("fixture",biz)},
                     new GameSelector.InstalledGameModel {GameName="同渠道",GameId=new("fixture2",biz)}]);
                var comparing=comparison.ShowAsync();
                await Task.Delay(340);
                var body=(StackPanel)comparison.Content;
                var legend=(StackPanel)((ScrollViewer)body.Children[1]).Content;
                Check(legend.Children.Count==1 && legend.ActualHeight>0,"Comparison shows a single row per canonical channel");
                comparison.Hide();
                await comparing;
            }
            finally { window.Close(); }
        }
        finally
        {
            db.Execute("DELETE FROM PlayTimeItem WHERE GameBiz=@biz; DELETE FROM PlayTimeStats WHERE GameBiz=@biz; DELETE FROM KVT WHERE Key=@key", new {biz,key="playtime_total_"+biz});
        }
        return ok;
    }
}
