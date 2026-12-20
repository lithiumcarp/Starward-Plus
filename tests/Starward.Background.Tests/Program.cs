using Starward.Features.Background;
static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
foreach (double width in new[] { 120d, 320, 768, 1920, 3840 })
for (int i = 0; i <= 100; i++)
{
    var f = BackgroundTransitionFrame.At(i / 100d, width, true);
    Check((f.NewScale - 1) * width / 2 + 0.00001 >= Math.Abs(f.NewX), $"Incoming edge uncovered at {width}, {i}");
    Check((f.OldScale - 1) * width / 2 + 0.00001 >= Math.Abs(f.OldX), $"Outgoing edge uncovered at {width}, {i}");
    Check(Math.Abs(f.OldOpacity + f.NewOpacity * (1 - f.OldOpacity) - 1) < 0.00001, "Composite exposes black backdrop");
}
var start = BackgroundTransitionFrame.At(0, 1920, true);
Check(start.NewX >= 16 && start.NewX <= 24 && start.NewScale >= 1.02, "Entry must begin with cinematic displacement and overscan");
var end = BackgroundTransitionFrame.At(1, 1920, true);
Check(end.NewX == 0 && end.NewScale == 1 && end.NewOpacity == 1, "Terminal crop must match original");
Check(end.OldX >= -10 && end.OldX <= -6, "Outgoing layer must drift opposite incoming");
var light = BackgroundTransitionFrame.At(.4, 320, false);
Check(light.NewX == 0 && light.OldX == 0 && light.NewScale == 1 && light.OldScale == 1, "Reduced motion must not move pixels");
var requests = new BackgroundRequestGate();
long a = requests.Next(), b = requests.Next(), c = requests.Next();
Check(!requests.IsCurrent(a) && !requests.IsCurrent(b) && requests.IsCurrent(c), "A-B-A/C stale completions must not present");
requests.Cancel();
Check(!requests.IsCurrent(c), "Unload must invalidate queued callbacks");
Console.WriteLine("PASS: 505 coverage frames, continuous brightness, terminal crop, reduced motion, latest request and cancellation");
