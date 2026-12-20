using Starward.Helpers;
static void Check(bool ok, string name) { if (!ok) throw new Exception(name); Console.WriteLine("PASS " + name); }
Check(GameFontPolicy.ForGame("hk4e_cn")?.FileName == "Genshin.otf", "Genshin scoped font");
Check(GameFontPolicy.ForGame("hkrpg_global")?.FileName == "StarRail.otf", "Star Rail global uses its font");
Check(GameFontPolicy.ForGame("nap_bilibili")?.FileName == "ZZZ.ttf", "ZZZ channel shares game font");
Check(GameFontPolicy.ForGame("hyg_cn")?.Family == "SDK_SC_Web", "Provided Petit Planet family");
Check(GameFontPolicy.ForGame("bh3_cn") is null, "Unconfirmed Honkai3 stays default");
Check(GameFontPolicy.ForGame("unknown_cn") is null && GameFontPolicy.ForGame(null) is null, "Unknown and missing game stay default");
Check(GameFontPolicy.IsGamePage("GameLauncherPage") && GameFontPolicy.IsGamePage("GachaLogPage") && GameFontPolicy.IsGamePage("ScreenshotPage"), "Game content pages included");
Check(GameFontPolicy.IsGamePage("GameSettingPage") && GameFontPolicy.IsGamePage("GameRecordPage"), "Game settings and records included");
Check(!GameFontPolicy.IsGamePage("SettingPage") && !GameFontPolicy.IsGamePage("GeneralSetting") && !GameFontPolicy.IsGamePage("ScreenshotSetting"), "Launcher settings remain default even with game navigation parameter");
Check(!GameFontPolicy.IsGamePage("LauncherConfigView") && !GameFontPolicy.IsGamePage("BlankPage"), "Catalogue public surface and blank page excluded");
