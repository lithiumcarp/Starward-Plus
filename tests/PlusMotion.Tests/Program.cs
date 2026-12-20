using Starward.Helpers;
static void Check(bool condition, string name) { if (!condition) throw new Exception(name); Console.WriteLine("PASS " + name); }
Check(MotionPolicy.Parse(null) == MotionMode.Full, "first run defaults to full");
Check(MotionPolicy.Parse("invalid") == MotionMode.Full, "invalid persisted value defaults to full");
Check(MotionPolicy.Parse("Light") == MotionMode.Light, "mode round trip");
Check(MotionPolicy.Duration(MotionMode.Full, false, 300, 120) == TimeSpan.Zero, "system setting overrides full mode");
Check(MotionPolicy.Duration(MotionMode.Off, true, 300, 120) == TimeSpan.Zero, "off is immediate");
Check(MotionPolicy.Duration(MotionMode.Light, true, 300, 120).TotalMilliseconds == 120, "light duration");
Check(MotionPolicy.Duration(MotionMode.Full, true, 300, 120).TotalMilliseconds == 300, "full duration");
var navigation = new NavigationRequestState();
Check(navigation.Request("A", "game1"), "initial page opens");
var a = navigation.Version;
Check(!navigation.Request("A", "game1"), "repeated page does not rebuild");
Check(navigation.Version == a, "duplicate does not cancel current entrance");
Check(navigation.Request("B", "game1"), "next page replaces immediately");
var b = navigation.Version;
Check(navigation.Request("A", "game1"), "reverse replaces immediately");
Check(!navigation.IsCurrent(a) && !navigation.IsCurrent(b), "old completions cannot win");
Check(navigation.IsCurrent(navigation.Version), "latest request owns completion");
Check(navigation.Request("A", "game2"), "new game rebuilds same page");
navigation.Invalidate();
Check(!navigation.IsCurrent(b), "unload invalidates callbacks");
Check(navigation.Request("A", "game2"), "reload can rebuild same target");

var folder = Path.Combine(Environment.CurrentDirectory, ".build", "atomic-preference-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
var preference = Path.Combine(folder, "plus-motion.txt");
var sibling = preference + ".tmp";
File.WriteAllText(sibling, "preserve");
AtomicPreferenceFile.Write(preference, "Full");
Check(File.Exists(sibling) && File.ReadAllText(sibling) == "preserve", "preference save preserves existing sibling files");
Parallel.For(0, 12, i => AtomicPreferenceFile.Write(preference, new string((char)('A' + i), 1024)));
var committed = File.ReadAllText(preference);
Check(committed.Length == 1024 && committed.All(c => c == committed[0]), "concurrent saves commit one complete value");
File.WriteAllText(preference, "Full");
var blocker = new FileStream(preference, FileMode.Open, FileAccess.Read, FileShare.Read);
var release = new Thread(() => { Thread.Sleep(40); blocker.Dispose(); });
release.Start();
try { AtomicPreferenceFile.Write(preference, "Light"); }
finally { release.Join(); blocker.Dispose(); }
Check(File.ReadAllText(preference) == "Light", "temporary file contention recovers and commits the new preference");
using (var persistent = new FileStream(preference, FileMode.Open, FileAccess.Read, FileShare.Read))
{
    bool rejected = false;
    var elapsed = System.Diagnostics.Stopwatch.StartNew();
    try { AtomicPreferenceFile.Write(preference, "Off"); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { rejected = true; }
    Check(rejected && elapsed.Elapsed < TimeSpan.FromSeconds(1), "persistent file lock fails within a bounded time");
    Check(File.ReadAllText(preference) == "Light", "failed preference save preserves the previous file");
}
