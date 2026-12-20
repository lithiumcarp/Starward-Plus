using Microsoft.Extensions.Logging.Abstractions;
using Starward.Core;
using Starward.Core.HoYoPlay;
using Starward.GameInstall;
using Starward.GameInstall.HotUpdate;
using System.Collections;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

var folder = Path.GetFullPath(Path.Combine(".build", "upstream196-fixtures-" + Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(folder);
int passed = 0;
void Check(bool condition, string name) { if (!condition) throw new Exception(name); passed++; Console.WriteLine("PASS " + name); }
var type = typeof(GameInstallProgress).Assembly.GetType("Starward.GameInstall.HotUpdate.GenshinHotUpdateStep")!;
var prefType = type.Assembly.GetType("Starward.GameInstall.HotUpdate.DownloadPref")!;
const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
void Set(object step, string name, object? value) => type.GetField(name, flags)!.SetValue(step, value);
async Task Invoke(object step, string method, params object[] values) => await (Task)type.GetMethod(method, flags)!.Invoke(step, values)!;
object Decode(string path) => prefType.GetMethod("Decode")!.Invoke(null, new object[] { File.ReadAllBytes(path) })!;
Dictionary<int, int> Status(object pref) => (Dictionary<int, int>)prefType.GetProperty("ResCategoryStatusDict")!.GetValue(pref)!;
var item = new HotPatchItem { RemoteName = "scene.usm", MD5 = Convert.ToHexStringLower(MD5.HashData("good"u8)), FileSize = 4, Category = 7 };
using var http = new HttpClient(new EmptyManifestHandler());
foreach (bool sameBase in new[] { false, true })
{
    string root = Path.Combine(folder, sameBase ? "existing-base" : "changed-base");
    string persistent = Path.Combine(root, "Persistent"), streaming = Path.Combine(root, "StreamingAssets");
    Directory.CreateDirectory(persistent);
    Directory.CreateDirectory(streaming);
    string manifest = Path.Combine(streaming, "res_versions_streaming");
    File.WriteAllText(manifest, JsonSerializer.Serialize(item));
    File.WriteAllText(Path.Combine(persistent, "base_res_version_hash"), sameBase ? Convert.ToHexStringLower(MD5.HashData(File.ReadAllBytes(manifest))) : "old-base");
    var pref = Activator.CreateInstance(prefType)!;
    Status(pref)[0] = 1;
    Status(pref)[7] = Status(pref)[1000007] = 0; // A user previously removed this optional video category.
    prefType.GetProperty("RedownloadUselessVideo")!.SetValue(pref, false);
    File.WriteAllBytes(Path.Combine(persistent, "DownloadPref"), (byte[])prefType.GetMethod("Encode")!.Invoke(pref, null)!);
    File.WriteAllText(Path.Combine(persistent, "cache_versions_old"), "old cache");
    var step = RuntimeHelpers.GetUninitializedObject(type);
    Set(step, "_persistentFolder", persistent);
    Set(step, "_streamAssetsFolder", streaming);
    Set(step, "_gameBranch", new GameBranch { Main = new GameBranchPackage { Tag = "7.2.0" } });
    Set(step, "_serverRegion", ServerRegion.miHoYo);
    Set(step, "_httpClient", http);
    Set(step, "_resUrl", "https://isolated.invalid/res");
    Set(step, "_audioRevision", "fixture");
    var regionType = type.GetField("_regionInfo", flags)!.FieldType;
    var region = Activator.CreateInstance(regionType)!;
    var configProperty = regionType.GetProperty("ResVersionConfig")!;
    configProperty.SetValue(region, Activator.CreateInstance(configProperty.PropertyType));
    Set(step, "_regionInfo", region);
    var loggerType = typeof(NullLogger<>).MakeGenericType(type);
    Set(step, "_logger", loggerType.GetProperty("Instance")?.GetValue(null) ?? loggerType.GetField("Instance")!.GetValue(null));
    await Invoke(step, "WritePersistentFilesAsync", CancellationToken.None);
    var written = Decode(Path.Combine(persistent, "DownloadPref"));
    Check(Status(written)[7] == 0 && Status(written)[1000007] == 0, "Removed video categories remain removed: " + sameBase);
    Check(Status(written)[0] == (sameBase ? 1 : 0), "Incomplete hot update stays incomplete until post stage: " + sameBase);
    Check(File.Exists(Path.Combine(persistent, "cache_versions_old")) == sameBase, "Only invalidated base clears its old version cache: " + sameBase);
    await Invoke(step, "PostAsync", CancellationToken.None);
    Check(Status(Decode(Path.Combine(persistent, "DownloadPref")))[0] == 1, "Successful post stage commits complete resource state: " + sameBase);

    Directory.CreateDirectory(Path.Combine(persistent, "VideoAssets"));
    Directory.CreateDirectory(Path.Combine(streaming, "VideoAssets"));
    string stale = Path.Combine(persistent, "VideoAssets", "scene.usm"), original = Path.Combine(streaming, "VideoAssets", "scene.usm");
    File.WriteAllText(stale, "bad!");
    var covered = type.GetMethod("IsRemoteItemCoveredByStreamingAsync", flags)!;
    Check(!await (Task<bool>)covered.Invoke(step, new object[] { item, CancellationToken.None })!, "Missing base plus invalid override requires a download");
    File.WriteAllText(original, "good");
    Check(await (Task<bool>)covered.Invoke(step, new object[] { item, CancellationToken.None })! && !File.Exists(stale),
        "Valid base replaces a stale persistent override without redownloading base video");

    string obsolete = Path.Combine(persistent, "VideoAssets", "old.usm"), keep = Path.Combine(persistent, "VideoAssets", "keep.usm");
    File.WriteAllText(obsolete, "obsolete");
    File.WriteAllText(keep, "keep");
    var old = new HotPatchItem { RemoteName = "old.usm" };
    var retained = new HotPatchItem { RemoteName = "keep.usm" };
    string oldManifest = Path.Combine(persistent, "res_versions_persist");
    File.WriteAllText(oldManifest, JsonSerializer.Serialize(old) + "\n" + JsonSerializer.Serialize(retained));
    await Invoke(step, "DeleteObsoletePersistentFilesAsync", oldManifest, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(retained)), CancellationToken.None);
    Check(!File.Exists(obsolete) && File.ReadAllText(keep) == "keep" && File.ReadAllText(original) == "good",
        "Manifest reconciliation removes obsolete overrides and preserves retained resources");
}
Console.WriteLine($"{passed} upstream hot-update checks passed; isolated fixtures in {folder}");

sealed class EmptyManifestHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri?.AbsolutePath != "/res/patch_node_versions") throw new InvalidOperationException("Unexpected fixture request: " + request.RequestUri);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) });
    }
}
