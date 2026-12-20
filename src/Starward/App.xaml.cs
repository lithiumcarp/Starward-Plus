using CommunityToolkit.Mvvm.Messaging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Starward.Features.Database;
using Starward.Features.GamepadControl;
using Starward.Features.Passport;
using Starward.Features.ViewHost;
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Vanara.PInvoke;
using Windows.ApplicationModel.Activation;


namespace Starward;

public partial class App : Application
{

    private readonly DispatcherQueue _uiDispatcherQueue;


    public static new App Current => (App)Application.Current;


    public App()
    {
        this.InitializeComponent();
        RequestedTheme = ApplicationTheme.Dark;
        _uiDispatcherQueue = DispatcherQueue.GetForCurrentThread();
        UnhandledException += App_UnhandledException;
    }


    private void App_UnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        string logFile = AppConfig.LogFile;
        if (string.IsNullOrWhiteSpace(logFile))
        {
            string logFolder = PlusIdentity.Paths.Logs;
            Directory.CreateDirectory(logFolder);
            logFile = Path.Combine(logFolder, $"StarwardPlus_{DateTime.Now:yyMMdd}.log");
        }
        var sb = new StringBuilder();
        sb.AppendLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] App Crash:");
        sb.AppendLine(e.Exception.ToString());
        if (e.Exception.Data.Count > 0)
        {
            foreach (DictionaryEntry item in e.Exception.Data)
            {
                sb.AppendLine($"{item.Key}: {item.Value}");
            }
        }
        using var fs = File.Open(logFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        using var sw = new StreamWriter(fs);
        sw.Write(sb);
    }


    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs launchArgs)
    {
        string[] args = Environment.GetCommandLineArgs().Skip(1).ToArray();


        if (AppConfig.UserDataFolder is null)
        {
            if (await new WelcomeWindow().WaitAsync())
            {
                AppConfig.LoadConfiguration();
            }
            else
            {
                Environment.Exit(0);
            }
        }

        instance = AppInstance.FindOrRegisterForKey(PlusIdentity.MainInstanceKey);
        if (!instance.IsCurrent)
        {
            await instance.RedirectActivationToAsync(instance.GetActivatedEventArgs());
            Environment.Exit(0);
        }
        instance = AppInstance.GetCurrent();
        instance.Activated += AppInstance_Activated;
        if (!args.Contains("--plus-verify") && !args.Contains("--plus-switch-stress"))
        {
            Features.RuntimeBudget.Start(args.Contains("--hide"));
            AppConfig.GetService<Features.PlayTime.PlayTimeRecordService>().StartMonitoring();
        }

        if (Environment.GetCommandLineArgs().Contains("--hide"))
        {
            m_SystemTrayWindow = new SystemTrayWindow();
        }
        else
        {
            if (args.Contains("--plus-verify")) File.WriteAllText(Path.Combine(PlusIdentity.Paths.Cache, "plus-startup-progress.txt"), "Before MainWindow constructor");
            m_MainWindow = new MainWindow();
            if (args.Contains("--plus-verify")) File.WriteAllText(Path.Combine(PlusIdentity.Paths.Cache, "plus-startup-progress.txt"), "Before Activate");
            m_MainWindow.Activate();
            _ = Task.Run(DatabaseService.TrimExpiredCache);
            if (!args.Contains("--plus-verify") && !args.Contains("--plus-switch-stress"))
                _ = Features.Setting.StorageCare.AfterLaunchAsync(m_MainWindow);
            if (args.Contains("--plus-verify")) File.WriteAllText(Path.Combine(PlusIdentity.Paths.Cache, "plus-startup-progress.txt"), "After Activate");
            if (args.Contains("--plus-verify"))
            {
                await Features.PlusVerification.RunAsync(m_MainWindow);
            }
            if (args.Contains("--plus-switch-stress"))
                await Features.SwitchStressVerification.RunAsync();
        }
    }




    private AppInstance instance;

    private MainWindow m_MainWindow;

    private SystemTrayWindow m_SystemTrayWindow;



    public void EnsureMainWindow()
    {
        m_MainWindow ??= new MainWindow();
        m_MainWindow.Activate();
        m_MainWindow.Show();
    }


    public void EnsureSystemTray()
    {
        m_SystemTrayWindow ??= new SystemTrayWindow();
    }



    private void AppInstance_Activated(object? sender, AppActivationArguments e)
    {
        try
        {
            _uiDispatcherQueue.TryEnqueue(EnsureMainWindow);
            if (e.Data is ILaunchActivatedEventArgs { Arguments: string arguments })
            {
                string?[] args = Shell32.CommandLineToArgvW(arguments);
                if (args.Length > 1)
                {
                    string? url = args[1];
                    if (url?.StartsWith(PlusIdentity.LoginProtocol + "://") ?? false)
                    {
                        WeakReferenceMessenger.Default.Send(new HypThirdPartyLoginMessage(url));
                    }
                }
            }
        }
        catch { }
    }



    public static AppInstance? FindInstanceForKey(string key)
    {
        foreach (var item in AppInstance.GetInstances())
        {
            if (item.Key == key)
            {
                return item;
            }
        }
        return null;
    }



    private bool _exiting;

    public async void Exit(bool quickExit = false)
    {
        if (_exiting) return;
        _exiting = true;
        Features.GameSelector.GameSwitcher.FlushSelection();
        Features.GameRecord.DailyNote.ReminderCenter.Stop();
        await AppConfig.GetService<Features.PlayTime.PlayTimeRecordService>().StopMonitoringAsync();
        // Plus never changes the system Game Bar associations.
        if (!quickExit)
        {
            try
            {
                m_MainWindow?.Hide();
                await Task.Run(DatabaseService.AutoBackupToAppDataLocal);
            }
            catch { }
        }
        AppInstance.GetCurrent().UnregisterKey();
        m_MainWindow?.Close();
        m_SystemTrayWindow?.Close();
        Application.Current.Exit();
    }



}
