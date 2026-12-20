using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;

namespace StarwardPlus.Installer;

/// <summary>Owns extracted engine and exchanges. Never writes application or game data itself.</summary>
public sealed class EngineSession : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "StarwardPlus-Setup-" + Guid.NewGuid().ToString("N"));
    private string Engine => Path.Combine(directory, "engine.exe");
    public string LogPath { get; private set; } = "";
    public bool IsInstalling { get; private set; }
    public bool English { get; set; }
    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(directory);
        await Task.Run(() =>
        {
            using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("Installer.Engine") ?? throw new InvalidOperationException("安装引擎缺失，请重新下载安装包。 / Missing installation engine.");
            using (var file = new FileStream(Engine, FileMode.CreateNew, FileAccess.Write, FileShare.None)) resource.CopyTo(file);
            string? expected = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(x => x.Key == "EngineSHA256")?.Value;
            using var input = File.OpenRead(Engine);
            using var sha = SHA256.Create();
            if (string.IsNullOrEmpty(expected) || !BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("安装引擎校验失败，请重新下载安装包。 / Installation engine verification failed.");
        });
    }
    // ProcessStartInfo.ArgumentList is unavailable on .NET Framework.
    // Escape runs of backslashes before a quote, including the closing quote.
    internal static string Quote(string value)
    {
        var result = new System.Text.StringBuilder("\"");
        int slashes = 0;
        foreach (char c in value)
        {
            if (c == '\\') { slashes++; continue; }
            result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }
    private Process Start(IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(Engine) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = directory };
        var package = Path.GetDirectoryName(Assembly.GetEntryAssembly()!.Location);
        start.Arguments = string.Join(" ", new[] { "/PLUSPACKAGEDIR=" + package }.Concat(arguments).Select(Quote));
        return Process.Start(start) ?? throw new IOException("无法启动安装引擎。 / Cannot start the installation engine.");
    }
    private async Task<int> ReadOnlyRunAsync(IEnumerable<string> arguments)
    {
        using var process = Start(arguments);
        if (await Task.Run(() => process.WaitForExit(45000))) return process.ExitCode;
        // Only discovery/validation can be terminated; deployment never uses this method.
        if (!process.HasExited) process.Kill();
        await Task.Run(process.WaitForExit);
        throw new TimeoutException("检测耗时过长，请检查相关磁盘后重试。 / Detection timed out. Check the related drives and retry.");
    }
    public async Task<EngineSnapshot> DiscoverAsync(string? copy = null, string? original = null)
    {
        string output = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".json");
        List<string> arguments = ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-", "/PLUSPROBE=" + output, "/LANG=" + (English ? "english" : "chinesesimplified")];
        if (!string.IsNullOrEmpty(copy)) { EngineProtocol.ValidatePath(copy!); arguments.Add("/PLUSCOPY=" + copy); }
        if (!string.IsNullOrEmpty(original)) { EngineProtocol.ValidatePath(original!); arguments.Add("/IMPORTSOURCE=" + original); }
        await ReadOnlyRunAsync(arguments);
        var result = EngineProtocol.ReadJson<EngineSnapshot>(output) ?? throw new IOException("未能读取检测结果，请重试。 / Could not read detection results.");
        if (result.Error.Length > 0) throw new IOException(result.Error);
        return result;
    }
    public async Task<string> ValidateAsync(InstallRequest request)
    {
        string output = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".json");
        var arguments = EngineProtocol.InstallArguments(request, Path.Combine(directory, "validation-status.json"), Path.Combine(directory, "validation.log"), English).ToList();
        arguments.Add("/PLUSCHECK=" + output);
        await ReadOnlyRunAsync(arguments);
        return EngineProtocol.ReadJson<ValidationResult>(output)?.Error ?? throw new IOException("目录验证未完成，请重试。 / Folder validation did not finish.");
    }
    public async Task<(int ExitCode, EngineStatus? Status)> InstallAsync(InstallRequest request, Action<EngineStatus> progress)
    {
        string statusPath = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".json");
        string logDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StarwardPlus", "InstallerLogs");
        Directory.CreateDirectory(logDirectory);
        LogPath = Path.Combine(logDirectory, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".log");
        var arguments = EngineProtocol.InstallArguments(request, statusPath, LogPath, English);
        IsInstalling = true;
        try
        {
            using var process = Start(arguments);
            EngineStatus? last = null;
            while (!process.HasExited)
            {
                var state = EngineProtocol.ReadJson<EngineStatus>(statusPath);
                if (state is not null && state != last) { last = state; progress(state); }
                await Task.Delay(120);
            }
            await Task.Run(process.WaitForExit);
            last = EngineProtocol.ReadJson<EngineStatus>(statusPath) ?? last;
            if (last is not null) progress(last);
            return (process.ExitCode, last);
        }
        finally { IsInstalling = false; }
    }
    public async Task<int> ForwardAsync(IEnumerable<string> arguments)
    {
        using var process = Start(arguments);
        await Task.Run(process.WaitForExit);
        return process.ExitCode;
    }
    public string ReadLogTail()
    {
        try
        {
            using var input = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(input, true);
            string text = reader.ReadToEnd();
            return text.Length > 12000 ? text.Substring(text.Length - 12000) : text;
        }
        catch (IOException) { return ""; }
        catch (ArgumentException) { return ""; }
    }
    public void Dispose()
    {
        if (IsInstalling) return;
        try
        {
            // The session creates only these flat files; never recursively follow directory links.
            if (Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0)
            {
                foreach (string file in Directory.GetFiles(directory)) File.Delete(file);
                Directory.Delete(directory, false);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    public sealed class ValidationResult { public string Error { get; set; } = ""; }
}
