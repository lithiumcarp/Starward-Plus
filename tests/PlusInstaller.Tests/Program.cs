using StarwardPlus.Installer;
using System.Text.Json;

int checks = 0;
void Check(bool value, string name) { if (!value) throw new Exception(name); checks++; Console.WriteLine("PASS " + name); }
void Reject(Action action, string name) { try { action(); } catch (ArgumentException) { Check(true, name); return; } throw new Exception(name); }
foreach (string parent in new[] { @"D:\", @"D:\123", @"D:\游戏 2026\00123\", @"D:\123.45", @"D:/Games2/007" })
{
    var program = EngineProtocol.Destination(parent, "", false);
    var data = EngineProtocol.Destination(parent, "", true);
    EngineProtocol.ValidateRequest(new(program, data, null, false, false, ""));
    Check(program == Path.Combine(Path.GetFullPath(parent), "Starward Plus") &&
          data == Path.Combine(Path.GetFullPath(parent), "Starward Plus Data"), "Separate children for " + parent);
    Check(EngineProtocol.Destination(program, "", false) == program &&
          EngineProtocol.Destination(data, "", true) == data, "No duplicate child on Back for " + parent);
}
foreach (string invalid in new[] { "123", @"1:\123", "D:123", @"D:\123.", @"C:\NUL", @"C:\123\..\234", @"C:\123:45", @"C:\a?b", @"\\.\C:\123" })
    Reject(() => EngineProtocol.Destination(invalid, "", false), "Reject ambiguous path " + invalid);
Check(EngineProtocol.Destination(@"D:\Plus\Data\", @"D:\Plus\Data", true) == @"D:\Plus\Data", "Default data directory is already dedicated");
var copy = new InstalledCopy { ProgramDir = @"C:\程序\Plus", DataDir = @"D:\资源 空间", Version = "old", HasRecord = true };
var request = new InstallRequest(@"C:\程序\Plus", @"D:\资源 空间", copy, true, false, @"E:\原版数据");
var arguments = EngineProtocol.InstallArguments(request, @"C:\临时目录\status.json", @"C:\日志\install.log", false);
Check(arguments.Contains(@"/DIR=C:\程序\Plus") && arguments.Contains(@"/DATADIR=D:\资源 空间"), "Unicode paths remain single arguments");
Check(arguments.Contains("/IMPORTSTARWARD=0"), "Import remains off without opt-in");
Reject(() => EngineProtocol.ValidateRequest(request with { DataDir = @"D:\替代目录" }), "Upgrade cannot switch data directory");
Reject(() => EngineProtocol.ValidateRequest(request with { ProgramDir = "C:\\Plus\r\n/IMPORTSTARWARD=1" }), "Reject newline argument injection");
Reject(() => EngineProtocol.ValidateRequest(request with { ProgramDir = "C:\\Plus\" /SILENT" }), "Reject quotes in directory");
Reject(() => EngineProtocol.ValidateRequest(request with { Copy = null, DataDir = @"C:\程序\Plus\Data" }), "Reject nested program and data paths");
Reject(() => EngineProtocol.ValidateRequest(request with { Copy = null, ProgramDir = "relative" }), "Reject relative directory");
Reject(() => EngineProtocol.ValidateRequest(request with { Copy = null, DataDir = @"D:\" }), "Reject drive root");
Check(EngineProtocol.IsSuccessful(0, new() { Stage = "complete" }), "Only complete successful engine is success");
Check(!EngineProtocol.IsSuccessful(7, new() { Stage = "complete" }) && !EngineProtocol.IsSuccessful(0, new() { Stage = "installing", Percent = 100 }), "Failure or partial state never reports success");
var state = JsonSerializer.Deserialize<EngineSnapshot>("{\"Version\":\"new\",\"Copies\":[{\"ProgramDir\":\"C:\\\\Plus\",\"HasRecord\":true}],\"OriginalSource\":\"D:\\\\原版\"}")!;
Check(state.Copies.Length == 1 && state.OriginalSource == @"D:\原版", "Discovery JSON preserves Unicode and copies");
Check(EngineProtocol.InstallArguments(request with { Import = true }, "status", "log", true).Contains("/IMPORTSTARWARD=1"), "Explicit opt-in forwarded");
Console.WriteLine($"{checks} installer protocol checks passed");
var unchanged = new Starward.Features.Migration.ImportSummary { Skipped = 8 };
Check(unchanged.ResultText.Contains("未发现可新增") && unchanged.ResultText.Contains("保持不变"), "Unchanged import clearly reports no additions");
var additions = new Starward.Features.Migration.ImportSummary { PlayTime = 1, Gacha = 2, Settings = 1, Games = 1, Wallpapers = 1, Skipped = 8 };
Check(additions.ResultText.Contains("新增") && additions.ResultText.Contains("抽卡历史 2"), "Incremental import reports actual newly merged records");
if (args.Length == 2 && args[0] == "--session") await SessionChecks.RunAsync(args[1]);
