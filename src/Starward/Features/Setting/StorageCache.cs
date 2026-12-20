using Dapper;
using Starward.Features.Database;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Starward.Features.Setting;

internal static partial class StorageCare
{
    private static readonly Regex OfficialName = new(@"^[a-f0-9]{32}_\d{12,22}\.(webm|webp|mp4|jpg|png)$");
    private static readonly ConcurrentDictionary<string,byte> Used = new(StringComparer.OrdinalIgnoreCase);
    private const long ImageLimit=96L*1024*1024;

    internal static void Touch(string file)
    {
        if (!Used.TryAdd(file,0)) return;
        try
        {
            if (Regular(file) && File.GetLastAccessTimeUtc(file)<DateTime.UtcNow.AddDays(-1))
                File.SetLastAccessTimeUtc(file,DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool CacheInUse(string path) => Used.ContainsKey(path) ||
        (path.EndsWith(".tmp",StringComparison.OrdinalIgnoreCase) && Used.ContainsKey(path[..^4]));

    // Record only known official filenames, never URLs, local paths or account data.
    internal static void RecordCatalogue(string game,IEnumerable<string?> urls)
    {
        string names=string.Join('|',urls.Select(Path.GetFileName).OfType<string>().Where(x=>OfficialName.IsMatch(x)).Distinct().Order());
        if (names.Length==0) return;
        string prior=AppConfig.GetValue("","PlusArtwork",game);
        if (names==prior) return;
        string old=AppConfig.GetValue("","PlusReplaced",game);
        string retired=string.Join('|',prior.Split('|').Concat(old.Split('|')).Where(x=>OfficialName.IsMatch(x))
            .Except(names.Split('|')).Take(64));
        if (AppConfig.TrySetValue(names,"PlusArtwork",game)) AppConfig.TrySetValue(retired,"PlusReplaced",game);
    }

    private static void AddCacheCandidates(PlusPaths paths,List<Item> items,bool manual)
    {
        var now=DateTime.UtcNow;
        static DateTime Last(FileInfo file) => file.LastAccessTimeUtc>file.LastWriteTimeUtc ? file.LastAccessTimeUtc : file.LastWriteTimeUtc;
        void Add(FileInfo file,string kind) => items.Add(new(file.FullName,kind,file.Length,file.LastWriteTimeUtc.Ticks.ToString()));
        var cache=Path.Combine(paths.Cache,"cache");
        if (SafeDir(cache))
        {
            var files=new DirectoryInfo(cache).GetFiles().Where(f=>Regular(f.FullName)).ToArray();
            var images=files.Where(f=>CacheName.IsMatch(f.Name)).OrderBy(Last).ToList();
            long total=images.Sum(f=>f.Length);
            foreach (var file in images)
            {
                if (CacheInUse(file.FullName)) continue;
                if (Last(file)<now.AddDays(-30) || (total>ImageLimit && Last(file)<now.AddDays(-7)))
                {
                    Add(file,Images);
                    total-=file.Length;
                }
            }
            foreach (var tmp in files.Where(f=>f.Extension==".tmp" && CacheName.IsMatch(Path.GetFileNameWithoutExtension(f.Name))))
                if (!CacheInUse(tmp.FullName) && Last(tmp)<now.AddDays(-14) && Regular(tmp.FullName[..^4])) Add(tmp,Images);
        }

        var bg=Path.Combine(paths.Cache,"bg");
        if (!manual || !SafeDir(bg) || paths.Cache!=PlusIdentity.Paths.Cache) return;
        using var db=DatabaseService.CreateConnection();
        var keep=db.Query<string>("SELECT Value FROM Setting WHERE Key IN ('PlusArtwork','Bg','CustomBg') AND Value IS NOT NULL")
            .SelectMany(s=>s.Split('|')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var replaced=db.Query<string>("SELECT Value FROM Setting WHERE Key='PlusReplaced' AND Value IS NOT NULL")
            .SelectMany(s=>s.Split('|')).Where(x=>OfficialName.IsMatch(x)).Except(keep).ToHashSet();
        foreach (var file in new DirectoryInfo(bg).GetFiles())
        {
            if (!Regular(file.FullName) || CacheInUse(file.FullName) || Last(file)>=now.AddDays(-30)) continue;
            if (replaced.Contains(file.Name)) Add(file,Wallpapers);
            else if (file.Extension==".tmp" && OfficialName.IsMatch(file.Name[..^4]) && Regular(file.FullName[..^4])) Add(file,Wallpapers);
        }
    }
}
