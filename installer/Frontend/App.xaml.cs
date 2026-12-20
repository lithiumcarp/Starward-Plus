using System.Reflection;
using System.IO;
using System.Windows;

namespace StarwardPlus.Installer;

public partial class App : Application
{
    private Mutex? mutex;
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, error) =>
        {
            SaveFailure(error.Exception);
            MessageBox.Show(error.Exception.Message, "Starward Plus", MessageBoxButton.OK, MessageBoxImage.Error);
            error.Handled = true;
        };
        try
        {
            // Preserve all existing Inno command-line automation, including validation-only probes.
            if (e.Args.Any(x => x.StartsWith("/", StringComparison.Ordinal)))
            {
                using var session = new EngineSession();
                await session.InitializeAsync();
                Shutdown(await session.ForwardAsync(e.Args));
                return;
            }
            string mutexName = "Local\\StarwardPlus.Setup.Frontend";
#if INSTALLER_TEST
            mutexName += ".Test";
#endif
            mutex = new Mutex(true, mutexName, out bool created);
            if (!created) { MessageBox.Show("已有安装界面正在运行。 / The installer is already running.", "Starward Plus"); Shutdown(1); return; }
            var window = new MainWindow();
            MainWindow = window;
            window.Closed += (_, _) => Shutdown();
            window.Show();
        }
        catch (Exception error) { SaveFailure(error); MessageBox.Show(error.Message, "Starward Plus", MessageBoxButton.OK, MessageBoxImage.Error); Shutdown(1); }
    }
    protected override void OnExit(ExitEventArgs e) { mutex?.Dispose(); base.OnExit(e); }
    public static string ProductVersion => Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(x => x.Key == "ProductVersion")?.Value ?? "";
    private static void SaveFailure(Exception error)
    {
        try
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StarwardPlus", "InstallerLogs");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "startup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log"), error.ToString());
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
