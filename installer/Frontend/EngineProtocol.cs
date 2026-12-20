using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.IO;

namespace StarwardPlus.Installer;

public sealed record InstalledCopy
{
    public string ProgramDir { get; init; } = "";
    public string DataDir { get; init; } = "";
    public string DataIdentity { get; init; } = "";
    public string ExePath { get; init; } = "";
    public string Version { get; init; } = "";
    public bool IsPortable { get; init; }
    public bool HasRecord { get; init; }
    public override string ToString() => $"{(Version.Length == 0 ? "Plus" : Version)}  ·  {ProgramDir}";
}

public sealed record EngineSnapshot
{
    public string Version { get; init; } = "";
    public InstalledCopy[] Copies { get; init; } = [];
    public int Selected { get; init; } = -1;
    public string DefaultProgram { get; init; } = "";
    public string DefaultData { get; init; } = "";
    public string OriginalProgram { get; init; } = "";
    public string OriginalSource { get; init; } = "";
    public string Error { get; init; } = "";
}

public sealed record EngineStatus
{
    public string Stage { get; init; } = "";
    public int Percent { get; init; } = -1;
    public string Message { get; init; } = "";
    public string ProgramDir { get; init; } = "";
    public string DataDir { get; init; } = "";
    public string ImportSummary { get; init; } = "";
}

public sealed record InstallRequest(string ProgramDir, string DataDir, InstalledCopy? Copy,
    bool CreateShortcut, bool Import, string ImportSource);

public static class EngineProtocol
{
    public static bool IsSuccessful(int exitCode, EngineStatus? state) => exitCode == 0 && state?.Stage == "complete";

    // Only the interactive first-install page accepts parent folders.
    // Keep exact paths for upgrades, portable conversions and automation.
    public static string Destination(string input, string defaultFolder, bool data)
    {
        string parent = Normalize(input.Trim());
        string child = data ? "Starward Plus Data" : "Starward Plus";
        if (parent.Equals(defaultFolder, StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(parent).Equals(child, StringComparison.OrdinalIgnoreCase) ||
            (data && Path.GetFileName(parent).Equals("StarwardPlus.Development", StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(parent, "UserData", "StarwardDatabase.db"))) ||
            File.Exists(Path.Combine(parent, data ? ".starward-plus-data" : "StarwardPlus.storage")))
            return parent;
        return Path.Combine(parent, child);
    }

    private static string Normalize(string path)
    {
        path = path.Replace('/', '\\');
        bool local = path.Length >= 3 && path[1] == ':' && path[2] == '\\' &&
            (path[0] is >= 'A' and <= 'Z' or >= 'a' and <= 'z');
        bool share = path.StartsWith(@"\\", StringComparison.Ordinal) &&
            !path.StartsWith(@"\\?\", StringComparison.Ordinal) && !path.StartsWith(@"\\.\", StringComparison.Ordinal);
        if (!local && !share)
            throw new ArgumentException(@"请输入完整路径，例如 D:\123。 / Use an absolute path such as D:\123.");
        if (File.Exists(path))
            throw new ArgumentException("所选位置是文件，请选择文件夹。 / Select a folder instead of a file.");
        string[] parts = path.Substring(local ? 3 : 2).TrimEnd('\\').Split('\\');
        if (share && (parts.Length < 2 || parts[0].Length == 0 || parts[1].Length == 0))
            throw new ArgumentException("请指定共享文件夹。 / Specify a share.");
        foreach (var part in parts)
        {
            if (part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.EndsWith(".") || part.EndsWith(" ") ||
                System.Text.RegularExpressions.Regex.IsMatch(part, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9]) *(?:\.|$)",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                throw new ArgumentException("目录名称无效。 / Invalid folder name.");
        }
        var full = Path.GetFullPath(path);
        return full.Length == Path.GetPathRoot(full)!.Length ? full : full.TrimEnd('\\');
    }

    public static void ValidatePath(string path)
    {
        var full = Normalize(path).TrimEnd('\\', '/');
        if (full.Equals(Path.GetPathRoot(path)?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请选择磁盘下的独立文件夹。 / Choose a separate folder within the drive.");
    }

    public static void ValidateRequest(InstallRequest request)
    {
        ValidatePath(request.ProgramDir);
        ValidatePath(request.DataDir);
        string program = Path.GetFullPath(request.ProgramDir).TrimEnd('\\') + '\\';
        string data = Path.GetFullPath(request.DataDir).TrimEnd('\\') + '\\';
        if (program.StartsWith(data, StringComparison.OrdinalIgnoreCase) || data.StartsWith(program, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("程序目录和数据资源目录需要互相独立。 / Program and data folders must be separate.");
        if (request.Copy is { DataDir.Length: > 0 } copy &&
            !Path.GetFullPath(copy.DataDir).TrimEnd('\\').Equals(Path.GetFullPath(request.DataDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("升级需要继续使用已有数据目录。 / Updates must keep the existing data folder.");
        if (request.Copy is not null) ValidatePath(request.Copy.ProgramDir);
        if (request.Import) ValidatePath(request.ImportSource);
    }

    public static string[] InstallArguments(InstallRequest request, string status, string log, bool english)
    {
        ValidateRequest(request);
        List<string> args = ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-",
            "/LANG=" + (english ? "english" : "chinesesimplified"),
            "/DIR=" + request.ProgramDir, "/DATADIR=" + request.DataDir,
            "/PLUSSTATUS=" + status, "/LOG=" + log,
            "/PLUSMODE=" + (request.Copy is null ? "new" : "existing"),
            "/TASKS=" + (request.CreateShortcut && request.Copy is null ? "desktopicon" : ""),
            "/IMPORTSTARWARD=" + (request.Import ? "1" : "0")];
        if (request.Copy is not null)
        {
            args.Add("/PLUSCOPY=" + request.Copy.ProgramDir);
            args.Add("/PLUSIDENTITY=" + request.Copy.DataIdentity);
            args.Add("/PLUSVERSION=" + request.Copy.Version);
        }
        if (request.Import) args.Add("/IMPORTSOURCE=" + request.ImportSource);
        return [.. args];
    }

    public static T? ReadJson<T>(string path) where T : class
    {
        try
        {
            // ReadAllText consumes the optional UTF-8 BOM emitted by Inno.
            using var json = new MemoryStream(Encoding.UTF8.GetBytes(File.ReadAllText(path)));
            return new DataContractJsonSerializer(typeof(T)).ReadObject(json) as T;
        }
        catch (IOException) { return null; }
        catch (SerializationException) { return null; }
    }
}
