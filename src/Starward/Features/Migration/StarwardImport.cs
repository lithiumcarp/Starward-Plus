using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Win32.SafeHandles;
using Starward.Features.Database;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Starward.Features.Migration;

internal static class StarwardImport
{
    private const string DatabaseFile = "StarwardDatabase.db";
    private const long SnapshotLimit = 512L * 1024 * 1024;

    internal static int Run(string[] args)
    {
        if (args.Length != 3 || !Path.IsPathFullyQualified(args[1]) || !Path.IsPathFullyQualified(args[2]))
            return 1;

        try
        {
            string source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[1]));
            string report = Path.GetFullPath(args[2]);
            CheckPath(report);
            if (Contains(source, report)) return 1;
            using var output = new StreamWriter(new FileStream(report, FileMode.CreateNew, FileAccess.Write), Encoding.UTF8);
            try
            {
                var summary = Import(source);
                output.WriteLine(summary.ResultText);
                if (summary.Skipped > 0)
                    output.WriteLine($"已保留 Plus 中的同项记录，或跳过不兼容项目，共 {summary.Skipped} 项。");
                return 0;
            }
            catch (Exception ex)
            {
                output.WriteLine("原版数据未导入。可继续使用 Starward Plus。");
                output.WriteLine(ex is InvalidDataException ? ex.Message : "无法完整读取或保存数据。请关闭两个启动器，检查目录和磁盘后重试。");
                return 1;
            }
        }
        catch { return 1; }
    }

    private static ImportSummary Import(string source)
    {
        string app = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        if (!File.Exists(Path.Combine(app, "StarwardPlus.installed")))
            throw new InvalidDataException("请使用 Starward Plus 安装向导导入。");
        var storage = StorageLocation.Read(StorageLocation.Find(app)!);
        storage.Validate();
        string root = Path.TrimEndingDirectorySeparator(storage.Root);
        if (Contains(source, root) || Contains(root, source) || Contains(source, app) || Contains(app, source))
            throw new InvalidDataException("原版数据与 Plus 目录必须独立。");
        CheckPath(source);
        CheckPath(root);
        var paths = new PlusPaths(root, storage.Id);
        string destination = Path.Combine(paths.UserData, DatabaseFile);
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            CheckPath(destination + suffix);
        CheckPath(Path.Combine(paths.UserData, "bg"));
        CheckPath(paths.Configuration);
        if (File.Exists(Path.Combine(source, StorageLocation.MarkerName)) ||
            Directory.GetParent(source) is { } parent && File.Exists(Path.Combine(parent.FullName, StorageLocation.MarkerName)))
            throw new InvalidDataException("选择的文件夹属于 Starward Plus，请选择原版 Starward 的数据目录。");

        var instance = AppInstance.FindOrRegisterForKey("StarwardPlus.Main." + paths.InstanceSuffix);
        if (!instance.IsCurrent)
            throw new InvalidDataException("请完全退出 Starward Plus 后重试导入。");
        try
        {
            // Stage the snapshot outside both products. SQLite never opens the source files.
            var snapshot = Directory.CreateTempSubdirectory("starward-import-");
            try { return MergeSnapshot(source, paths, destination, snapshot.FullName); }
            finally
            {
                try { snapshot.Delete(recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        finally { instance.UnregisterKey(); }
    }

    private static ImportSummary MergeSnapshot(string source, PlusPaths paths, string destination, string scratch)
    {
        string snapshotFile = Path.Combine(scratch, DatabaseFile);
        Snapshot(Path.Combine(source, DatabaseFile), snapshotFile, destination);
        using var original = Open(snapshotFile, SqliteOpenMode.ReadOnly);
        original.Execute("PRAGMA query_only=ON;");
        int version = original.ExecuteScalar<int>("PRAGMA user_version;");
        if (version < 1 || version > DatabaseService.SchemaVersion)
            throw new InvalidDataException($"原版数据库版本 {version} 超出此版本 Plus 支持的导入范围。");
        ValidateIntegrity(original);

        bool exists = File.Exists(destination);
        if (!exists && (File.Exists(destination + "-wal") || File.Exists(destination + "-shm") || File.Exists(destination + "-journal")))
            throw new InvalidDataException("Plus 数据库文件缺失但仍有恢复文件，请先恢复数据库。");

        Directory.CreateDirectory(paths.UserData);
        string candidate = exists ? destination : Path.Combine(paths.UserData, $".import-{Guid.NewGuid():N}.db");
        using var assets = new ImportFiles(paths);
        try
        {
            ImportSummary summary;
            using (var target = Open(candidate, exists ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadWriteCreate))
            {
                if (!exists) DatabaseService.InitializeSchema(target, useWal: false);
                if (target.ExecuteScalar<int>("PRAGMA user_version;") != DatabaseService.SchemaVersion)
                    throw new InvalidDataException("请先正常启动一次新版 Starward Plus，完成数据库更新后再重试导入。");

                // A write transaction keeps the checked changes private until commit.
                using var transaction = target.BeginTransaction(deferred: false);
                summary = new ImportSelection(original, target, transaction, source, assets).Merge();
                ValidateIntegrity(target, transaction);
                assets.Publish();
                transaction.Commit();
            }
            if (!exists) File.Move(candidate, destination);
            assets.Complete();
            return summary;
        }
        finally
        {
            if (!exists)
            {
                try { File.Delete(candidate); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static SqliteConnection Open(string filename, SqliteOpenMode mode)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = filename,
            Mode = mode,
            Pooling = false,
            DefaultTimeout = 3,
        }.ToString());
        try
        {
            db.Open();
            db.Execute("PRAGMA trusted_schema=OFF; PRAGMA busy_timeout=3000;");
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    private static void ValidateIntegrity(SqliteConnection db, SqliteTransaction? tx = null)
    {
        if (db.ExecuteScalar<string>("PRAGMA quick_check(1);", transaction: tx, commandTimeout: 10) != "ok")
            throw new InvalidDataException("数据库完整性检查未通过。");
    }

    private static void Snapshot(string original, string snapshot, string destination)
    {
        CheckPath(original);
        CheckPath(original + "-wal");
        // Deny writers until both files have been copied. A live writer can be retried after closing the original app.
        using var main = File.Open(original, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var wal = File.Exists(original + "-wal") ? File.OpenRead(original + "-wal") : null;
        if (File.Exists(original + "-journal"))
            throw new InvalidDataException("原版数据库存在待恢复的事务，请先让原版完成恢复后关闭，再重试。");
        if (main.Length < 100 || main.Length > SnapshotLimit || (wal?.Length ?? 0) > SnapshotLimit - main.Length)
            throw new InvalidDataException("原版数据库为空或超出本次导入的大小上限。");

        if (File.Exists(destination))
        {
            using var existing = File.Open(destination, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            CheckOwnedFile(existing, main);
            foreach (string suffix in new[] { "-wal", "-shm", "-journal" })
            {
                if (!File.Exists(destination + suffix)) continue;
                using var sidecar = File.Open(destination + suffix, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                CheckOwnedFile(sidecar, main);
            }
        }

        using (var output = new FileStream(snapshot, FileMode.CreateNew, FileAccess.Write))
            main.CopyTo(output);
        if (wal is not null)
        {
            using var output = new FileStream(snapshot + "-wal", FileMode.CreateNew, FileAccess.Write);
            wal.CopyTo(output);
        }
    }

    private static bool Contains(string root, string path)
        => path.Equals(root, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    // Refuse junctions, symbolic links and other redirected paths during a migration.
    internal static void CheckPath(string path)
    {
        for (string? part = path; !string.IsNullOrEmpty(part); part = Path.GetDirectoryName(part))
        {
            try
            {
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("导入路径包含系统链接或重定向，请选择实际所在目录。");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static void CheckOwnedFile(FileStream candidate, FileStream original)
    {
        if (!GetFileInformationByHandle(candidate.SafeFileHandle, out var left)
            || !GetFileInformationByHandle(original.SafeFileHandle, out var right)
            || left.Links != 1
            || left.Volume == right.Volume && left.IndexHigh == right.IndexHigh && left.IndexLow == right.IndexLow)
            throw new InvalidDataException("Plus 数据库与原版存在文件链接冲突，已跳过导入。");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public uint CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
}

// Publish files before their database references. A failed commit removes only files created by this import.
internal sealed class ImportFiles(PlusPaths paths) : IDisposable
{
    private readonly List<(string Destination, byte[] Data)> _pending = new();
    private readonly List<string> _published = new();
    private bool _complete;

    internal string Configuration => paths.Configuration;
    internal string WallpaperPath(string name) => Path.Join(paths.UserData, "bg", name);
    internal void Stage(string destination, byte[] bytes) => _pending.Add((destination, bytes));

    public void Publish()
    {
        foreach (var (destination, data) in _pending)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                    stream.Write(data);
                File.Move(temporary, destination);
                _published.Add(destination);
            }
            finally { File.Delete(temporary); }
        }
    }

    public void Complete() => _complete = true;

    public void Dispose()
    {
        if (_complete) return;
        foreach (string path in _published)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
