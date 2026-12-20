using Starward.Core;
using Starward.Core.GameRecord;
using Starward.Core.HoYoPlay;
using Starward.Features.GameRecord.BH3;
using Starward.Features.GameRecord.Genshin;
using Starward.Features.GameRecord.StarRail;
using Starward.Features.GameRecord.ZZZ;
using Starward.Features.GameRecord.Planet;
using Starward.Features.Passport;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Starward.Features.GameRecord.DailyNote;

internal sealed class DailyNoteCardService
{
    internal const int DefaultRefreshMinutes = 30;
    internal static int RefreshMinutes
    {
        get
        {
            int value = AppConfig.GetValue(DefaultRefreshMinutes, nameof(RefreshMinutes), nameof(DailyNoteCardService));
            return value == 0 || value is >= 5 and <= 1440 ? value : DefaultRefreshMinutes;
        }
        set => AppConfig.SetValue(value, nameof(RefreshMinutes), nameof(DailyNoteCardService));
    }

    // UI-dispatcher owned. Only small snapshots are retained, never wallpaper surfaces.
    private readonly Dictionary<string, DailyNoteSnapshot> _cache = new();
    private readonly Dictionary<string, DateTimeOffset> _attempts = new();
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    internal static GameBiz Normalize(GameBiz biz) => biz.IsBilibili() ? new GameBiz(biz.Game + "_cn") : biz;
    internal DailyNoteSnapshot? Peek(GameId game, PassportUserInfoModel passport)
    {
        var biz = Normalize(game.GameBiz);
        var role = SelectRole(GameRecordRoleService.GetGameRoles(biz), biz, passport.Aid,
            AppConfig.GetValue("", Preference(biz, passport.Aid)));
        return _cache.GetValueOrDefault($"{passport.Region}/{passport.Aid}/{biz}/{role?.Region}/{role?.Uid}");
    }
    internal void ApplyReminders(string game)
    {
        ReminderCenter.ForgetGame(game);
        if (!ReminderOptions.Read(game).Enabled) return;
        foreach (var snapshot in _cache.Values.OrderByDescending(x => x.Updated))
        {
            if (new GameBiz(snapshot.Role.GameBiz).Game == game)
                ReminderCenter.Reapply(snapshot);
        }
    }

    internal static string Preference(GameBiz biz, long aid) => $"plus_note_role_{biz}_{aid}";
    internal static GameRecordRole? SelectRole(IEnumerable<GameRecordRole> roles, GameBiz biz, long aid, string? uid) =>
        roles.Where(x => x.Aid == aid && x.GameBiz == biz.Value).OrderByDescending(x => x.Uid.ToString() == uid).ThenBy(x => x.Uid).FirstOrDefault();

    internal async Task<DailyNoteSnapshot> LoadAsync(GameId game, PassportUserInfoModel passport, bool force, CancellationToken token)
    {
        await _loadGate.WaitAsync(token);
        try { return await LoadCoreAsync(game, passport, force, token); }
        catch (OperationCanceledException)
        {
            string prefix = $"{passport.Region}/{passport.Aid}/{Normalize(game.GameBiz)}/";
            foreach (var key in _attempts.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal) && !_cache.ContainsKey(key)).ToArray())
                _attempts.Remove(key);
            throw;
        }
        finally { _loadGate.Release(); }
    }

    private async Task<DailyNoteSnapshot> LoadCoreAsync(GameId game, PassportUserInfoModel passport, bool force, CancellationToken token)
    {
        GameBiz biz = Normalize(game.GameBiz);
        int minutes = RefreshMinutes;
        if (!force && minutes == 0) throw new OperationCanceledException();
        if (biz.IsGlobalServer() != passport.IsGlobalServer)
            throw new InvalidOperationException("请选择与游戏区服一致的通行证");
        var roleService = AppConfig.GetService<GameRecordRoleService>();
        GameRecordRole? FindRole() => SelectRole(GameRecordRoleService.GetGameRoles(biz), biz, passport.Aid,
            AppConfig.GetValue("", Preference(biz, passport.Aid)));
        var role = FindRole();
        string key = $"{passport.Region}/{passport.Aid}/{biz}/{role?.Region}/{role?.Uid}";
        var now = DateTimeOffset.Now;
        if (!force && _attempts.TryGetValue(key, out var attempted) && now < attempted.AddMinutes(minutes))
        {
            if (_cache.TryGetValue(key, out var cached)) return cached;
            throw new InvalidOperationException("上次同步未完成，请等待下次刷新或手动重试");
        }
        RecordAttempt(key, now);
        if (role is null)
        {
            await roleService.UpdateGameRolesByPassportAsync(passport, token);
            token.ThrowIfCancellationRequested();
            role = FindRole() ?? throw new InvalidOperationException("当前通行证尚未绑定此游戏角色");
        }
        key = $"{passport.Region}/{passport.Aid}/{biz}/{role.Region}/{role.Uid}";
        RecordAttempt(key, now);
        object data;
        try { data = await FetchAsync(role, token); }
        catch (miHoYoApiException ex) when (ex.ReturnCode is -100 or 10001)
        {
            long uid = role.Uid;
            string region = role.Region;
            await roleService.UpdateGameRolesByPassportAsync(passport, token);
            token.ThrowIfCancellationRequested();
            role = GameRecordRoleService.GetGameRoles(biz).FirstOrDefault(x => x.Aid == passport.Aid && x.Uid == uid && x.Region == region)
                ?? throw new InvalidOperationException("请重新登录并确认角色绑定");
            data = await FetchAsync(role, token);
        }
        token.ThrowIfCancellationRequested();
        var snapshot = DailyNoteSnapshot.From(role, data);
        if (_cache.Count >= 16) _cache.Remove(_cache.MinBy(x => x.Value.Updated).Key);
        _cache[key] = snapshot;
        ReminderCenter.Track(snapshot,passport);
        return snapshot;
    }

    private void RecordAttempt(string key, DateTimeOffset timestamp)
    {
        if (_attempts.Count >= 32 && !_attempts.ContainsKey(key))
            _attempts.Remove(_attempts.MinBy(x => x.Value).Key);
        _attempts[key] = timestamp;
    }

    private static async Task<object> FetchAsync(GameRecordRole role, CancellationToken token)
    {
        return new GameBiz(role.GameBiz).Game switch
        {
            GameBiz.hk4e => await AppConfig.GetService<GameRecordGenshinService>().GetGenshinDailyNoteAsync(role, true, token),
            GameBiz.hkrpg => await AppConfig.GetService<GameRecordStarRailService>().GetStarRailDailyNoteAsync(role, true, token),
            GameBiz.nap => await AppConfig.GetService<GameRecordZZZService>().GetZZZDailyNoteAsync(role, true, token),
            GameBiz.bh3 => await AppConfig.GetService<GameRecordBH3Service>().GetBH3DailyNoteAsync(role, true, token),
            GameBiz.hyg => await AppConfig.GetService<GameRecordPlanetService>().GetBasicInfoAsync(role, token),
            _ => throw new NotSupportedException("此游戏暂未提供便笺数据"),
        };
    }
}
