using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using Starward.Core;
using Starward.Core.HoYoPlay;
using Starward.Features.GameLauncher;
using Starward.Features.GameSelector;
using Starward.GameInstall;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Windows.Graphics.Imaging;

namespace Starward.Features.Migration;

internal sealed class ImportSelection(SqliteConnection source, SqliteConnection target, SqliteTransaction transaction,
    string sourceFolder, ImportFiles files)
{
    private const long EarliestTime = 946684800000; // 2000-01-01 UTC
    private const long LatestTime = 4133980800000; // 2101-01-01 UTC
    private const int WallpaperLimit = 16 * 1024 * 1024;
    private static readonly string[] StandardGacha = ["Uid", "Id", "Name", "Time", "ItemId", "ItemType", "RankType", "GachaType", "Count", "Lang"];
    private static readonly string[] StarRailGacha = [.. StandardGacha, "GachaId"];
    private static readonly string[] BeyondGacha = ["Uid", "Id", "Region", "OpGachaType", "ScheduleId", "ItemType", "ItemId", "ItemName", "RankType", "IsUp", "Time"];
    private static readonly string[] SettingFields = ["Key", "GameId", "Value"];
    private readonly ImportSummary _summary = new();
    private readonly HashSet<string> _stagedWallpapers = new(StringComparer.OrdinalIgnoreCase);
    private int _wallpaperBytes;

    internal ImportSummary Merge()
    {
        _summary.PlayTime += MergeRows("PlayTimeStats", ["GameBiz", "Pid", "StartTime", "EndTime", "Interruption", "Type"], row =>
            IsGameBiz(row[0]) && IsInteger(row[1], 0, int.MaxValue) &&
            IsInteger(row[2], EarliestTime, LatestTime) && IsInteger(row[3], (long)row[2], LatestTime) &&
            (long)row[3] - (long)row[2] <= TimeSpan.FromDays(14).TotalMilliseconds &&
            IsInteger(row[4], 0, 1) && IsInteger(row[5], 0, 10));
        _summary.PlayTime += MergeRows("PlayTimeItem", ["TimeStamp", "GameBiz", "Pid", "State", "CursorPos"], row =>
            IsInteger(row[0], EarliestTime, LatestTime) && IsGameBiz(row[1]) &&
            IsInteger(row[2], 0, int.MaxValue) && IsInteger(row[3], 1, 4) && row[4] is long);
        _summary.Gacha += MergeRows("GenshinGachaItem", StandardGacha, IsStandardGacha);
        _summary.Gacha += MergeRows("StarRailGachaItem", StarRailGacha, row => IsStandardGacha(row) && IsInteger(row[10], 0, int.MaxValue));
        _summary.Gacha += MergeRows("ZZZGachaItem", StandardGacha, IsStandardGacha);
        _summary.Gacha += MergeRows("GenshinBeyondGachaItem", BeyondGacha, row =>
            IsInteger(row[0], 1) && IsInteger(row[1], 1) && IsText(row[2], 32) &&
            IsInteger(row[3], 0, int.MaxValue) && IsInteger(row[4], 0, int.MaxValue) && IsText(row[5], 64) &&
            IsInteger(row[6], 0, int.MaxValue) && IsText(row[7], 200) && IsInteger(row[8], 1, 5)
            && IsInteger(row[9], 0, 1) && IsDate(row[10]));
        ImportGames();
        ImportSettings();
        ImportLanguage();
        return _summary;
    }

    private static bool IsInteger(object value, long min, long max = long.MaxValue)
        => value is long number && number >= min && number <= max;

    private static bool IsText(object value, int maxLength) => value is string text && text.Length <= maxLength;

    private static bool IsGameBiz(object value)
        => value is string name && (GameBiz.TryParse(name, out _) || name is GameBiz.hyg_cn or GameBiz.hyg_global);

    private static bool IsDate(object value)
        => value is string { Length: <= 64 } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces, out var date) && date.Year is >= 2000 and <= 2100;

    private static bool IsStandardGacha(object[] row)
        => IsInteger(row[0], 1) && IsInteger(row[1], 1) && IsText(row[2], 200) && IsDate(row[3]) &&
            IsInteger(row[4], 0, int.MaxValue) && IsText(row[5], 64) && IsInteger(row[6], 1, 5) &&
            IsInteger(row[7], 0, int.MaxValue) && IsInteger(row[8], 1, int.MaxValue) && (row[9] == DBNull.Value || IsText(row[9], 16));

    private bool HasColumns(string table, string[] columns)
    {
        if (!source.ExecuteScalar<bool>("SELECT EXISTS (SELECT 1 FROM pragma_table_list WHERE schema='main' AND type='table' AND name=@table);", new { table }))
            return false;
        var names = source.Query<string>("SELECT name FROM pragma_table_info(@table);", new { table }).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (columns.All(names.Contains)) return true;
        _summary.Skipped++;
        return false;
    }

    private int MergeRows(string table, string[] columns, Func<object[], bool> valid)
    {
        if (!HasColumns(table, columns)) return 0;
        using var select = source.CreateCommand();
        select.CommandText = $"SELECT {string.Join(", ", columns)} FROM main.{table};";
        using var result = select.ExecuteReader();
        using var insert = target.CreateCommand();
        insert.Transaction = transaction;
        string[] parameters = Enumerable.Range(0, columns.Length).Select(i => "@v" + i).ToArray();
        string values = string.Join(", ", parameters);
        insert.CommandText = table == "PlayTimeStats"
            // An ignored AUTOINCREMENT insert still advances sqlite_sequence.
            ? $"INSERT INTO PlayTimeStats ({string.Join(", ", columns)}) SELECT {values} WHERE NOT EXISTS (SELECT 1 FROM PlayTimeStats WHERE GameBiz=@v0 AND Pid=@v1 AND StartTime=@v2);"
            : $"INSERT INTO {table} ({string.Join(", ", columns)}) VALUES ({values}) ON CONFLICT DO NOTHING;";
        foreach (string name in parameters) insert.Parameters.AddWithValue(name, DBNull.Value);
        insert.Prepare();
        int count = 0;
        object[] row = new object[columns.Length];
        while (result.Read())
        {
            result.GetValues(row);
            if (!valid(row)) { _summary.Skipped++; continue; }
            if (table == "PlayTimeItem")
            {
                row[1] = NormalizePlayTimeBiz((string)row[1]);
                // Plus periodically folds raw events into sessions. Importing the
                // original events again must not count the completed session twice.
                if (target.ExecuteScalar<bool>("""
                    SELECT EXISTS(SELECT 1 FROM PlayTimeStats
                    WHERE GameBiz=@biz AND Pid=@pid AND @stamp BETWEEN StartTime AND EndTime);
                    """, new { biz = row[1], pid = row[2], stamp = row[0] }, transaction))
                {
                    _summary.Skipped++;
                    continue;
                }
            }
            if (table == "PlayTimeStats")
                row[0] = NormalizePlayTimeBiz((string)row[0]);
            for (int i = 0; i < row.Length; i++) insert.Parameters[i].Value = row[i];
            int saved = insert.ExecuteNonQuery();
            count += saved;
            if (saved == 0) _summary.Skipped++;
        }
        return count;
    }

    private static string NormalizePlayTimeBiz(string value)
        => value.EndsWith("_bilibili", StringComparison.Ordinal) ? value[..^9] + "_cn" : value;

    private void ImportGames()
    {
        string[] fields = ["GameId", "GameBiz", "InstallPath"];
        if (!HasColumns("GameEntry", fields)) return;
        var entries = source.Query<(string, string, string)>(
            "SELECT GameId, GameBiz, InstallPath FROM GameEntry WHERE typeof(GameId)='text' AND typeof(GameBiz)='text' AND typeof(InstallPath)='text' AND length(InstallPath)<=4096;");
        foreach (var (id, biz, path) in entries)
        {
            var game = GetKnownGame(biz, id);
            if (game is null || !ImportGamePath(game, path)) _summary.Skipped++;
        }
    }

    private bool ImportGamePath(GameId game, string value)
    {
        try
        {
            if (!Path.IsPathFullyQualified(value)) return false;
            string path = Path.GetFullPath(value);
            string? executable = GameLauncherService.GetGameExeName(game);
            if (executable is null || !File.Exists(Path.Join(path, executable))) return false;
            string configPath = Path.Join(path, "config.ini");
            if (!File.Exists(configPath) || new FileInfo(configPath).Length > 64 * 1024) return false;
            var config = GameConfigService.GetGameConfigIniAsync(path).GetAwaiter().GetResult();
            if (config?.GameVersion is null || config.GameBiz != game.GameBiz.Value) return false;

            string launcher = game.GameBiz.Value switch
            {
                GameBiz.hk4e_bilibili => LauncherConfigModel.BiliGI.Id,
                GameBiz.hkrpg_bilibili => LauncherConfigModel.BiliHSR.Id,
                GameBiz.nap_bilibili => LauncherConfigModel.BiliZZZ.Id,
                _ when game.GameBiz.IsGlobalServer() => LauncherConfigModel.HoYoverse.Id,
                _ => LauncherConfigModel.miHoYo.Id,
            };
            int changed = target.Execute("""
                INSERT INTO GameEntry (GameId, GameBiz, LauncherId, InstallPath, Removable, IsPinned, PinnedOrder)
                VALUES (@id, @biz, @launcher, @path, 0, 0, 0)
                ON CONFLICT(GameId) DO UPDATE SET InstallPath=excluded.InstallPath
                WHERE GameEntry.InstallPath IS NULL AND GameEntry.GameBiz=excluded.GameBiz AND GameEntry.LauncherId=excluded.LauncherId;
                """, new { id = game.Id, biz = game.GameBiz.Value, launcher, path }, transaction);
            _summary.Games += changed;
            return changed > 0;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (ArgumentException) { return false; }
        catch (NotSupportedException) { return false; }
    }

    private static GameId? ParseGameId(string scoped)
    {
        int split = scoped.IndexOf('-');
        return split > 0 ? GetKnownGame(scoped[..split], scoped[(split + 1)..]) : null;
    }

    private static GameId? GetKnownGame(string biz, string id)
    {
        string? expected = biz switch
        {
            GameBiz.hyg_cn => GameId.hyg_cn,
            GameBiz.hyg_global => GameId.hyg_global,
            _ => GameId.FromGameBiz(biz)?.Id,
        };
        return expected == id ? new GameId(id, biz) : null;
    }

    private void ImportSettings()
    {
        if (!HasColumns("Setting", SettingFields)) return;
        var settings = source.Query<(string, string, string)>("""
            SELECT Key, GameId, Value FROM Setting
            WHERE typeof(Key)='text' AND typeof(GameId)='text' AND typeof(Value)='text'
                AND length(GameId)<=96 AND length(Value)<=4096
                AND ((GameId='' AND Key IN ('CloseWindowOption','EnableBannerAndPost','DisableGameNoticeRedHot','VideoBgVolume','PlayTimeDayStartHour'))
                    OR (GameId<>'' AND Key IN ('CustomBg', 'InstallPath')));
            """);
        foreach (var (key, gameId, value) in settings)
        {
            if (gameId.Length == 0 && IsPreference(key, value))
            {
                if (InsertSetting(key, gameId, value)) _summary.Settings++;
                else _summary.Skipped++;
            }
            else if (gameId.Length != 0 && ParseGameId(gameId) is { } game)
            {
                bool accepted = key == "CustomBg" ? ImportWallpaper(gameId, value) : ImportGamePath(game, value);
                if (!accepted) _summary.Skipped++;
            }
            else _summary.Skipped++;
        }
    }

    private static bool IsPreference(string key, string value) => key switch
    {
        "CloseWindowOption" => value is "Hide" or "Exit" or "1" or "2",
        "EnableBannerAndPost" or "DisableGameNoticeRedHot" => bool.TryParse(value, out _),
        "VideoBgVolume" => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int volume) && volume is >= 0 and <= 100,
        "PlayTimeDayStartHour" => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int hour) && hour is >= 0 and <= 23,
        _ => false,
    };

    private bool InsertSetting(string key, string game, string value) => target.Execute(
        "INSERT INTO Setting(Key, GameId, Value) VALUES (@key, @game, @value) ON CONFLICT DO NOTHING;",
        new { key, game, value }, transaction) > 0;

    private bool ImportWallpaper(string game, string value)
    {
        if (value.Length == 0 || value != Path.GetFileName(value) ||
            value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            target.ExecuteScalar<bool>("SELECT EXISTS(SELECT 1 FROM Setting WHERE Key='CustomBg' AND GameId=@game);", new { game }, transaction))
            return false;

        string ext = Path.GetExtension(value).ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg")) return false;
        try
        {
            string path = Path.Join(sourceFolder, "bg", value);
            StarwardImport.CheckPath(path);
            using var input = File.OpenRead(path);
            if (input.Length < 8 || input.Length > WallpaperLimit) return false;
            byte[] image = new byte[(int)input.Length];
            input.ReadExactly(image);
            using var bytes = new MemoryStream(image, writable: false);
            using var stream = bytes.AsRandomAccessStream();
            var decoder = BitmapDecoder.CreateAsync(stream).AsTask().GetAwaiter().GetResult();
            if (decoder.PixelWidth is 0 or > 8192 || decoder.PixelHeight is 0 or > 8192 || decoder.FrameCount != 1 ||
                decoder.DecoderInformation.CodecId != (ext == ".png" ? BitmapDecoder.PngDecoderId : BitmapDecoder.JpegDecoderId))
                return false;
            using var bitmap = decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                new BitmapTransform { ScaledWidth = Math.Min(decoder.PixelWidth, 32), ScaledHeight = Math.Min(decoder.PixelHeight, 32) },
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage).AsTask().GetAwaiter().GetResult();

            string hash = Convert.ToHexStringLower(SHA256.HashData(image));
            string name = "import-" + hash + (ext == ".png" ? ".png" : ".jpg");
            string destination = files.WallpaperPath(name);
            if (File.Exists(destination))
            {
                StarwardImport.CheckPath(destination);
                using var existing = File.OpenRead(destination);
                if (existing.Length != image.Length || Convert.ToHexStringLower(SHA256.HashData(existing)) != hash) return false;
            }
            else if (!_stagedWallpapers.Contains(destination))
            {
                if (_wallpaperBytes + image.Length > 64 * 1024 * 1024) return false;
                _wallpaperBytes += image.Length;
                _stagedWallpapers.Add(destination);
                files.Stage(destination, image);
            }
            if (!InsertSetting("CustomBg", game, name)) return false;
            _summary.Wallpapers++;
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (InvalidDataException) { return false; }
        catch (COMException) { return false; }
        catch (ArgumentException) { return false; }
    }

    private void ImportLanguage()
    {
        if (File.Exists(files.Configuration)) return;
        string? language = null;
        try
        {
            string ini = Path.Join(sourceFolder, "config.ini");
            StarwardImport.CheckPath(ini);
            if (File.Exists(ini) && new FileInfo(ini).Length <= 64 * 1024)
                language = File.ReadLines(ini).FirstOrDefault(line => line.StartsWith("Language=", StringComparison.OrdinalIgnoreCase))?[9..].Trim();
            if (language is null)
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Starward");
                if (key?.GetValue("UserDataFolder") is string folder && Path.IsPathFullyQualified(folder) &&
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).Equals(sourceFolder, StringComparison.OrdinalIgnoreCase))
                    language = key.GetValue("Language") as string;
            }
            if (language is not { Length: > 0 and <= 32 } || language.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')) return;
            string name = CultureInfo.GetCultureInfo(language).Name;
            files.Stage(files.Configuration, Encoding.UTF8.GetBytes($"Language={name}\r\n"));
            _summary.Settings++;
        }
        catch (IOException) { _summary.Skipped++; }
        catch (UnauthorizedAccessException) { _summary.Skipped++; }
        catch (InvalidDataException) { _summary.Skipped++; }
        catch (ArgumentException) { _summary.Skipped++; }
    }
}
