using System;
using System.IO;
using System.Text;

namespace Starward;

// Stable installer/runtime contract. Version directories never own user data.
public sealed record StorageLocation(string Root, string Id)
{
    public const string FileName = "StarwardPlus.storage";
    public const string MarkerName = ".starward-plus-data";
    public const string Header = "StarwardPlus.Storage.v1";

    public static string? Find(string baseDirectory)
    {
        string local = Path.Combine(baseDirectory, FileName);
        if (File.Exists(local)) return local;
        if (Path.GetFileName(baseDirectory).StartsWith("app-", StringComparison.OrdinalIgnoreCase))
        {
            string parent = Path.Combine(Directory.GetParent(baseDirectory)!.FullName, FileName);
            if (File.Exists(parent)) return parent;
        }
        if (File.Exists(Path.Combine(baseDirectory, "StarwardPlus.installed")))
            throw new IOException("Starward Plus 的安装位置记录缺失，请修复安装后重试。");
        return null;
    }

    public static StorageLocation Read(string file)
    {
        var lines = File.ReadAllLines(file, Encoding.UTF8);
        if (lines.Length != 3 || lines[0] != Header || !Path.IsPathFullyQualified(lines[1]) ||
            lines[2].Length != 64 || !Array.TrueForAll(lines[2].ToCharArray(), char.IsAsciiHexDigit))
            throw new IOException("Starward Plus 的数据位置记录损坏，请修复安装后重试。");
        return new(Path.GetFullPath(lines[1]), lines[2]);
    }

    public void Validate()
    {
        if (!Directory.Exists(Root))
            throw new DirectoryNotFoundException("无法访问 Starward Plus 原数据目录，请连接对应磁盘后重试：" + Root);
        string marker = Path.Combine(Root, MarkerName);
        if (!File.Exists(marker) || File.ReadAllText(marker, Encoding.UTF8).Trim() != Id)
            throw new IOException("Starward Plus 数据目录标识不匹配，请恢复原数据目录后重试：" + Root);
    }
}
