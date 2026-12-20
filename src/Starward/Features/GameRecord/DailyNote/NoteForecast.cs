using System;
using System.Collections.Generic;
using System.Linq;

namespace Starward.Features.GameRecord.DailyNote;

internal sealed partial record DailyNoteSnapshot
{
    internal DateTimeOffset? Full { get; private init; }
    internal DateTimeOffset[] Dispatch { get; private init; } = [];
    private string Resource { get; init; } = "";
    private int Current { get; init; }
    private int Capacity { get; init; }

    private DailyNoteSnapshot WithForecast(string key,int current,int max,TimeSpan remaining,IEnumerable<TimeSpan>? dispatch = null)
    {
        bool valid = current >= 0 && max > current && remaining > TimeSpan.Zero && remaining.TotalDays <= 7;
        return this with
        {
            Resource=key, Current=current, Capacity=max,
            Full=valid ? Updated+remaining : null,
            Dispatch=dispatch?.Where(t=>t>TimeSpan.Zero && t.TotalDays<=1).Select(t=>Updated+t).ToArray() ?? []
        };
    }

    public NoteMetric? Estimate(string key, DateTimeOffset now)
    {
        var raw = Get(key);
        if (Full is not { } full || now <= Updated || now-Updated>TimeSpan.FromDays(1)) return raw;
        if (key == "recovery" && now >= full) return new(key,"预计已满");
        if (key != Resource) return raw;
        // Only extrapolate if the snapshot agrees with a whole-minute recharge period.
        int missing = Capacity - Current;
        double minutes = (full-Updated).TotalMinutes;
        double step = Math.Ceiling(minutes/missing);
        if (step < 1 || step > 60 || (missing-1)*step >= minutes || missing < 2 && now < full) return raw;
        int value = Capacity - (int)Math.Ceiling(Math.Max(0,(full-now).TotalMinutes)/step);
        return value <= Current ? raw : NoteMetric.Ratio(key,value,Capacity) with { Value="≈"+value };
    }
}

internal sealed record ReminderOptions(bool Enabled=false,bool Resource=true,int Lead=30,bool Tasks=true,int Daily=1260,
    bool Expedition=true,bool Gaming=true,bool Night=true,int From=1380,int Until=480)
{
    internal bool Muted(int minute,bool playing) => Gaming && playing ||
        Night && (From < Until ? minute >= From && minute < Until : From > Until && (minute >= From || minute < Until));

    internal IEnumerable<(string Type, DateTimeOffset Due,string Text)> Due(DailyNoteSnapshot note,DateTimeOffset now)
    {
        if (!Enabled || now<note.Updated || now-note.Updated>TimeSpan.FromHours(24)) yield break;
        if (Resource && note.Full is { } full && now >= full.AddMinutes(-Lead) && now < full.AddMinutes(10))
        {
            string label = note.Get("resin")!=null ? "原粹树脂" : note.Get("power")!=null ? "开拓力" : note.Get("battery")!=null ? "电量" : "体力";
            yield return ("full", full, now<full ? $"{label}预计在 {full.LocalDateTime:HH:mm} 回满" : $"{label}预计已回满");
        }
        var daily = note.Get("commission") ?? note.Get("training") ?? note.Get("vitality");
        var when = new DateTimeOffset(now.LocalDateTime.Date.AddMinutes(Daily));
        if (Tasks && daily?.Progress is >=0 and <100 && now>=when && now<when.AddMinutes(15)
            && now-note.Updated < TimeSpan.FromHours(2) && note.Updated.LocalDateTime.Date == now.LocalDateTime.Date)
            yield return ("daily",when,$"上次同步时，每日任务进度为 {daily.DisplayValue}，记得查看。");
        if (Expedition)
        {
            var ready = note.Dispatch.Where(x=>x<=now && x>now.AddMinutes(-10)).ToArray();
            if (ready.Length>0) yield return ("dispatch",ready.Max(),$"预计已有 {ready.Length} 项派遣完成");
        }
    }

    internal static ReminderOptions Read(string game)
    {
        var s = AppConfig.GetValue("","NoteAlerts",game)?.Split(',') ?? [];
        if (s.Length!=10 || s.Any(x=>!int.TryParse(x,out _))) return new();
        int[] v=Array.ConvertAll(s,int.Parse);
        if(v.Any(x=>x<0||x>=1440) || v[2]>180) return new();
        return new(v[0]==1,v[1]==1,v[2],v[3]==1,v[4],v[5]==1,v[6]==1,v[7]==1,v[8],v[9]);
    }
    internal bool Save(string game)
    {
        int Flag(bool value)=> value?1:0;
        if (!AppConfig.TrySetValue(string.Join(",",new[]{Flag(Enabled),Flag(Resource),Lead,Flag(Tasks),Daily,Flag(Expedition),Flag(Gaming),Flag(Night),From,Until}),"NoteAlerts",game)) return false;
        try { AppConfig.GetService<DailyNoteCardService>().ApplyReminders(game); }
        catch (Exception) { ReminderCenter.ForgetGame(game); }
        return true;
    }
}
