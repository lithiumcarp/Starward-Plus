using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace Starward.Features.Setting;

internal static partial class StorageCare
{
    private const string Archive = "Snapshot.zip";
    private const string Receipt = ".plus-archive";
    internal record ArchiveResult(int Count,long Saved,int Failed);

    // The ZIP is directly usable in Explorer. The receipt binds its bytes to
    // the original file list, so retention never treats a modified ZIP as ours.
    private static Item? ReadArchive(string folder,string[] files)
    {
        if (files.Any(p=>Path.GetFileName(p) is not (Archive or Receipt or ".plus-confirmed"))) return null;
        string receipt=Path.Combine(folder,Receipt), zip=Path.Combine(folder,Archive), seal=Path.Combine(folder,".plus-confirmed");
        if (!Regular(receipt) || new FileInfo(receipt).Length>4096 || !Regular(zip)) return null;
        var lines=File.ReadAllLines(receipt);
        if (lines.Length<2 || lines[0]!=Hash(zip)) return null;
        string fingerprint=string.Join('\n',lines.Skip(1))+"\n";
        bool managed=Regular(seal);
        if (managed && File.ReadAllText(seal)!=fingerprint) return null;
        return new(folder,managed?Snapshots:History,files.Sum(x=>new FileInfo(x).Length),fingerprint);
    }

    internal static ArchiveResult CompressSnapshots(PlusPaths paths,bool includeHistory)
    {
        lock (Gate)
        {
            long saved=0;
            int count=0, failed=0;
            if (!SafeDir(paths.Root) || !SafeDir(paths.Backups)) return new(0,0,0);
            bool keepNewest=true;
            foreach (string folder in Directory.EnumerateDirectories(paths.Backups,"BeforeInstall-*").OrderDescending(StringComparer.Ordinal))
            {
                try
                {
                    if (!includeHistory && !Regular(Path.Combine(folder,".plus-confirmed"))) continue;
                    if (Backup(folder) is not Item item || File.Exists(Path.Combine(folder,Archive))) continue;
                    if (keepNewest) { keepNewest=false; continue; }
                    if (!includeHistory && (item.Kind!=Snapshots || !AutoSnapshots || Entry==null)) break;
                    long delta=Pack(item);
                    if (delta>0) { saved+=delta; count++; }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    failed++;
                    AppConfig.GetLogger<StorageCareLog>().LogWarning(ex,"Backup compression deferred");
                }
            }
            return new(count,saved,failed);
        }
    }

    private static long Pack(Item item)
    {
        string folder=item.Folder, path=Path.Combine(folder,Archive), receipt=Path.Combine(folder,Receipt);
        string temp=Path.Combine(folder,Path.GetRandomFileName());
        var originals=Directory.GetFiles(folder).Where(p=>Path.GetFileName(p)!=".plus-confirmed").Order(StringComparer.Ordinal).ToArray();
        var expected=originals.ToDictionary(p=>Path.GetFileName(p)!,p=>Hash(p),StringComparer.Ordinal);
        if (expected.Count==0 || string.Concat(expected.OrderBy(x=>x.Key,StringComparer.Ordinal).Select(x=>x.Key+":"+x.Value+"\n"))!=item.Fingerprint) return 0;
        foreach (var file in originals)
            using (File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None)) { }
        var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        try
        {
            using (output)
            {
                using (var zip=new ZipArchive(output,ZipArchiveMode.Create,true))
                    foreach (var file in originals) zip.CreateEntryFromFile(file,Path.GetFileName(file),CompressionLevel.Optimal);
                output.Flush(true);
            }
            // No originals are removed until every entry round-trips, the final
            // ZIP is on disk, and the source set has been rechecked.
            using (var zip=ZipFile.OpenRead(temp))
            {
                var remaining=new Dictionary<string,string>(expected);
                foreach (var entry in zip.Entries)
                {
                    using var stream=entry.Open();
                    if (!remaining.Remove(entry.FullName,out var hash) || Convert.ToHexString(SHA256.HashData(stream))!=hash)
                        throw new InvalidDataException("备份解压校验失败");
                }
                if (remaining.Count!=0) throw new InvalidDataException("备份项目缺失");
            }
            long delta=originals.Sum(x=>new FileInfo(x).Length)-new FileInfo(temp).Length;
            if (delta<=4096) return 0;
            string checksum=Hash(temp);
            File.Move(temp,path,false);
            using var verified=File.OpenRead(path);
            if (Convert.ToHexString(SHA256.HashData(verified))!=checksum) throw new InvalidDataException("归档校验失败");
            using (var stream=new FileStream(receipt,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                stream.Write(System.Text.Encoding.UTF8.GetBytes(checksum+"\n"+item.Fingerprint));
                stream.Flush(true);
            }
            if (!SafeDir(folder) || originals.Any(p=>!Regular(p) || Hash(p)!=expected[Path.GetFileName(p)]))
                throw new IOException("原备份已变化");
            if (Directory.GetFileSystemEntries(folder).Any(p=>Path.GetFileName(p) is not (Archive or Receipt or ".plus-confirmed") && !originals.Contains(p)))
                throw new IOException("目录内容已变化");
            foreach (var file in originals)
            {
                if (!Regular(file) || Hash(file)!=expected[Path.GetFileName(file)]) throw new IOException("备份文件已变化");
                File.Delete(file);
            }
            return delta-new FileInfo(receipt).Length;
        }
        finally { if (Regular(temp)) File.Delete(temp); }
    }
}
