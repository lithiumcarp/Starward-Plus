using StarwardPlus.Installer;
using Microsoft.Win32;
using System.Diagnostics;

internal static class SessionChecks
{
    public static async Task RunAsync(string folder)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        const string testState = @"Software\StarwardPlus\InstallerTest";
        using (var existing = Registry.CurrentUser.OpenSubKey(testState))
            if (existing is not null) throw new Exception("Another isolated installation test is active");
        string root = Path.GetFullPath(folder);
        if (!root.StartsWith(Path.GetFullPath(".build") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new Exception("Test location must be inside workspace .build");
        string program = Path.Combine(root, "程序 空间"), data = Path.Combine(root, "资源 数据");
        Directory.CreateDirectory(root);
        using var engine = new EngineSession();
        await engine.InitializeAsync();
        var snapshot = await engine.DiscoverAsync();
        if (snapshot.Copies.Length != 0) throw new Exception("Session test must start with no isolated copy");
        int checks = 0;
        void Check(bool ok, string message) { if (!ok) throw new Exception(message); checks++; Console.WriteLine("PASS " + message); }
        var request = new InstallRequest(program, data, null, false, false, "");
        Check(await engine.ValidateAsync(request) == "", "Frontend session validates fresh Unicode paths");
        var stages = new List<EngineStatus>();
        var installed = await engine.InstallAsync(request, stages.Add);
        Check(EngineProtocol.IsSuccessful(installed.ExitCode, installed.Status), "Frontend session receives complete status and successful process exit");
        Check(stages.Count > 0 && stages[^1].Stage == "complete" && stages.All(x => x.Percent is >= -1 and <= 100), "Progress callbacks deliver valid actual engine states");
        Check(!engine.IsInstalling, "Frontend session releases busy state after deployment");
        string locator = Path.Combine(program, "StarwardPlus.storage");
        string savedLocator = File.ReadAllText(locator);
        Check(savedLocator.Contains(data), "Installed location matches the confirmed data folder");
        snapshot = await engine.DiscoverAsync();
        var copy = snapshot.Copies.Single(x => x.ProgramDir.Equals(program, StringComparison.OrdinalIgnoreCase));
        Check(copy.DataIdentity.Length == 64 && copy.DataDir == data, "Session rediscovers the installed identity and data location");
        string config = Path.Combine(data, "config.ini");
        File.WriteAllText(config, "Language=zh-CN\n");
        var upgrade = request with { Copy = copy };
        Check(await engine.ValidateAsync(upgrade) == "", "Frontend session validates repair with the original identity");
        var repaired = await engine.InstallAsync(upgrade, _ => { });
        Check(EngineProtocol.IsSuccessful(repaired.ExitCode, repaired.Status) && File.ReadAllText(locator) == savedLocator, "Session repair retains the exact data locator");
        Check(File.ReadAllText(config) == "Language=zh-CN\n" && Directory.GetFiles(Path.Combine(data, "Backups"), "config.ini", SearchOption.AllDirectories).Length > 0, "Session repair preserves and backs up configuration");
        string marker = Path.Combine(data, ".starward-plus-data");
        string identity = File.ReadAllText(marker);
        try
        {
            File.WriteAllText(marker, new string('f', 64));
            Check((await engine.ValidateAsync(upgrade)).Length > 0, "Session reports identity mismatch before installation");
            var rejected = await engine.InstallAsync(upgrade, _ => { });
            Check(!EngineProtocol.IsSuccessful(rejected.ExitCode, rejected.Status) && rejected.Status?.Stage == "error", "Failed deployment reports error without false success");
        }
        finally { File.WriteAllText(marker, identity); }
        using (var state = Registry.CurrentUser.OpenSubKey(testState))
            if (!string.Equals(state?.GetValue("InstallDir") as string, program, StringComparison.OrdinalIgnoreCase)) throw new Exception("Unexpected test installation ownership");
        var start = new ProcessStartInfo(Path.Combine(program, "unins000.exe")) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string argument in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync();
        Check(process.ExitCode == 0 && File.ReadAllText(config) == "Language=zh-CN\n", "Session-installed copy uninstalls while preserving data");
        Registry.CurrentUser.DeleteSubKeyTree(testState, false);
        Console.WriteLine($"{checks} frontend session integration checks passed");
    }
}
