$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
function Source($name) { [IO.File]::ReadAllText((Join-Path $root "src/Starward/$name")) }
$checks = [ordered]@{
    'startup uses owned root' = (Source 'AppConfig.Configuration.cs').Contains('paths.EnsureWritable()')
    'default main-window hotkey absent' = !(Source 'AppConfig.Setting.cs').Contains('GetValue("1+83")')
    'default screenshot hotkey absent' = !(Source 'AppConfig.Setting.cs').Contains('GetValue("1+68")')
    'hotkey manager has no default global keys' = !(Source 'Features/Setting/HotkeyManager.cs').Contains('MOD_ALT')
    'RPC command line credentials never logged' = !(Source 'Features/RPC/RpcRunner.cs').Contains('Environment.CommandLine')
    'GUI command line tokens never logged' = !(Source 'AppConfig.ServiceProvider.cs').Contains('Environment.CommandLine')
    'launcher check blocked before release lookup' = (Source 'Features/Update/UpdateService.cs').Contains('if (PlusIdentity.ManualLauncherUpdates) return null;')
    'launcher package download blocked' = (Source 'Features/Update/SetupService.cs').Contains('if (PlusIdentity.ManualLauncherUpdates) throw')
    'telemetry service has no timer' = !(Source 'Features/Update/LogUploadService.cs').Contains('Timer')
    'database automatic backups owned' = (Source 'Features/Database/DatabaseService.cs').Contains('string folder = PlusIdentity.Paths.Backups;')
    'manual backup location owned' = !(Source 'Features/Setting/FileManageSetting.xaml.cs').Contains('"DatabaseBackup"')
    'protocol handlers use same root command' = ([regex]::Matches((Source 'Features/UrlProtocol/UrlProtocolService.cs'), 'PlusIdentity.ProtocolCommand\(exe\)').Count -eq 2)
    'login request schema matches callback' = (Source 'Features/Passport/HypLoginWindow.xaml.cs').Contains('query.Add(new("schema", PlusIdentity.LoginProtocol))')
    'GameBar association never written automatically' = !(Source 'Features/GamepadControl/GamepadController.cs').Contains('"UseNexusForGameBarEnabled"')
    'exit does not restore another app system settings' = !(Source 'App.xaml.cs').Contains('GamepadController.RestoreGamepadGuideButtonForGameBar()')
    'playtime child inherits own data root' = (Source 'Features/PlayTime/PlayTimeRecordService.cs').Contains('{process.Id} {PlusIdentity.ChildRootArgument}')
    'cloud playtime child inherits own data root' = (Source 'Features/CloudGame/CloudGameButton.xaml.cs').Contains('{p.Id} {PlusIdentity.ChildRootArgument}')
}
foreach ($item in $checks.GetEnumerator()) { Write-Output "$(if ($item.Value) {'PASS'} else {'FAIL'}) $($item.Key)" }
if ($checks.Values -contains $false) { throw 'Plus isolation source audit failed.' }
Write-Output "All $($checks.Count) isolation wiring checks passed."
