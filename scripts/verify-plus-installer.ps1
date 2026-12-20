param(
    [string]$Compiler = (Join-Path (Split-Path $PSScriptRoot) '.build/tools/inno7/ISCC.exe'),
    [switch]$FreshInstall,
    [string]$Python = 'python'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$version = [regex]::Match((Get-Content (Join-Path $root 'src/Starward/PlusIdentity.cs') -Raw), 'const string Version = "([^"]+)"').Groups[1].Value
$payload = Join-Path $root "artifacts/StarwardPlus-Installer-$version/app-$version"
$setup = Join-Path $root "artifacts/installers/StarwardPlus-$version-Setup-Test.exe"
$workspace = Join-Path $root ('.build/installer-test-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
$program = Join-Path $workspace '游戏 2026\00123\Starward Plus'
$data = Join-Path $workspace '游戏 2026\00123\Starward Plus Data'
$desktop = Join-Path $workspace '隔离桌面'
$link = Join-Path $desktop 'Starward Plus.lnk'
$wrong = Join-Path $workspace '不应创建的新目录'
$stateKey = 'HKCU:\Software\StarwardPlus\InstallerTest'
if (Test-Path $stateKey) { throw '存在以前的安装验证状态，请先卸载该测试副本并清理 InstallerTest 注册表项。' }
New-Item -ItemType Directory -Force $workspace | Out-Null
$checks = [Collections.Generic.List[string]]::new()
function Check([bool]$ok, [string]$name) {
    if (!$ok) { throw $name }
    $checks.Add($name)
    Write-Output "PASS $name"
}
function Install([string]$file, [string]$name, [bool]$success = $true, [string[]]$extra = @()) {
    $log = Join-Path $workspace "$name.log"
    $args = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NOICONS','/TASKS=',('/DIR="'+$program+'"'),('/DATADIR="'+$(if($name -eq 'first'){$data}else{$wrong})+'"'),('/LOG="'+$log+'"'),('/TESTDESKTOPDIR="'+$desktop+'"'))
    $p = Start-Process -FilePath $file -ArgumentList ($args + $extra) -WindowStyle Hidden -Wait -PassThru
    Check (($p.ExitCode -eq 0) -eq $success) "$name installer exit ($($p.ExitCode))"
}
function ReadLocation {
    [IO.File]::ReadAllLines((Join-Path $program 'StarwardPlus.storage'), [Text.Encoding]::UTF8)
}
function HashFolder([string]$folder) {
    $result = @{}
    foreach ($file in Get-ChildItem -LiteralPath $folder -File -Recurse) {
        $result[[IO.Path]::GetRelativePath($folder, $file.FullName)] = (Get-FileHash $file.FullName).Hash
    }
    return $result
}
function HashData { HashFolder (Join-Path $data 'UserData') }
function SameFiles($left, $right) {
    $left.Count -eq $right.Count -and @($left.Keys | Where-Object { $left[$_] -ne $right[$_] }).Count -eq 0
}
function UseFixture([string]$action, [string]$folder) {
    & $Python (Join-Path $PSScriptRoot 'installer-fixture.py') $action $folder
    if ($LASTEXITCODE -ne 0) { throw "Synthetic migration fixture failed ($action)" }
}
function VerifyInstalled {
    $reportPath = Join-Path $data 'Cache/plus-verification.json'
    if (Test-Path -LiteralPath $reportPath) { Remove-Item -LiteralPath $reportPath }
    $exe = Join-Path $app 'StarwardPlus.exe'
    $p = Start-Process -FilePath $exe -ArgumentList '--plus-verify' -WorkingDirectory $app -WindowStyle Hidden -PassThru
    try {
        for ($i=0; $i -lt 180 -and !(Test-Path $reportPath); $i++) {
            Start-Sleep -Milliseconds 500
            if ($p.HasExited) { throw "Installed app exited $($p.ExitCode)" }
        }
        Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
    } finally {
        if (!$p.HasExited -and $p.Path -eq $exe) { Stop-Process -Id $p.Id; $p.WaitForExit(5000) | Out-Null }
    }
}
try {
    $legacyProbe = Join-Path $data '.plus-install-write-test'
    [IO.Directory]::CreateDirectory($data) | Out-Null
    [IO.Directory]::CreateDirectory($desktop) | Out-Null
    [IO.File]::WriteAllText($legacyProbe, 'owned by user')
    $oldSetup = Join-Path $root 'artifacts/installers/StarwardPlus-1.2.2-Setup-Test.exe'
    if (!$FreshInstall -and (Test-Path $oldSetup)) {
        Install $oldSetup 'first'
        [IO.File]::WriteAllText($legacyProbe, 'owned by user')
        $config = Join-Path $data 'config.ini'
        [IO.File]::WriteAllText($config, 'Language=zh-CN')
        $configHash = (Get-FileHash $config).Hash
        $previous = ReadLocation
        $shell = New-Object -ComObject WScript.Shell
        $shortcut = $shell.CreateShortcut($link)
        $shortcut.TargetPath = Join-Path $program 'app-1.2.2/StarwardPlus.exe'
        $shortcut.WorkingDirectory = Split-Path $shortcut.TargetPath
        $shortcut.IconLocation = $shortcut.TargetPath + ',0'
        $shortcut.Save()
        $otherLink = Join-Path $desktop 'Starward.lnk'
        $otherShortcut = $shell.CreateShortcut($otherLink)
        $otherShortcut.TargetPath = Join-Path $workspace 'unrelated.exe'
        $otherShortcut.Save()
        $otherHash = (Get-FileHash $otherLink).Hash
        Install $setup 'upgrade-from-1.2.2'
        Check ($shell.CreateShortcut($link).TargetPath -eq (Join-Path $program "StarwardPlus.Launch.exe").Replace('/', '\')) 'Upgrade retargets the existing desktop shortcut'
        Check ((Get-FileHash $otherLink).Hash -eq $otherHash) 'An unrelated desktop shortcut is untouched'
        Check ((ReadLocation)[2] -eq $previous[2]) 'Upgrade from 1.2.2 keeps the data identity'
        $backupConfig = @(Get-ChildItem (Join-Path $data 'Backups') -Filter config.ini -File -Recurse)
        Check ($backupConfig.Count -eq 1 -and (Get-FileHash $backupConfig[0].FullName).Hash -eq $configHash -and (Get-FileHash $config).Hash -eq $configHash) 'Upgrade preserves and backs up configuration before first database creation'
    } else {
        Install $setup 'first'
        Check (!(Test-Path -LiteralPath $link)) 'New install respects the disabled desktop shortcut option'
    }
    Check ([IO.File]::ReadAllText($legacyProbe) -eq 'owned by user') 'Installer preserves pre-existing probe filename'
    $location = ReadLocation
    Check ($location[0] -eq 'StarwardPlus.Storage.v1' -and $location[1] -eq $data) 'Unicode custom resource location saved'
    Check ((Get-Content (Join-Path $data '.starward-plus-data') -Raw).Trim() -eq $location[2]) 'Resource identity matches installation'
    $app = Join-Path $program "app-$version"
    Check (@(Get-ChildItem -LiteralPath $app -Recurse -Filter *.pdb -File).Count -eq 0) 'Installed runtime omits developer debug symbols'
    $entry = Join-Path $program 'StarwardPlus.Launch.exe'
    $pointer = Join-Path $program 'StarwardPlus.current'
    Check (([IO.File]::ReadAllLines($pointer))[0] -eq $version -and (Test-Path $entry)) 'Stable entry resolves installed release'
    if (!$FreshInstall -and (Test-Path $oldSetup)) {
        Check (([IO.File]::ReadAllLines($pointer))[1] -eq '1.2.2' -and (Test-Path "$program/app-1.2.2/StarwardPlus.exe")) 'Old release retained for failed first start'
        Check ($shell.CreateShortcut($link).IconLocation -like '*StarwardPlus.ico*') 'Old icon reference points at permanent icon'
        $customPath = Join-Path $desktop 'renamed.lnk'
        $custom = $shell.CreateShortcut($customPath)
        $custom.TargetPath = Join-Path $program 'app-1.2.2/StarwardPlus.exe'
        $custom.Arguments = '--hide'
        $custom.IconLocation = "$env:WINDIR\System32\shell32.dll,5"
        $custom.Save()
        $result = Start-Process -FilePath $entry -ArgumentList "--test-links ""$desktop""" -WindowStyle Hidden -PassThru -Wait
        $read = $shell.CreateShortcut($customPath)
        Check ($result.ExitCode -eq 0 -and $read.TargetPath -eq $entry -and $read.IconLocation -like '*shell32.dll,5' -and $read.Arguments -eq '--hide') 'Custom icon and arguments survive migration'
    }
    $result = Start-Process -FilePath $entry -ArgumentList "--verify-files $version" -WindowStyle Hidden -PassThru -Wait
    Check ($result.ExitCode -eq 0) 'Installed release matches the file catalog'
    $native = VerifyInstalled
    $payloadHash = (Get-FileHash (Join-Path $payload 'StarwardPlus.dll')).Hash
    Check ($native.Passed -and $native.DllSHA256 -eq $payloadHash) "Installed application resolves its storage automatically ($($native.Checks.Count) native checks)"
    $before = HashData
    $dbLock = [IO.File]::Open((Join-Path $data 'UserData/StarwardDatabase.db'), 'Open', 'ReadWrite', 'Read')
    try { Install $setup 'database-busy' $false } finally { $dbLock.Dispose() }
    $originalId = (Get-ItemProperty -LiteralPath $stateKey).DataId
    try {
        Remove-ItemProperty -LiteralPath $stateKey -Name DataId
        Install $setup 'incomplete-registration' $false
    } finally { Set-ItemProperty -LiteralPath $stateKey -Name DataId -Value $originalId }
    Install $setup 'same-version'
    $after = HashData
    Check ($before.Count -eq $after.Count -and @($before.Keys | Where-Object { $before[$_] -ne $after[$_] }).Count -eq 0) 'Same-version reinstall preserves all UserData bytes'
    Check (!(Test-Path $wrong) -and (ReadLocation)[1] -eq $data) 'Update ignores a replacement data address and inherits the original'
    Check (@(Get-ChildItem (Join-Path $data 'Backups') -Recurse -Filter StarwardDatabase.db).Count -gt 0) 'Upgrade creates a database backup'
    if (!$FreshInstall -and (Test-Path $oldSetup)) {
        Install $oldSetup 'rollback-to-1.2.2'
        Check ((ReadLocation)[1] -eq $data -and ([IO.File]::ReadAllLines($pointer))[0] -eq '1.2.2') 'Rollback preserves data location and restores stable entry'
        Check (SameFiles $before (HashData)) 'Rollback leaves all user data byte-identical'
        $rollback = Start-Process -FilePath $entry -ArgumentList '--verify-files 1.2.2' -WindowStyle Hidden -PassThru -Wait
        Check ($rollback.ExitCode -eq 0) 'Restored 1.2.2 passes manifest checks'
        Install $setup 'upgrade-after-rollback'
        Check ((SameFiles $before (HashData)) -and ([IO.File]::ReadAllLines($pointer))[0] -eq $version) 'Upgrade after rollback preserves user data'
    }
    $future = '99.0.0-installer-test'
    $futureManifest=Join-Path $root ".build/plus-entry/manifests/$future.sha256"
    Copy-Item -LiteralPath "$root/.build/plus-entry/manifests/$version.sha256" -Destination $futureManifest
    & $Compiler /Qp "/DAppVersion=$future" /DFileVersion=99.0.0.0 "/DPayloadDir=$payload" "/DOutputFolder=$workspace" /DTestBuild (Join-Path $root 'installer/StarwardPlus.iss')
    Remove-Item -LiteralPath $futureManifest
    if ($LASTEXITCODE -ne 0) { throw 'Future layout compilation failed' }
    Install (Join-Path $workspace "StarwardPlus-$future-Setup-Test.exe") 'future-version'
    Check ((Test-Path (Join-Path $program "app-$future/StarwardPlus.exe")) -and (ReadLocation)[1] -eq $data) 'Next-version directory retains the same resource location'
    $after = HashData
    Check (@($before.Keys | Where-Object { $before[$_] -ne $after[$_] }).Count -eq 0) 'Version update preserves all UserData bytes'
    $marker = Join-Path $data '.starward-plus-data'
    $originalMarker = [IO.File]::ReadAllText($marker)
    try {
        [IO.File]::WriteAllText($marker, ('b' * 64))
        Install $setup 'wrong-identity' $false
    } finally { [IO.File]::WriteAllText($marker, $originalMarker) }
    $hidden = $data + '-temporarily-unavailable'
    if (![IO.Path]::GetFullPath($hidden).StartsWith([IO.Path]::GetFullPath($workspace) + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe test move' }
    try {
        Move-Item -LiteralPath $data -Destination $hidden
        Install $setup 'missing-drive' $false
        Check (!(Test-Path $data)) 'Missing storage does not produce an empty replacement directory'
    } finally {
        if (Test-Path $hidden) { Move-Item -LiteralPath $hidden -Destination $data }
    }
    $uninstaller = Join-Path $program 'unins000.exe'
    $p = Start-Process -FilePath $uninstaller -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART') -WindowStyle Hidden -Wait -PassThru
    Check ($p.ExitCode -eq 0) 'Uninstall succeeds'
    $after = HashData
    Check (@($before.Keys | Where-Object { $before[$_] -ne $after[$_] }).Count -eq 0) 'Uninstall retains all UserData bytes'
    Install $setup 'reinstall'
    Check ((ReadLocation)[1] -eq $data) 'Reinstall after uninstall rediscovers the chosen resource address'
    $source = Join-Path $workspace '原版测试数据'
    UseFixture 'source' $source
    $originalSource = HashFolder $source
    $target = Join-Path $data 'UserData'
    UseFixture 'target' $target
    $sourceOption = '/IMPORTSOURCE="' + $source + '"'
    Install $setup 'skip-migration' $true @($sourceOption)
    UseFixture 'skip' $target
    Check $true 'Detected original is skipped by default'
    Install $setup 'import-original' $true @($sourceOption, '/IMPORTSTARWARD=1')
    UseFixture 'verify' $target
    Check $true 'Compatible history and settings imported with Plus values preserved'
    $imported = UseFixture 'snapshot' $target
    Install $setup 'repeat-import' $true @($sourceOption, '/IMPORTSTARWARD=1')
    UseFixture 'verify' $target
    Check (SameFiles $originalSource (HashFolder $source)) 'Original database, WAL and assets remain byte-identical'
    Check ($imported -eq (UseFixture 'snapshot' $target)) 'Repeat import leaves database contents and assets identical'
    Check ((Get-Content -LiteralPath (Join-Path $data 'Logs/StarwardImport.txt') -First 1) -like '*未发现可新增*') 'Unchanged reimport clearly reports that no data was added'
    $broken = Join-Path $workspace '损坏的来源'
    [IO.Directory]::CreateDirectory($broken) | Out-Null
    [IO.File]::WriteAllText((Join-Path $broken 'StarwardDatabase.db'), 'not SQLite')
    Install $setup 'bad-import' $true @(('/IMPORTSOURCE="' + $broken + '"'), '/IMPORTSTARWARD=1')
    UseFixture 'verify' $target
    Check ($imported -eq (UseFixture 'snapshot' $target)) 'Rejected source leaves database contents and assets intact'
    $native = VerifyInstalled
    Check ($native.Passed -and $native.DllSHA256 -eq $payloadHash) "Installed app starts after successful and rejected import ($($native.Checks.Count) native checks)"
    UseFixture 'edit-target' $target
    UseFixture 'append-source' $source
    $appendedSource = HashFolder $source
    Install $setup 'incremental-reimport' $true @($sourceOption, '/IMPORTSTARWARD=1')
    UseFixture 'verify-appended' $target
    Check $true 'Repeat import adds new records, preserves edited Plus values and skips already-folded events'
    $incremental = UseFixture 'snapshot' $target
    Install $setup 'repeat-incremental-reimport' $true @($sourceOption, '/IMPORTSTARWARD=1')
    UseFixture 'verify-appended' $target
    Check ($incremental -eq (UseFixture 'snapshot' $target)) 'Repeating incremental import leaves contents, sequences and wallpaper bytes unchanged'
    Check (SameFiles $appendedSource (HashFolder $source)) 'Incremental import keeps the updated original source unchanged'
    $native = VerifyInstalled
    Check ($native.Passed -and $native.DllSHA256 -eq $payloadHash) "Installed app starts after incremental and repeated import ($($native.Checks.Count) native checks)"
    if (!$FreshInstall -and (Test-Path $oldSetup)) {
        Install $oldSetup 'final-rollback'
        $app = Join-Path $program 'app-1.2.2'
        $prior = VerifyInstalled
        Check ($prior.Passed -and $prior.DllSHA256 -eq (Get-FileHash "$root/artifacts/StarwardPlus-Installer-1.2.2/app-1.2.2/StarwardPlus.dll").Hash) "Rolled back 1.2.2 starts against upgraded test data ($($prior.Checks.Count) checks)"
    }
    $result = @{ EntrySHA256=(Get-FileHash "$root/installer/Entry.cs").Hash; Passed=$true; Checks=$checks; PayloadSHA256=(Get-FileHash (Join-Path $payload 'StarwardPlus.dll')).Hash; ScriptSHA256=(Get-FileHash (Join-Path $root 'installer/StarwardPlus.iss')).Hash; BridgeSHA256=(Get-FileHash (Join-Path $root 'installer/EngineBridge.iss')).Hash; NativeChecks=$native.Checks.Count; Workspace=$workspace }
    $result | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $root '.build/installer-validation.json')
    $p = Start-Process -FilePath $uninstaller -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART') -WindowStyle Hidden -Wait -PassThru
    if ($p.ExitCode -eq 0) { Remove-Item -LiteralPath $stateKey -Recurse }
} catch {
    Write-Output "Test workspace retained at $workspace"
    throw
}
