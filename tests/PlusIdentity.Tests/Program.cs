using System.Net;
using System.Text;
using Starward;
using Starward.Features.Update;

if (args.Contains("--root-probe")) { Console.Write(PlusIdentity.Paths.Root); return; }

var fixture = Path.Combine(Path.GetTempPath(), "StarwardPlus.Identity.Tests", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(fixture);
int checks = 0;
void Check(bool pass, string name) { if (!pass) throw new Exception(name); checks++; Console.WriteLine("PASS " + name); }
try
{
    string install = Path.Combine(fixture, "installed 程序");
    string data = Path.Combine(fixture, "固定数据");
    Directory.CreateDirectory(install);
    Directory.CreateDirectory(data);
    string storageId = new string('a', 64);
    File.WriteAllText(Path.Combine(data, StorageLocation.MarkerName), storageId, new UTF8Encoding(true));
    string manifest = Path.Combine(install, StorageLocation.FileName);
    File.WriteAllLines(manifest, [StorageLocation.Header, data, storageId], new UTF8Encoding(true));
    var installedA = PlusIdentity.ResolvePaths(Path.Combine(install, "app-0.1.0-preview.9"), true);
    var installedB = PlusIdentity.ResolvePaths(Path.Combine(install, "app-0.1.0-preview.10"), true);
    Check(installedA.Root == data && installedB.Root == data && installedA.InstanceSuffix == installedB.InstanceSuffix, "installed versions inherit the same Unicode data location");
    Check(PlusIdentity.ResolvePaths(Path.Combine(install, "app-future"), true, Path.Combine(fixture, "isolated probe")).Root != data, "explicit diagnostic roots stay isolated");
    File.Delete(Path.Combine(data, StorageLocation.MarkerName));
    bool missingRejected = false;
    try { PlusIdentity.ResolvePaths(Path.Combine(install, "app-future"), true); } catch (IOException) { missingRejected = true; }
    Check(missingRejected, "missing installed marker fails without creating empty data");
    File.WriteAllText(manifest, "corrupt");
    bool corruptRejected = false;
    try { PlusIdentity.ResolvePaths(Path.Combine(install, "app-future"), true); } catch (IOException) { corruptRejected = true; }
    Check(corruptRejected, "corrupt installation metadata fails closed");
    File.Delete(manifest);
    string installedFolder = Path.Combine(install, "app-future");
    Directory.CreateDirectory(installedFolder);
    File.WriteAllText(Path.Combine(installedFolder, "StarwardPlus.installed"), "StarwardPlus.Installation.v1");
    bool lostRecordRejected = false;
    try { PlusIdentity.ResolvePaths(installedFolder, true); } catch (IOException) { lostRecordRejected = true; }
    Check(lostRecordRejected && !Directory.Exists(Path.Combine(installedFolder, "StarwardPlus.Development")), "missing installer locator never creates replacement data");
    var portable = PlusIdentity.ResolvePaths(Path.Combine(fixture, "app-" + PlusIdentity.Version), false);
    Check(portable.Root == fixture, "portable app version directory uses owned package root");
    var dev = PlusIdentity.ResolvePaths(fixture, true);
    Check(dev.Root == Path.Combine(fixture, "StarwardPlus.Development"), "development root is explicit and independent");
    var inherited = PlusIdentity.ResolvePaths(fixture, true, Path.Combine(fixture, "RPC root 测试"));
    inherited.EnsureWritable();
    foreach (var path in new[] { inherited.UserData, inherited.Cache, inherited.Logs, inherited.Backups, inherited.WebView2 })
        Check(Directory.Exists(path) && path.StartsWith(inherited.Root + Path.DirectorySeparatorChar), "owned writable path " + Path.GetFileName(path));
    Check(!Directory.EnumerateFiles(inherited.Root, ".plus-write-*", SearchOption.AllDirectories).Any(), "write probes cleaned up");
    Check(inherited.InstanceSuffix != dev.InstanceSuffix, "separate data roots cannot share instances or RPC");
    Check(PlusIdentity.ResolvePaths(fixture + Path.DirectorySeparatorChar, false).InstanceSuffix == PlusIdentity.ResolvePaths(fixture, false).InstanceSuffix, "same root has canonical identity");
    var blocked = Path.Combine(fixture, "blocked");
    File.WriteAllText(blocked, "A file prevents creating UserData");
    bool threw = false;
    try { PlusIdentity.ResolvePaths(fixture, false, blocked).EnsureWritable(); }
    catch (IOException) { threw = true; }
    Check(threw, "unwritable own root fails with no alternate directory fallback");
    Check(PlusIdentity.RegistryPath == @"Software\StarwardPlus", "registry identity isolated");
    var command = PlusIdentity.ProtocolCommand(Path.Combine(fixture, "folder with spaces", PlusIdentity.ExecutableName));
    Check(command.StartsWith("\"") && command.Contains("\" \"%1\" --plus-root64="), "protocol command quotes paths and forwards own root");
    Check(command.EndsWith(PlusIdentity.ChildRootArgument), "callback uses same root as GUI and RPC");
    Check(Encoding.UTF8.GetString(Convert.FromBase64String(PlusIdentity.ChildRootArgument[14..])) == PlusIdentity.Paths.Root, "child root argument preserves all path characters");
    var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, RedirectStandardOutput = true };
    start.ArgumentList.Add("--root-probe");
    start.ArgumentList.Add("--plus-root64=" + Convert.ToBase64String(Encoding.UTF8.GetBytes(inherited.Root)));
    using (var child = System.Diagnostics.Process.Start(start)!)
    {
        var actualRoot = await child.StandardOutput.ReadToEndAsync();
        await child.WaitForExitAsync();
        Check(child.ExitCode == 0 && actualRoot == inherited.Root, "real child process resolves explicit GUI data root");
    }
    Check(PlusIdentity.IsLoginCallback("starward-plus-hyp-login://thirdLogin?code=test") && !PlusIdentity.IsLoginCallback("starward-hyp-login://thirdLogin?code=test"), "only independent login scheme is accepted");
    Check(PlusIdentity.MainInstanceKey.StartsWith("StarwardPlus.Main.") && PlusIdentity.RpcInstanceKey.StartsWith("StarwardPlus.RPC.") && PlusIdentity.RpcPipeName(1, "test").StartsWith("StarwardPlus.RPC/1/test/"), "GUI and RPC cannot attach to upstream identities");
    var handler = new RecordingHandler();
    await new LogUploadClient(new HttpClient(handler)).UploadLogAsync(new("test", "never upload"));
    Check(handler.RequestCount == 0, "actual telemetry client makes no upstream network request");
    Check(PlusIdentity.ManualLauncherUpdates && !PlusIdentity.TelemetryEnabled, "launcher upgrade and telemetry policy");
    Console.WriteLine($"All {checks} isolation behavior checks passed.");
}
finally { Directory.Delete(fixture, true); }

sealed class RecordingHandler : HttpMessageHandler
{
    public int RequestCount;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    { RequestCount++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)); }
}
