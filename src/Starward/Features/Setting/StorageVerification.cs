using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace Starward.Features.Setting;

internal static class StorageVerification
{
    internal static List<string> Run()
    {
        List<string> checks=[];
        void Check(bool ok,string name)
        {
            if (!ok) throw new InvalidOperationException(name);
            checks.Add(name);
        }
        var root=Directory.CreateTempSubdirectory("PlusStorageTest-");
        try
        {
            var paths=new PlusPaths(root.FullName);
            paths.EnsureWritable();
            string old=Directory.CreateDirectory(Path.Combine(paths.Root,"app-1.2.1")).FullName;
            var version=new Version(1,2,2);
            string file=Path.Combine(old,"StarwardPlus.exe");
            File.WriteAllText(file,"fixture");
            File.Copy(file,Path.ChangeExtension(file,".dll"));
            var hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
            var catalog=Directory.CreateDirectory(Path.Combine(paths.Root,"manifests"));
            File.WriteAllLines(Path.Combine(catalog.FullName,"1.2.1.sha256"),[hash+"  StarwardPlus.exe",hash+"  StarwardPlus.dll"]);
            Check(StorageCare.InspectVersion(paths.Root,old,version)==null,"Unmarked tree is excluded");
            File.WriteAllText(Path.Combine(old,"StarwardPlus.installed"),"StarwardPlus.Installation.v1");
            Check(StorageCare.InspectVersion(paths.Root,old,version)!=null,"Only matching managed files qualify");
            Check(StorageCare.InspectVersion(paths.Root,old,new Version(1,2,1))==null,"Current version is protected");
            File.AppendAllText(file,"edited");
            Check(StorageCare.InspectVersion(paths.Root,old,version)==null,"Modified payload is protected");
            File.WriteAllText(file,"fixture");
            File.WriteAllText(Path.Combine(old,"personal.txt"),"keep");
            Check(StorageCare.InspectVersion(paths.Root,old,version)==null,"Additional user files protect entire program directory");
            for(int i=0;i<7;i++)
            {
                string name=$"BeforeInstall-2026120{i+1}-010203-123";
                string dir=Directory.CreateDirectory(Path.Combine(paths.Backups,name)).FullName;
                byte[] bytes=new byte[512];
                "SQLite format 3\0"u8.CopyTo(bytes);
                bytes[33]=(byte)Math.Min(i,4);
                File.WriteAllBytes(Path.Combine(dir,"StarwardDatabase.db"),bytes);
                File.WriteAllBytes(Path.Combine(dir,"GameFile.db"),bytes);
                File.WriteAllBytes(Path.Combine(dir,"GameFile.db-wal"),bytes);
                File.WriteAllText(Path.Combine(dir,".plus-pending"),PlusIdentity.Version);
                if(i!=6) StorageCare.ConfirmBackup(paths.Backups,name);
            }
            var candidates=StorageCare.Candidates(paths,false,true,false);
            Check(candidates.Count==3 && candidates.All(x=>!x.Folder.Contains("20261207")),"Retain three distinct snapshots and protect failed updates");
            File.WriteAllText(Path.Combine(candidates.First().Folder,"manual.txt"),"keep");
            Check(StorageCare.Candidates(paths,false,true,false).Count==2,"Skip backup with user additions");
            var cache=Directory.CreateDirectory(Path.Combine(paths.Cache,"cache"));
            foreach(var name in new[]{new string('A',48),"personal.png","download.tmp"})
            {
                string path=Path.Combine(cache.FullName,name);
                File.WriteAllText(path,"fixture");
                File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-40));
                File.SetLastAccessTimeUtc(path,DateTime.UtcNow.AddDays(-40));
            }
            Check(StorageCare.Candidates(paths,false,false,true).Count==1,"Only expired hashed image is eligible");
            var stale=Path.Combine(cache.FullName,new string('B',48)+".tmp");
            File.WriteAllText(stale,"partial");
            File.SetLastWriteTimeUtc(stale,DateTime.UtcNow.AddDays(-45));
            File.SetLastAccessTimeUtc(stale,DateTime.UtcNow.AddDays(-45));
            Check(StorageCare.Candidates(paths,true,false,true).All(x=>x.Folder!=stale),"Partial image with no complete replacement survives");
            File.WriteAllText(stale[..^4],"finished");
            Check(StorageCare.Candidates(paths,true,false,true).Any(x=>x.Folder==stale),"Superseded stale image partial can be removed");
            var newest=Path.Combine(paths.Backups,"BeforeInstall-20261209-010203-123");
            var historic=Path.Combine(paths.Backups,"BeforeInstall-20261208-010203-123");
            var locked=Path.Combine(paths.Backups,"BeforeInstall-20261207-010203-124");
            byte[] source=new byte[65536];
            "SQLite format 3\0"u8.CopyTo(source);
            foreach (string dir in new[]{newest,historic,locked})
            {
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(Path.Combine(dir,"StarwardDatabase.db"),source);
                File.WriteAllText(Path.Combine(dir,"config.ini"),"test");
            }
            using (File.Open(Path.Combine(locked,"StarwardDatabase.db"),FileMode.Open,FileAccess.Read,FileShare.None))
            {
                var result=StorageCare.CompressSnapshots(paths,true);
                Check(result.Count==1 && result.Saved>60000,"Only older eligible snapshots compressed");
            }
            Check(File.Exists(Path.Combine(newest,"StarwardDatabase.db")) && File.Exists(Path.Combine(locked,"StarwardDatabase.db")),
                "Newest and locked snapshots retain originals");
            Check(File.Exists(Path.Combine(paths.Backups,"BeforeInstall-20261207-010203-123",".plus-pending")),
                "Pending snapshot excluded from archive");
            string zipped=Path.Combine(historic,"Snapshot.zip");
            using (var zip=System.IO.Compression.ZipFile.OpenRead(zipped))
            {
                using var stream=zip.GetEntry("StarwardDatabase.db")!.Open();
                Check(SHA256.HashData(stream).SequenceEqual(SHA256.HashData(source)) && zip.Entries.Count==2,
                    "Stored ZIP restores database bytes and config");
            }
            File.AppendAllText(zipped,"changed");
            Check(!StorageCare.Candidates(paths,true,true,false).Any(x=>x.Folder==historic),"Tampered archive is never reclaimed");
            // The first half of an interrupted archive must never be a deletion candidate.
            File.WriteAllText(Path.Combine(locked,"Snapshot.zip"),"partial");
            Check(!StorageCare.Candidates(paths,true,true,false).Any(x=>x.Folder==locked)
                && File.Exists(Path.Combine(locked,"StarwardDatabase.db")), "Incomplete ZIP leaves original snapshot protected");
            string medium=Path.Combine(cache.FullName,new string('C',48));
            using (var disk=File.Create(medium)) disk.SetLength(97L*1024*1024);
            File.SetLastWriteTimeUtc(medium,DateTime.UtcNow.AddDays(-8));
            File.SetLastAccessTimeUtc(medium,DateTime.UtcNow.AddDays(-8));
            Check(StorageCare.Candidates(paths,false,false,true).Any(x=>x.Folder==medium),"Over-budget images follow age order");
            StorageCare.Touch(medium);
            Check(!StorageCare.Candidates(paths,false,false,true).Any(x=>x.Folder==medium),"Active image stays cached even when over budget");
            return checks;
        }
        finally { root.Delete(true); }
    }
}
