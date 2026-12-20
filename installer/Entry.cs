using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using Microsoft.Win32;

internal static class Entry
{
    static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    static readonly string EntryPath = Path.Combine(Root,"StarwardPlus.Launch.exe");
    static readonly string Pointer = Path.Combine(Root,"StarwardPlus.current");
    static readonly string Icon = Path.Combine(Root,"StarwardPlus.ico");
    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int evt, uint flags, IntPtr first, IntPtr second);

    static string Resolve(string version)
    {
        if (!Regex.IsMatch(version, @"^\d+\.\d+\.\d+(-[a-zA-Z0-9.-]+)?$")) throw new InvalidDataException();
        var dir = Path.Combine(Root, "app-" + version);
        if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0 ||
            File.ReadAllText(Path.Combine(dir,"StarwardPlus.installed")).Trim() != "StarwardPlus.Installation.v1")
            throw new InvalidDataException();
        var exe = Path.Combine(dir,"StarwardPlus.exe");
        if (!File.Exists(exe) || !File.Exists(Path.Combine(dir,"StarwardPlus.dll"))) throw new FileNotFoundException();
        return exe;
    }

    static bool Verify(string version)
    {
        string folder = Path.GetDirectoryName(Resolve(version)) + "\\";
        bool dll=false, exe=false;
        using (var sha=SHA256.Create())
        foreach (string line in File.ReadLines(Path.Combine(Root,"manifests",version+".sha256")))
        {
            string name = line.Substring(66);
            string file = Path.GetFullPath(Path.Combine(folder,name));
            if (!file.StartsWith(folder,StringComparison.OrdinalIgnoreCase)) return false;
            if (name=="StarwardPlus.dll") dll=true;
            if (name=="StarwardPlus.exe") exe=true;
            using (var stream=File.OpenRead(file))
                if (BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","")!=line.Substring(0,64)) return false;
        }
        return dll && exe;
    }

    static bool Owned(string file)
    {
        if (String.Equals(file,EntryPath,StringComparison.OrdinalIgnoreCase)) return true;
        if (!String.Equals(Path.GetFileName(file),"StarwardPlus.exe",StringComparison.OrdinalIgnoreCase)) return false;
        string dir=Path.GetDirectoryName(file);
        return String.Equals(Path.GetDirectoryName(dir),Root.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase)
            && Regex.IsMatch(Path.GetFileName(dir),@"^app-\d+\.\d+\.\d+(-[a-zA-Z0-9.-]+)?$");
    }

    static int Repair(bool create, string test)
    {
        int failures=0;
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        string[] folders = test!=null ? new[]{test} : new[]{
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),"Starward Plus"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),@"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar")};
        foreach (var folder in folders)
        {
            bool canCreate=create && folder!=folders.Last();
            if (canCreate) Directory.CreateDirectory(folder);
            if (String.IsNullOrEmpty(folder) || !Directory.Exists(folder)) continue;
            var files = Directory.GetFiles(folder,"*.lnk").ToList();
            string standard=Path.Combine(folder,"Starward Plus.lnk");
            if (canCreate && !File.Exists(standard)) files.Add(standard);
            foreach (var path in files)
            try
            {
                if (File.Exists(path) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) continue;
                dynamic link = shell.CreateShortcut(path);
                string target=link.TargetPath;
                if (File.Exists(path) && !Owned(target)) { if (canCreate && path==standard) failures++; continue; }
                string icon=link.IconLocation;
                string cwd=link.WorkingDirectory;
                bool change=!String.Equals(target,EntryPath,StringComparison.OrdinalIgnoreCase);
                if (change) link.TargetPath=EntryPath;
                if (String.IsNullOrEmpty(cwd) || String.Equals(cwd,Path.GetDirectoryName(target),StringComparison.OrdinalIgnoreCase))
                { link.WorkingDirectory=Root; change=true; }
                if (String.IsNullOrEmpty(icon) || icon==",0" || Owned(icon.Split(',')[0].Trim('"')))
                { link.IconLocation=Icon+",0"; change=true; }
                if (change) link.Save();
            }
            catch { failures++; }
        }
        if (test==null)
        {
            using (var key=Registry.CurrentUser.OpenSubKey(@"Software\Classes\starward-plus\Shell\Open\Command",true))
            {
                string command=key==null ? null : key.GetValue("") as string;
                if (command!=null && command.StartsWith("\"") && command.IndexOf('"',1)>1)
                {
                    int end=command.IndexOf('"',1);
                    if (Owned(command.Substring(1,end-1)))
                    {
                        key.SetValue("", "\""+EntryPath+command.Substring(end));
                        using (var k=Registry.CurrentUser.CreateSubKey(@"Software\Classes\starward-plus\DefaultIcon"))
                            k.SetValue("", "\""+Icon+"\",0");
                    }
                }
            }
            SHChangeNotify(0x08000000,0,IntPtr.Zero,IntPtr.Zero);
        }
        return failures==0 ? 0 : 3;
    }

    static string Quote(string value)
    {
        return "\"" + Regex.Replace(value, @"(\\*)(""|$)", m => new string('\\',m.Groups[1].Length*2) +
            (m.Groups[2].Length==0 ? "" : "\\\"")) + "\"";
    }

    static Process Start(string version,string[] args)
    {
        string exe=Resolve(version);
        return Process.Start(new ProcessStartInfo(exe, String.Join(" ",args.Select(Quote))) {
            UseShellExecute=false, WorkingDirectory=Path.GetDirectoryName(exe) });
    }

    [STAThread]
    static int Main(string[] args)
    {
        string[] versions=null;
        try
        {
            if (args.Length==2 && args[0]=="--verify-files") return Verify(args[1]) ? 0 : 2;
            if (args.Length==1 && (args[0]=="--repair" || args[0]=="--migrate")) return Repair(args[0]=="--repair",null);
#if TEST
            if (args.Length==2 && args[0]=="--test-links") return Repair(false,args[1]);
#endif
            versions=File.ReadAllLines(Pointer);
            string version=versions[0];
            using (var process=Start(version,args))
            {
                if (args.Length==0 && !File.Exists(Path.Combine(Root,"app-"+version,"Plus.ready"))
                    && process.WaitForExit(30000) && process.ExitCode!=0) throw new IOException();
            }
            return 0;
        }
        catch
        {
            if (args.Length!=0) return 2;
            if (versions!=null && versions.Length>1 && versions[1]!="" && versions[1]!=versions[0])
            try
            {
                Resolve(versions[1]);
                if (MessageBox.Show("新版启动失败。是否暂时打开上一个版本 "+versions[1]+"？\n数据和备份将保留，请随后修复安装。","Starward Plus",
                    MessageBoxButtons.YesNo,MessageBoxIcon.Warning)==DialogResult.Yes) Start(versions[1],args);
                return 1;
            }
            catch { }
            MessageBox.Show("未能启动 Starward Plus，请重新运行安装包修复。","Starward Plus");
            return 2;
        }
    }
}
