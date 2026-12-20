namespace Starward.Helpers;

public sealed record GameFontDescriptor(string FileName, string Family);

/// <summary>Explicit opt-in: launcher settings never inherit a game's typography.</summary>
public static class GameFontPolicy
{
    public static GameFontDescriptor? ForGame(string? gameBiz) => gameBiz?.Split('_')[0] switch
    {
        "hk4e" => new("Genshin.otf", "HYWenHei 85W"),
        "hkrpg" => new("StarRail.otf", "HYQiHei 65S"),
        "nap" => new("ZZZ.ttf", "inpin hongmengti"),
        "hyg" => new("PetitPlanet.ttf", "SDK_SC_Web"),
        _ => null,
    };

    public static bool IsGamePage(string page) => page is
        "GameLauncherPage" or "ScreenshotPage" or "ScreenshotPage2" or "GachaLogPage" or
        "GenshinBeyondGachaPage" or "GameSettingPage" or "GameRecordPage" or "SelfQueryPage" or
        "ShiyuDefensePage" or "DeadlyAssaultPage" or "InterKnotMonthlyReportPage" or
        "ImaginariumTheaterPage" or "SpiralAbyssPage" or "ApocalypticShadowPage" or
        "ChallengePeakPage" or "ForgottenHallPage" or "PureFictionPage" or
        "StygianOnslaughtPage" or "TravelersDiaryPage" or "SimulatedUniversePage" or
        "TrailblazeCalendarPage";
}
