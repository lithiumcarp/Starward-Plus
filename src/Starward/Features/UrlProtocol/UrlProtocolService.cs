using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Starward.Core;
using Starward.Core.HoYoPlay;
using Starward.Features.GameLauncher;
using Starward.Features.PlayTime;
using System;
using System.IO;
using System.Threading.Tasks;
using System.Web;
using Vanara.PInvoke;

namespace Starward.Features.UrlProtocol;

internal class UrlProtocolService
{



    public static void RegisterProtocol()
    {
        UnregisterProtocol();
        string exe = Setting.StorageCare.Entry ?? AppConfig.StarwardExecutePath;
        string command = PlusIdentity.ProtocolCommand(exe);
        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Classes\starward-plus", "", "URL:Starward Plus Protocol");
        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Classes\starward-plus", "URL Protocol", "");
        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Classes\starward-plus\DefaultIcon", "", $"\"{exe}\",0");
        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Classes\starward-plus\Shell\Open\Command", "", command);
    }


    public static void RegisterHypLoginProtocol()
    {
        UnregisterHypLoginProtocol();
        string exe = Setting.StorageCare.Entry ?? AppConfig.StarwardExecutePath;
        string command = PlusIdentity.ProtocolCommand(exe);
        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Classes\starward-plus-hyp-login", "", "URL:Starward Plus Protocol");
        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Classes\starward-plus-hyp-login", "URL Protocol", "");
        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Classes\starward-plus-hyp-login\DefaultIcon", "", $"\"{exe}\",0");
        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Classes\starward-plus-hyp-login\Shell\Open\Command", "", command);
    }



    public static void UnregisterHypLoginProtocol()
    {
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\starward-plus-hyp-login", false);
    }


    public static void UnregisterProtocol()
    {
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\starward-plus", false);
    }



    public static async Task<bool> HandleUrlProtocolAsync(string url)
    {
        var log = AppConfig.GetLogger<UrlProtocolService>();
        try
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme.Equals(PlusIdentity.Protocol, StringComparison.OrdinalIgnoreCase))
            {
                if (uri.Host is "startgame")
                {
                    if (GameBiz.TryParse(uri.AbsolutePath.Trim('/'), out GameBiz biz) && GameId.FromGameBiz(biz) is GameId gameId)
                    {
                        var kvs = HttpUtility.ParseQueryString(uri.Query);
                        string? installPath = ResolveRegisteredInstallPath(gameId, kvs["install_path"]);
                        await AppConfig.GetService<GameLauncherService>().StartGameAsync(gameId, installPath);
                    }
                    else
                    {
                        throw new ArgumentException($"Cannot parse the game_biz \"{uri.AbsolutePath.Trim('/')}\".");
                    }
                    return true;
                }
                if (uri.Host is "playtime")
                {
                    if (GameBiz.TryParse(uri.AbsolutePath.Trim('/'), out GameBiz biz) && GameId.FromGameBiz(biz) is GameId gameId)
                    {
                        var kvs = HttpUtility.ParseQueryString(uri.Query);
                        if (int.TryParse(kvs["pid"], out int pid))
                        {
                            await AppConfig.GetService<PlayTimeRecordService>().StartProcessToLogAsync(gameId, pid);
                        }
                        else
                        {
                            await AppConfig.GetService<PlayTimeRecordService>().StartProcessToLogAsync(gameId);
                        }
                    }
                    else
                    {
                        throw new ArgumentException($"Cannot parse the game_biz \"{uri.AbsolutePath.Trim('/')}\".");
                    }
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Handle url protocol");
            User32.MessageBox(HWND.NULL, ex.Message, PlusIdentity.ProductName);
            return true;
        }
        return false;
    }

    internal static string? ResolveRegisteredInstallPath(GameId gameId, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string? registered = GameLauncherService.GetGameInstallPath(gameId);
        if (registered is null || !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(registered)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("启动链接中的目录与已登记的游戏目录不一致，请在启动器中定位游戏后重试。");
        return registered;
    }


}
