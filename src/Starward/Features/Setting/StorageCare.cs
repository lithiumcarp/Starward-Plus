using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;

namespace Starward.Features.Setting;

internal static partial class StorageCare
{
    internal record Item(string Folder, string Kind, long Bytes, string Fingerprint);
    internal record Summary(long[] Sizes, List<Item> Items, int Skipped);
    internal const string Versions = "旧版程序", Snapshots = "自动备份", Images = "网络缓存", Wallpapers = "已替换的官方壁纸", History = "历史备份";
    private static readonly object Gate = new();
    private static readonly string AppDir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    private static readonly string Home = Path.GetDirectoryName(AppDir)!;
    private static readonly string Pointer = Path.Combine(Home,"StarwardPlus.current");
    private static readonly Regex BackupName = new(@"^BeforeInstall-\d{8}-\d{6}-\d{3}$");
    private static readonly Regex CacheName = new(@"^[0-9A-F]{48}$");
    private static readonly Regex PackageName = new(@"^app-(\d+\.\d+\.\d+)(-preview\.\d+)?$");
    internal static bool AutoVersions => AppConfig.GetValue(true,"AutoVersions");
    internal static bool AutoSnapshots => AppConfig.GetValue(true,"AutoSnapshots");
    internal static bool AutoImages => AppConfig.GetValue(true,"AutoImages");

    [DllImport("shell32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string id);

    internal static void SetIdentity()
    {
        if (Entry != null && !Environment.GetCommandLineArgs().Contains("--plus-verify"))
            SetCurrentProcessExplicitAppUserModelID("LithiumCarp.StarwardPlus");
    }

    internal static string? Entry
    {
        get
        {
            try
            {
                var file = Path.Combine(Home,"StarwardPlus.Launch.exe");
                if (Path.GetFileName(AppDir) != "app-"+PlusIdentity.Version || !Regular(file) ||
                    !Regular(Path.Combine(AppDir,"StarwardPlus.installed")) || !Regular(Pointer) ||
                    File.ReadLines(Pointer).FirstOrDefault()!=PlusIdentity.Version) return null;
                var location=StorageLocation.Read(Path.Combine(Home,StorageLocation.FileName));
                location.Validate();
                return Path.TrimEndingDirectorySeparator(location.Root).Equals(
                    Path.TrimEndingDirectorySeparator(PlusIdentity.Paths.Root),StringComparison.OrdinalIgnoreCase) ? file : null;
            }
            catch { return null; }
        }
    }

    internal static async Task<bool> RunEntryAsync(string arguments)
    {
        if (Entry is not string file) return false;
        using var p=Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute=false, WorkingDirectory=Home });
        if (p==null) return false;
        await p.WaitForExitAsync();
        return p.ExitCode==0;
    }

    internal static async Task AfterLaunchAsync(Window window)
    {
        try
        {
            await Task.Delay(15000);
            if (window.Content?.XamlRoot==null || Entry==null) return;
            bool versions=AutoVersions, backups=AutoSnapshots, images=AutoImages;
            string ready=Path.Combine(AppDir,"Plus.ready");
            bool first=!File.Exists(ready);
            string[] state=File.ReadAllLines(Pointer);
            string pending=state.ElementAtOrDefault(2)??"";
            string marker=Path.Combine(PlusIdentity.Paths.Backups, BackupName.IsMatch(pending)?pending:"", ".plus-pending");
            bool newBackup=File.Exists(marker);
            if (first || newBackup)
            {
                if (!await RunEntryAsync("--verify-files "+PlusIdentity.Version) || Entry==null || window.Content?.XamlRoot==null) return;
                if (first) using (File.Open(ready,FileMode.CreateNew,FileAccess.Write,FileShare.None)) { }
                await Task.Run(()=>ConfirmBackup(PlusIdentity.Paths.Backups,pending));
            }
            await Task.Run(() =>
            {
                if (Entry==null) return;
                bool retry=versions && Directory.EnumerateDirectories(Home,"app-*").Take(2).Count()>1;
                if (!first && !newBackup && File.GetLastWriteTimeUtc(ready)>DateTime.UtcNow.AddDays(-1)) return;
                if (retry || backups || images)
                    Clean(Scan(false,retry,backups,images).Items,false);
                if (backups && AutoSnapshots && Entry != null) CompressSnapshots(PlusIdentity.Paths,false);
                if (Regular(ready)) File.SetLastWriteTimeUtc(ready,DateTime.UtcNow);
            });
        }
        catch (Exception e) { AppConfig.GetLogger<StorageCareLog>().LogWarning(e,"Post-upgrade maintenance deferred"); }
    }
    private sealed class StorageCareLog { }

    static bool Linked(string path) => (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0;
    static bool Regular(string file) => File.Exists(file) && !Linked(file);
    static bool SafeDir(string path) => Directory.Exists(path) && !Linked(path);
    static string Hash(string file)
    {
        using var input=File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    static IEnumerable<string> Tree(string path)
    {
        if (!SafeDir(path)) throw new IOException("目录已移动或存在链接");
        foreach (var child in Directory.EnumerateFileSystemEntries(path))
        {
            if (Linked(child)) throw new IOException("跳过链接");
            if (Directory.Exists(child))
            {
                foreach (string file in Tree(child)) yield return file;
            }
            else yield return child;
        }
    }

    internal static Item? InspectVersion(string home,string folder,Version active)
    {
        var match=PackageName.Match(Path.GetFileName(folder));
        if (!match.Success || !Version.TryParse(match.Groups[1].Value,out var old) || old>=active ||
            !SafeDir(home) || !SafeDir(folder) || Path.GetDirectoryName(folder)!=home) return null;
        var catalog=Path.Combine(home,"manifests");
        var manifest=Path.Combine(catalog,match.Value[4..]+".sha256");
        if (!SafeDir(catalog) || !Regular(manifest)) return null;
        var expected=File.ReadLines(manifest).ToDictionary(x=>x[66..],x=>x[..64],StringComparer.OrdinalIgnoreCase);
        if (!expected.ContainsKey("StarwardPlus.exe") || !expected.ContainsKey("StarwardPlus.dll")) return null;
        bool marked=false;
        long bytes=0;
        foreach (var file in Tree(folder))
        {
            var name=Path.GetRelativePath(folder,file);
            if (name.Split(Path.DirectorySeparatorChar)[0] is "UserData" or "HoYoGame" or "Backups" or "WebView2" or "StarwardPlus.Development") return null;
            var info=new FileInfo(file);
            if (name=="StarwardPlus.installed") marked=File.ReadAllText(file).Trim()=="StarwardPlus.Installation.v1";
            else if (name=="Plus.ready" && info.Length==0) { }
            else if (!expected.Remove(name,out var hash) || Hash(file)!=hash) return null;
            bytes+=info.Length;
        }
        return marked && expected.Count==0 ? new(folder,Versions,bytes,Hash(manifest)) : null;
    }

    static Item? Backup(string folder,bool confirming=false)
    {
        if (!BackupName.IsMatch(Path.GetFileName(folder)) || !SafeDir(folder)) return null;
        var files=Directory.GetFileSystemEntries(folder).Order(StringComparer.Ordinal).ToArray();
        if (files.Any(x=>!Regular(x))) return null;
        if (!confirming && File.Exists(Path.Combine(folder,Archive)))
            return ReadArchive(folder,files);
        string db=Path.Combine(folder,"StarwardDatabase.db");
        if (!Regular(db)) return null;
        using (var f=File.OpenRead(db))
        {
            Span<byte> header=stackalloc byte[16];
            if (f.Length<512 || f.Read(header)!=16 || !header.SequenceEqual("SQLite format 3\0"u8)) return null;
        }
        string fingerprint="";
        long bytes=0;
        foreach (var file in files)
        {
            bytes+=new FileInfo(file).Length;
            var name=Path.GetFileName(file);
            if (name==".plus-confirmed" || (confirming && name==".plus-pending")) continue;
            if (name!="config.ini" && !Regex.IsMatch(name,@"^(StarwardDatabase|GameFile)\.db(-wal|-shm|-journal)?$")) return null;
            fingerprint+=name+":"+Hash(file)+"\n";
        }
        var seal=Path.Combine(folder,".plus-confirmed");
        bool managed=Regular(seal);
        if (managed && File.ReadAllText(seal)!=fingerprint) return null;
        return new(folder,managed?Snapshots:History,bytes,fingerprint);
    }

    internal static void ConfirmBackup(string backups,string name)
    {
        if (!BackupName.IsMatch(name) || !SafeDir(backups)) return;
        var folder=Path.Combine(backups,name);
        string pending=Path.Combine(folder,".plus-pending");
        if (!SafeDir(folder) || !Regular(pending) || File.ReadAllText(pending)!=PlusIdentity.Version) return;
        if (Backup(folder,true) is not Item item) return;
        var seal=Path.Combine(folder,".plus-confirmed");
        if (!File.Exists(seal))
        {
            using var writer=new StreamWriter(new FileStream(seal,FileMode.CreateNew,FileAccess.Write));
            writer.Write(item.Fingerprint);
        }
        File.Delete(pending);
    }

    internal static List<Item> Candidates(PlusPaths paths,bool legacy,bool backups,bool images)
    {
        List<Item> items=[];
        if (!SafeDir(paths.Root)) return items;
        if (backups && SafeDir(paths.Backups))
        {
            HashSet<string> seen=[];
            foreach (var dir in Directory.EnumerateDirectories(paths.Backups,"BeforeInstall-*").OrderDescending(StringComparer.Ordinal))
            {
                if (!legacy && !File.Exists(Path.Combine(dir,".plus-confirmed"))) continue;
                if (Backup(dir) is not Item item || (!legacy && item.Kind==History)) continue;
                if (!seen.Add(item.Fingerprint) || seen.Count>3) items.Add(item);
            }
        }
        if (images && SafeDir(paths.Cache)) AddCacheCandidates(paths,items,legacy);
        return items;
    }

    internal static Summary Scan(bool manual=true,bool versions=true,bool backups=true,bool images=true)
    {
        lock (Gate)
        {
            var paths=PlusIdentity.Paths;
            bool installed=Entry!=null;
            List<Item> items=Candidates(paths,manual,backups,images);
            int skipped=0;
            long Size(string path)
            {
                try { return SafeDir(path)? Tree(path).Sum(x=>new FileInfo(x).Length):0; }
                catch { skipped++; return 0; }
            }
            long[] sizes=new long[5];
            if (manual) sizes=[Size(installed?Home:AppDir),Size(paths.UserData),Size(paths.Cache),Size(paths.Backups),Size(paths.WebView2)+Size(paths.Logs)];
            if (versions && installed && Regular(Path.Combine(AppDir,"Plus.ready")))
                foreach (var folder in Directory.EnumerateDirectories(Home,"app-*").Where(x=>!x.Equals(AppDir,StringComparison.OrdinalIgnoreCase)))
                {
                    try
                    {
                        if (InspectVersion(Home,folder,Version.Parse(PlusIdentity.Version)) is Item item) items.Add(item);
                        else skipped++;
                    }
                    catch { skipped++; }
                }
            return new(sizes,items,skipped);
        }
    }

    internal static long Clean(List<Item> approved,bool manual)
    {
        lock (Gate)
        {
            if (approved.Count==0) return 0;
            var wanted=approved.ToHashSet();
            long total=0;
            var current=Scan(manual,approved.Any(x=>x.Kind==Versions),approved.Any(x=>x.Kind is Snapshots or History),approved.Any(x=>x.Kind is Images or Wallpapers));
            foreach (var item in current.Items.Where(wanted.Contains))
            try
            {
                if (!manual && (Entry==null || (item.Kind==Versions && !AutoVersions) ||
                    (item.Kind==Snapshots && !AutoSnapshots) || (item.Kind==Images && !AutoImages))) continue;
                if (item.Kind is Images or Wallpapers)
                {
                    if (item.Kind==Wallpapers && !manual) continue;
                    if (!Regular(item.Folder) || CacheInUse(item.Folder)) continue;
                    var info=new FileInfo(item.Folder);
                    if (info.Length!=item.Bytes || info.LastWriteTimeUtc.Ticks.ToString()!=item.Fingerprint) continue;
                    using (File.Open(item.Folder,FileMode.Open,FileAccess.Read,FileShare.None)) { }
                    File.Delete(item.Folder);
                }
                else
                {
                    if (item.Kind==Versions && (Entry==null || !Regular(Path.Combine(AppDir,"Plus.ready")))) continue;
                    var files=Tree(item.Folder).ToArray();
                    // Probe every file before removing anything. Never recurse through an unknown directory.
                    foreach (var file in files)
                        using (File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None)) { }
                    if (item.Kind==Versions)
                    {
                        if (InspectVersion(Home,item.Folder,Version.Parse(PlusIdentity.Version))!=item || Entry==null) continue;
                    }
                    else if (Backup(item.Folder)!=item) continue;
                    if (!Tree(item.Folder).SequenceEqual(files)) continue;
                    foreach (var file in files) File.Delete(file);
                    foreach (var dir in files.Select(Path.GetDirectoryName).Distinct().OrderByDescending(x=>x!.Length))
                    {
                        var parent=dir;
                        while (parent!=item.Folder && parent!=null && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
                        {
                            Directory.Delete(parent);
                            parent=Path.GetDirectoryName(parent);
                        }
                    }
                    Directory.Delete(item.Folder);
                }
                total+=item.Bytes;
            }
            catch (Exception e) { AppConfig.GetLogger<StorageCareLog>().LogWarning(e,"Maintenance item deferred"); }
            return total;
        }
    }
}
