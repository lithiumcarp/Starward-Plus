using Microsoft.UI.Xaml;
using System;
using System.IO;
using Windows.Storage;
using Windows.System;

namespace Starward.Features.Setting;

public sealed partial class AboutSetting : PageBase
{
    internal static string LicenseText { get; } = ReadLicense();

    public AboutSetting()
    {
        InitializeComponent();
        LicenseNotice.Text = LicenseText;
        NoticeFolderLink.Visibility = Directory.Exists(NoticePath) ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string NoticePath => Path.Combine(AppContext.BaseDirectory, "Licenses");

    private async void OpenNoticeFolder_Click(object sender, RoutedEventArgs e)
    {
        try { await Launcher.LaunchFolderAsync(await StorageFolder.GetFolderFromPathAsync(NoticePath)); }
        catch (IOException) { NoticeFolderLink.IsEnabled = false; }
        catch (UnauthorizedAccessException) { NoticeFolderLink.IsEnabled = false; }
    }

    private static string ReadLicense()
    {
        using var stream = typeof(AboutSetting).Assembly.GetManifestResourceStream("StarwardPlus.UpstreamLicense");
        using var reader = new StreamReader(stream!);
        return reader.ReadToEnd();
    }
}
