using System;
using System.IO;

namespace Starward.Setup.Core;

public static class GamePathBoundary
{
    public static string Resolve(string directory, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath) || relativePath.Contains(':'))
            throw new InvalidDataException("安装清单包含无效的相对路径。");
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        string target = Path.GetFullPath(Path.Combine(root, relativePath));
        if (!Inside(root, target)) throw new InvalidDataException("安装清单路径超出游戏目录。");

        string physicalRoot = ResolveLinks(root);
        string current = physicalRoot;
        foreach (string part in Path.GetRelativePath(root, target).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            current = ResolveExistingLink(Path.Combine(current, part));
            if (!Inside(physicalRoot, current)) throw new InvalidDataException("安装清单路径通过链接指向游戏目录之外。");
        }
        return target;
    }

    public static string ResolveLinks(string path)
    {
        string absolute = Path.GetFullPath(path);
        string current = Path.GetPathRoot(absolute)!;
        foreach (string part in absolute[current.Length..].Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
            current = ResolveExistingLink(Path.Combine(current, part));
        return Path.TrimEndingDirectorySeparator(current);
    }

    private static string ResolveExistingLink(string path)
    {
        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        return info.LinkTarget is not null
            ? info.ResolveLinkTarget(true)?.FullName ?? throw new IOException("无法解析安装目录中的链接。")
            : path;
    }

    private static bool Inside(string root, string path) => path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && !string.Equals(root, path, StringComparison.OrdinalIgnoreCase);
}
