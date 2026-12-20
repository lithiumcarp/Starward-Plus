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
            return checks;
        }
        finally { root.Delete(true); }
    }
}
