using Starward.Core;
using Starward.Core.GameRecord;
using Starward.Core.GameRecord.BH3.DailyNote;
using Starward.Core.GameRecord.Genshin.DailyNote;
using Starward.Core.GameRecord.Planet;
using Starward.Core.GameRecord.StarRail.DailyNote;
using Starward.Core.GameRecord.ZZZ.DailyNote;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Starward.Features.GameRecord.DailyNote;

internal sealed record NoteField(string Key, string Label);

internal sealed record NoteMetric(string Key, string Value, string Limit = "", double? Progress = null)
{
    internal static NoteMetric Ratio(string key, int? value, int? max) =>
        value is >= 0 && max is > 0
            ? new(key, value.Value.ToString(), "/ " + max, Math.Clamp(100d * value.Value / max.Value, 0, 100))
            : new(key, "—");

    internal string DisplayValue => string.IsNullOrEmpty(Limit) ? Value : $"{Value} {Limit}";
}

internal static class NoteFields
{
    private static readonly NoteField[] Genshin =
        [new("resin", "原粹树脂"), new("commission", "每日委托"), new("recovery", "预计回满"),
         new("reward", "委托额外奖励"), new("expedition", "探索派遣"), new("homeCoin", "洞天宝钱")];
    private static readonly NoteField[] StarRail =
        [new("power", "开拓力"), new("training", "每日实训"), new("recovery", "预计回满"),
         new("reserve", "储备开拓力"), new("assignment", "委托派遣"), new("echo", "历战余响")];
    private static readonly NoteField[] Zzz =
        [new("battery", "电量"), new("vitality", "今日活跃度"), new("recovery", "预计回满"),
         new("scratch", "刮刮卡"), new("store", "录像店经营")];
    private static readonly NoteField[] Honkai =
        [new("stamina", "体力"), new("training", "每日历练值"), new("recovery", "预计回满")];
    private static readonly NoteField[] Planet =
        [new("tree", "星球树等级"), new("days", "累计登录"), new("land", "星球名称"), new("galaxy", "星系")];

    internal static IReadOnlyList<NoteField> ForGame(string? game) => game switch
    {
        GameBiz.hk4e => Genshin,
        GameBiz.hkrpg => StarRail,
        GameBiz.nap => Zzz,
        GameBiz.bh3 => Honkai,
        GameBiz.hyg => Planet,
        _ => [],
    };

    internal static NoteField[] Selected(IReadOnlyList<NoteField> fields, string saved)
    {
        var keys = saved.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var selected = fields.Where(field => keys.Contains(field.Key)).Take(3).ToArray();
        return selected.Length > 0 ? selected : fields.Take(2).ToArray();
    }
}

internal sealed partial record DailyNoteSnapshot(GameRecordRole Role, NoteMetric[] Items, DateTimeOffset Updated)
{
    internal NoteMetric? Get(string key) => Array.Find(Items, item => item.Key == key);

    internal static DailyNoteSnapshot From(GameRecordRole role, object data)
    {
        var now = DateTimeOffset.Now;
        string Recovery(TimeSpan time) => time < TimeSpan.Zero || time.TotalDays>7 ? "暂不可用" : time == TimeSpan.Zero ? "已回满" : now.Add(time).ToLocalTime().ToString("M/d HH:mm");
        static string Available(string? value) => string.IsNullOrWhiteSpace(value) ? "暂不可用" : value;

        NoteMetric[] items = data switch
        {
            GenshinDailyNote note =>
            [
                NoteMetric.Ratio("resin", note.CurrentResin, note.MaxResin),
                NoteMetric.Ratio("commission", note.DailyTask?.FinishedNum ?? note.FinishedTaskNum, note.DailyTask?.TotalNum ?? note.TotalTaskNum),
                new("recovery", Recovery(note.ResinRecoveryTime)),
                new("reward", (note.DailyTask?.IsExtraTaskRewardReceived ?? note.IsExtraTaskRewardReceived) ? "已领取" : "待领取"),
                new("expedition", note.Expeditions is null ? "暂不可用" : $"{note.Expeditions.Count(x => x.Status == "Finished")} 项已完成"),
                NoteMetric.Ratio("homeCoin", note.CurrentHomeCoin, note.MaxHomeCoin),
            ],
            StarRailDailyNote note =>
            [
                NoteMetric.Ratio("power", note.CurrentStamina, note.MaxStamina),
                NoteMetric.Ratio("training", note.CurrentTrainScore, note.MaxTrainScore),
                new("recovery", Recovery(note.StaminaRecoverTime)),
                new("reserve", note.CurrentReserveStamina.ToString()),
                new("assignment", note.Expeditions is null ? "暂不可用" : $"{note.Expeditions.Count(x => x.Status == "Finished")} 项已完成"),
                NoteMetric.Ratio("echo", note.WeeklyCocoonCnt, note.WeeklyCocoonLimit),
            ],
            ZZZDailyNote note =>
            [
                NoteMetric.Ratio("battery", note.Energy?.Progress?.Current, note.Energy?.Progress?.Max),
                NoteMetric.Ratio("vitality", note.Vitality?.Current, note.Vitality?.Max),
                new("recovery", note.Energy is null ? "暂不可用" : Recovery(note.Energy.Restore)),
                new("scratch", note.CardSign switch
                {
                    CardSignState.CardSignDone => "已完成",
                    CardSignState.CardSignNo => "待完成",
                    _ => "暂不可用",
                }),
                new("store", note.VhsSale?.SaleState switch
                {
                    VhsSale.SaleStateDoing => "营业中",
                    VhsSale.SaleStateDone => "待结算",
                    VhsSale.SaleStateNo => "待营业",
                    _ => "暂不可用",
                }),
            ],
            BH3DailyNote note =>
            [
                NoteMetric.Ratio("stamina", note.CurrentStamina, note.MaxStamina),
                NoteMetric.Ratio("training", note.CurrentTrainScore, note.MaxTrainScore),
                new("recovery", Recovery(note.StaminaRecoverTime)),
            ],
            PlanetBasicInfo note =>
            [
                new("tree", note.PlanetTreeLevel.ToString(), "级"),
                new("days", note.CumulativeLoginDays.ToString(), "天"),
                new("land", Available(note.MainLandName)),
                new("galaxy", Available(note.GalaxyName)),
            ],
            _ => throw new NotSupportedException(),
        };

        var noteData = new DailyNoteSnapshot(role, items, now);
        return data switch
        {
            GenshinDailyNote gs => noteData.WithForecast("resin", gs.CurrentResin, gs.MaxResin, gs.ResinRecoveryTime,
                gs.Expeditions?.Where(x=>x.Status=="Ongoing").Select(x=>x.RemainedTime)),
            StarRailDailyNote sr => noteData.WithForecast("power", sr.CurrentStamina, sr.MaxStamina, sr.StaminaRecoverTime,
                sr.Expeditions?.Where(x=>x.Status=="Ongoing").Select(x=>x.RemainingTime)),
            ZZZDailyNote { Energy.Progress: { } battery } z => noteData.WithForecast("battery", battery.Current, battery.Max, z.Energy.Restore),
            BH3DailyNote bh => noteData.WithForecast("stamina", bh.CurrentStamina, bh.MaxStamina, bh.StaminaRecoverTime),
            _ => noteData
        };
    }
}
