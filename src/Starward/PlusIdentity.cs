using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Starward;

/// <summary>Runtime identities owned by this fork. Never discovers upstream user data.</summary>
public static class PlusIdentity
{
    public const string ProductName = "Starward Plus";
    public const string ExecutableName = "StarwardPlus.exe";
    public const string Version = "1.2.3";
    public const string RegistryPath = @"Software\StarwardPlus";
    public const string Protocol = "starward-plus";
    public const string LoginProtocol = "starward-plus-hyp-login";
    public const string RpcMagic = "StarwardPlus.RPC.v01";
    public static bool ManualLauncherUpdates => true;
    public static bool TelemetryEnabled => false;
    private static readonly Lazy<PlusPaths> ResolvedPaths = new(() => ResolvePaths(AppContext.BaseDirectory,
#if DEBUG
        true,
#else
        false,
#endif
        ReadRootArgument(Environment.GetCommandLineArgs())));
    public static PlusPaths Paths => ResolvedPaths.Value;
    public static string MainInstanceKey => "StarwardPlus.Main." + Paths.InstanceSuffix;
    public static string RpcInstanceKey => "StarwardPlus.RPC." + Paths.InstanceSuffix;
    public static string RpcPipeName(int sessionId, string version) => $"StarwardPlus.RPC/{sessionId}/{version}/{Paths.InstanceSuffix}";
    public static string ChildRootArgument => "--plus-root64=" + Convert.ToBase64String(Encoding.UTF8.GetBytes(Paths.Root));
    public static string ProtocolCommand(string executable) => $"\"{Path.GetFullPath(executable)}\" \"%1\" {ChildRootArgument}";
    public static bool IsLoginCallback(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme.Equals(LoginProtocol, StringComparison.OrdinalIgnoreCase);
    public static PlusPaths ResolvePaths(string baseDirectory, bool development, string? explicitRoot = null)
    {
        baseDirectory = Path.GetFullPath(baseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string? installed = StorageLocation.Find(baseDirectory);
        if (installed is not null)
        {
            var location = StorageLocation.Read(installed);
            if (explicitRoot is null || Path.GetFullPath(explicitRoot).TrimEnd(Path.DirectorySeparatorChar)
                .Equals(location.Root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            {
                location.Validate();
                return new(location.Root, location.Id);
            }
        }
        string portableRoot = Path.GetFileName(baseDirectory).Equals("app-" + Version, StringComparison.OrdinalIgnoreCase)
            ? Directory.GetParent(baseDirectory)!.FullName : baseDirectory;
        return new(Path.GetFullPath(explicitRoot ?? (development ? Path.Combine(baseDirectory, "StarwardPlus.Development") : portableRoot)));
    }
    private static string? ReadRootArgument(string[] args)
    {
        var value = args.FirstOrDefault(x => x.StartsWith("--plus-root64=", StringComparison.Ordinal));
        return value is null ? null : Encoding.UTF8.GetString(Convert.FromBase64String(value[14..]));
    }
}

public sealed class PlusPaths
{
    public string Root { get; }
    private readonly string? _storageId;
    public string UserData => Path.Combine(Root, "UserData");
    public string Cache => Path.Combine(Root, "Cache");
    public string Logs => Path.Combine(Root, "Logs");
    public string Backups => Path.Combine(Root, "Backups");
    public string WebView2 => Path.Combine(Root, "WebView2");
    public string Configuration => Path.Combine(Root, "config.ini");
    public string InstanceSuffix => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Root.TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant())))[..16];
    internal PlusPaths(string root, string? storageId = null) { Root = root; _storageId = storageId; }
    public void EnsureWritable()
    {
        if (_storageId is not null) new StorageLocation(Root, _storageId).Validate();
        foreach (var folder in new[] { Root, UserData, Cache, Logs, Backups, WebView2 })
        {
            Directory.CreateDirectory(folder);
            string probe = Path.Combine(folder, ".plus-write-" + Guid.NewGuid().ToString("N"));
            try { using (File.Open(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { } }
            finally { if (File.Exists(probe)) File.Delete(probe); }
        }
    }
}
