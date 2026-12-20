using Dapper;
using Starward.Core;
using Starward.Features.Database;
using System;
using System.Linq;
using System.Collections.Generic;

namespace Starward.Features.PlayTime;

internal sealed partial class PlayTimeStatsService
{
    internal static GameBiz Canonical(GameBiz biz) => biz.IsBilibili() ? new GameBiz(biz.Game + "_cn") : biz;

    // Only rows bearing both reserved markers are user-editable.
    public void SaveManual(GameBiz game, long start, long end, long id = 0, bool remove = false)
    {
        string biz = Canonical(game).Value;
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!remove && (start < 0 || start >= end || end > now))
            throw new InvalidOperationException("请检查起止时间，结束时间不能晚于现在。");
        using (var db = DatabaseService.CreateConnection())
        using (var tx = db.BeginTransaction())
        {
            var args = new { biz, start, end, id };
            if (id != 0 && db.Execute("DELETE FROM PlayTimeStats WHERE GameBiz=@biz AND Id=@id AND Type=120 AND Pid=-120", args, tx) != 1)
                throw new InvalidOperationException("记录已变更，请重新打开。");
            if (!remove)
            {
                if (db.ExecuteScalar<bool>("SELECT EXISTS(SELECT 1 FROM PlayTimeStats WHERE GameBiz=@biz AND EndTime>@start AND StartTime<@end)", args, tx))
                    throw new InvalidOperationException("这段时间已有记录，请调整起止时间。");
                var items = db.Query<PlayTimeItemStruct>("SELECT * FROM PlayTimeItem WHERE GameBiz=@biz ORDER BY TimeStamp", args, tx).ToList();
                if (GetPlayTimeStats(items).Any(x => x.StartTime < end && (x.EndTime > start || (x.Interruption && now - x.EndTime <= MAX_INTERVAL))) ||
                    RuntimeBudget.Sessions.Any(x => x.Biz == biz && x.Start < end))
                    throw new InvalidOperationException("与进行中或未归档的记录重叠。");
                db.Execute("INSERT INTO PlayTimeStats(GameBiz,Pid,StartTime,EndTime,Type) VALUES(@biz,-120,@start,@end,120)", args, tx);
            }
            tx.Commit();
        }
        DatabaseService.SetValue("playtime_total_" + biz, GetPlayTimeTotal(biz));
    }

    // Preserve imported and recorded sessions verbatim. Only count uncovered
    // pieces of manual corrections, keeping the original editable in the journal.
    internal static List<PlayTimeStats> Reconcile(List<PlayTimeStats> all)
    {
        if (!all.Any(x => x.Manual)) return all;
        var automatic = all.Where(x => !x.Manual).OrderBy(x => x.StartTime).ToArray();
        var result = automatic.ToList();
        int i = 0;
        foreach (var record in all.Where(x => x.Manual).OrderBy(x => x.StartTime))
        {
            long cursor = record.StartTime;
            void Add(long until)
            {
                if (until > cursor)
                    result.Add(new PlayTimeStats { GameBiz=record.GameBiz, Pid=record.Pid, Type=record.Type,
                        Id=record.Id, StartTime=cursor, EndTime=until });
            }
            while (i < automatic.Length && automatic[i].EndTime <= cursor) i++;
            for (int j=i; j<automatic.Length && automatic[j].StartTime<record.EndTime; j++)
            {
                Add(automatic[j].StartTime);
                cursor = Math.Max(cursor,automatic[j].EndTime);
                if (cursor>=record.EndTime) break;
            }
            Add(record.EndTime);
        }
        return result;
    }

    internal static DateTimeOffset Local(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime();

    internal static long[] Hours(IEnumerable<PlayTimeStats> sessions)
    {
        var result = new long[24];
        foreach (var session in sessions)
        {
            for (long pos = session.StartTime; pos < session.EndTime;)
            {
                var time = Local(pos);
                long next = Math.Min(session.EndTime, pos + 3600000 - (long)time.TimeOfDay.TotalMilliseconds % 3600000);
                result[time.Hour] += next - pos;
                pos = next;
            }
        }
        return result;
    }
}

// SQLite data_version changes only for writes from other connections.
// Keep both heartbeat and badge writes on this connection so normal ticks cost O(1).
internal sealed class RecordingTotal(GameBiz game, int pid, PlayTimeStatsService stats) : IDisposable
{
    private readonly Microsoft.Data.Sqlite.SqliteConnection _db = DatabaseService.CreateConnection();
    private long _version = -1, _last, _total;
    internal void Tick()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string biz = game.Value;
        using var tx = _db.BeginTransaction();
        long version = _db.ExecuteScalar<long>("PRAGMA data_version", transaction:tx);
        _db.Execute("INSERT OR REPLACE INTO PlayTimeItem(TimeStamp,GameBiz,Pid,State,CursorPos) VALUES(@now,@biz,@pid,2,0)", new { now, biz, pid }, tx);
        long total;
        if (version == _version && now > _last && now - _last <= 60000)
            total = _total + now - _last;
        else
        {
            bool hasManual = _db.ExecuteScalar<bool>("SELECT EXISTS(SELECT 1 FROM PlayTimeStats WHERE GameBiz=@biz AND Pid=-120 AND Type=120)", new {biz}, tx);
            var pending = _db.Query<PlayTimeItemStruct>("SELECT * FROM PlayTimeItem WHERE GameBiz=@biz ORDER BY TimeStamp", new {biz}, tx).ToList();
            var open = stats.GetPlayTimeStats(pending);
            if (hasManual)
            {
                open.AddRange(_db.Query<PlayTimeStats>("SELECT * FROM PlayTimeStats WHERE GameBiz=@biz AND StartTime>=0 AND EndTime>=StartTime AND EndTime<=@now",new {biz,now},tx));
                total=PlayTimeStatsService.Reconcile(open).Sum(x=>x.EndTime-x.StartTime);
            }
            else
            {
                long archived = _db.ExecuteScalar<long>("SELECT COALESCE(SUM(EndTime-StartTime),0) FROM PlayTimeStats WHERE GameBiz=@biz AND StartTime>=0 AND EndTime>=StartTime AND EndTime<=@now", new { biz, now }, tx);
                total = archived + open.Sum(x => x.EndTime - x.StartTime);
            }
        }
        _db.Execute("INSERT OR REPLACE INTO KVT(Key,Value,Time) VALUES(@Key,@Value,@Time)", new {Key="playtime_total_" + biz,Value=TimeSpan.FromMilliseconds(total).ToString(),Time=DateTime.Now}, tx);
        tx.Commit();
        (_version,_last,_total) = (version,now,total);
    }
    public void Dispose() => _db.Dispose();
}
