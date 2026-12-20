using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Diagnostics;
using StarwardPlus.Installer;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            string output = Path.GetFullPath(args[0]);
            Directory.CreateDirectory(output);
            var app = new App();
            app.InitializeComponent();
            // Reflection invokes handlers outside Application.Run. Mirror the WPF event context
            // so async continuations return to the dispatcher pumped below.
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var window = new MainWindow();
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            void Call(string name, params object[] values) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, values);
            void Set(string name, object value) => typeof(MainWindow).GetField(name, flags)!.SetValue(window, value);
            T Element<T>(string name) where T : class => (T)window.FindName(name);
            T Wait<T>(Task<T> operation)
            {
                var timeout = Stopwatch.StartNew();
                while (!operation.IsCompleted)
                {
                    if (timeout.Elapsed > TimeSpan.FromSeconds(55)) throw new Exception("UI operation timed out");
                    var frame = new DispatcherFrame();
                    Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
                    Dispatcher.PushFrame(frame);
                    System.Threading.Thread.Sleep(10);
                }
                return operation.GetAwaiter().GetResult();
            }
            window.Show();
            var loading = Stopwatch.StartNew();
            while ((bool)typeof(MainWindow).GetField("busy", flags)!.GetValue(window)!)
            {
                if (loading.Elapsed > TimeSpan.FromSeconds(55)) throw new Exception("Actual window startup timed out");
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
                System.Threading.Thread.Sleep(10);
            }
            var detected = (EngineSnapshot)typeof(MainWindow).GetField("snapshot", flags)!.GetValue(window)!;
            if (detected.Version != App.ProductVersion) throw new Exception("Actual window startup did not load the embedded engine: " + Element<TextBlock>("ErrorText").Text);
            Console.WriteLine("PASS actual window loads embedded engine and completes discovery");
            window.Hide();
            var snapshot = new EngineSnapshot { Version = App.ProductVersion, DefaultProgram = @"C:\Users\玩家\Apps\Starward Plus", DefaultData = @"D:\游戏资源\Starward Plus", OriginalProgram = @"C:\Program Files\Starward", OriginalSource = @"D:\Starward" };
            // The synthetic first-install fixture must not inherit a parallel upgrade test's selected copy.
            Set("selected", null!);
            Set("snapshot", snapshot);
            Set("english", false);
            Call("SetCopyPaths");
            Call("ApplyLanguage");
            Call("SetBusy", false);
            int count = 0;
            void Capture(string name, int page, double width = 1000, double height = 700, double scale = 1)
            {
                Call("ShowPage", page, false);
                window.Width = width;
                window.Height = height;
                var content = (FrameworkElement)window.Content;
                content.Measure(new Size(width, height));
                content.Arrange(new Rect(0, 0, width, height));
                content.UpdateLayout();
                var bitmap = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                bitmap.Render(content);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Create(Path.Combine(output, name + ".png"));
                encoder.Save(file);
                count++;
                Console.WriteLine("PASS rendered " + name);
            }
            Capture("01-welcome", 0);
            if (window.FindName("Eyebrow") is not null) throw new Exception("Decorative English page label must be removed");
            if (Element<Border>("VersionBadge").CornerRadius.TopLeft < 6 || Element<System.Windows.Documents.Run>("BrandPlus").Foreground.ToString() != "#FFE6D3A4") throw new Exception("Sidebar badge or pale gold brand missing");
            Capture("02-folders", 1);
            var parent = Path.Combine(output, "游戏 2026", "00123");
            Element<TextBox>("ProgramPath").Text = "123";
            Element<TextBox>("DataPath").Text = parent;
            Call("Next_Click", window, new RoutedEventArgs());
            if ((int)typeof(MainWindow).GetField("page", flags)!.GetValue(window)! != 1 ||
                Element<TextBlock>("ErrorText").Text.Length == 0) throw new Exception("Relative digits must stay on the folder page");
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (attempt == 0) Element<TextBox>("ProgramPath").Text = parent;
                Call("Next_Click", window, new RoutedEventArgs());
                var timer = Stopwatch.StartNew();
                while ((bool)typeof(MainWindow).GetField("busy", flags)!.GetValue(window)!)
                {
                    if (timer.Elapsed > TimeSpan.FromSeconds(55)) throw new Exception("Validation timed out");
                    var frame = new DispatcherFrame();
                    Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
                    Dispatcher.PushFrame(frame);
                    System.Threading.Thread.Sleep(10);
                }
                var summary = Element<TextBlock>("ReadySummary").Text;
                if ((int)typeof(MainWindow).GetField("page", flags)!.GetValue(window)! != 2 ||
                    Element<TextBox>("ProgramPath").Text != Path.Combine(parent, "Starward Plus") ||
                    Element<TextBox>("DataPath").Text != Path.Combine(parent, "Starward Plus Data") ||
                    !summary.Contains(Path.Combine(parent, "Starward Plus Data")) || Directory.Exists(parent))
                    throw new Exception("Incorrect numeric path preview: " + summary + Element<TextBlock>("ErrorText").Text);
                Call("Back_Click", window, new RoutedEventArgs());
            }
            Console.WriteLine("PASS typed numeric parent, confirmation, and Back without nesting or premature writes");
            Call("SetCopyPaths");
            Element<TextBox>("OriginalPath").Text = Path.Combine(output, "unavailable-source");
            Element<CheckBox>("ImportCheck").IsChecked = true;
            var locationCheck = (Task<string>)typeof(MainWindow).GetMethod("ValidateLocationsAsync", flags)!.Invoke(window, null)!;
            if (Wait(locationCheck) != "" || Element<CheckBox>("ImportCheck").IsChecked != true) throw new Exception("Unavailable optional source must not block location navigation");
            var session = (EngineSession)typeof(MainWindow).GetField("engine", flags)!.GetValue(window)!;
            var request = (InstallRequest)typeof(MainWindow).GetMethod("Request", flags)!.Invoke(window, null)!;
            if (Wait(session.ValidateAsync(request)) == "") throw new Exception("Unavailable explicitly selected source must block actual deployment");
            Element<CheckBox>("ImportCheck").IsChecked = false;
            Element<TextBox>("OriginalPath").Text = "";
            Console.WriteLine("PASS unavailable optional source permits navigation but blocks deployment until corrected");
            Capture("03-import", 2);
            if (Element<Button>("NextButton").IsEnabled) throw new Exception("Installation must require license acceptance");
            Console.WriteLine("PASS license gates install action");
            Call("License_Click", window, new RoutedEventArgs());
            if (!Element<TextBox>("LicenseText").Text.StartsWith(Element<TextBlock>("LicenseHeading").Text) || Element<Grid>("RightPanel").IsEnabled)
                throw new Exception("License heading/content or modal focus isolation mismatch");
            Capture("03b-license", 2);
            Call("CloseLicense_Click", window, new RoutedEventArgs());
            if (!Element<Grid>("RightPanel").IsEnabled) throw new Exception("License overlay did not restore controls");
            Console.WriteLine("PASS license matches embedded source and isolates modal controls");
            Capture("04-compact-150", 2, 820, 580, 1.5);
            Element<TextBlock>("StageLabel").Text = "正在检查并备份已有数据";
            Element<TextBlock>("ProgressDetail").Text = "请稍候，完成后将自动进入下一步。";
            Capture("05-progress", 3);
            Set("success", true);
            Element<TextBlock>("ResultTitle").Text = "Starward Plus 已就绪";
            Element<TextBlock>("ResultDetail").Text = "数据资源位置\nD:\\游戏资源\\Starward Plus\n\n兼容数据已导入，已有 Plus 数据优先保留。";
            Capture("06-complete", 4);
            Set("selected", new InstalledCopy { ProgramDir = snapshot.DefaultProgram, DataDir = snapshot.DefaultData, ExePath = "StarwardPlus.exe", HasRecord = true, Version = "0.1.0-preview.14" });
            Call("SetCopyPaths");
            Call("UpdateCopyDetails");
            if (!Element<TextBox>("DataPath").IsReadOnly || Element<Button>("BrowseData").IsEnabled) throw new Exception("Upgrade data location is not locked");
            Console.WriteLine("PASS upgrade data location is read-only");
            Capture("07-upgrade", 0);
            if (Element<Border>("TargetVersionBadge").CornerRadius.TopLeft < 6 || Element<TextBlock>("TargetVersionLabel").Foreground.ToString() != "#FFE6D3A4") throw new Exception("Target version badge must use pale gold");
            Call("ShowPage", 2, false);
            if (Element<TextBlock>("StepTwo").Visibility != Visibility.Collapsed || !Element<TextBlock>("StepThree").Text.StartsWith("02")) throw new Exception("Known upgrade must have a shortened step list");
            Call("Back_Click", window, new RoutedEventArgs());
            if ((int)typeof(MainWindow).GetField("page", flags)!.GetValue(window)! != 0) throw new Exception("Upgrade Back must skip folder selection");
            Console.WriteLine("PASS upgrade skips folder step in navigation and step list");
            var installedCopy = (InstalledCopy)typeof(MainWindow).GetField("selected", flags)!.GetValue(window)!;
            Set("selected", installedCopy with { IsPortable = true });
            Capture("07b-portable", 0);
            if (Element<TextBlock>("StepTwo").Visibility != Visibility.Visible) throw new Exception("Portable conversion must retain its program destination choice");
            Console.WriteLine("PASS portable conversion keeps the folder selection step");
            Set("selected", installedCopy);
            Set("english", true);
            Call("ApplyLanguage");
            Capture("08-english-compact", 2, 820, 580);
            Set("english", false);
            Call("ApplyLanguage");
            Capture("09-dpi-200", 1, 1000, 700, 2);
            Call("SetBusy", true);
            bool closed = false;
            window.Closed += (_, _) => closed = true;
            Call("FinishAndClose");
            if (!closed) throw new Exception("Completed installer did not close after launch");
            Console.WriteLine("PASS completed installer can close after launch");
            app.Shutdown();
            Console.WriteLine($"{count} native WPF renders; startup, branding and navigation assertions passed");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
