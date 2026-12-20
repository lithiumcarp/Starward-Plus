param([Parameter(Mandatory)][string]$SetupPath)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$workspace = Join-Path $root ('.build/ui-bridge-test-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $workspace | Out-Null
$program = Join-Path $workspace '程序 空间'
$data = Join-Path $workspace '资源 数据'
$checks = [Collections.Generic.List[string]]::new()
$activeSetup = [IO.Path]::GetFullPath($SetupPath)
function Check([bool]$condition, [string]$label) {
    if (!$condition) { throw $label }
    $checks.Add($label)
    Write-Output "PASS $label"
}
function InvokeEngine([string[]]$parameters) {
    $start = [Diagnostics.ProcessStartInfo]::new($activeSetup)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    foreach ($parameter in (@('/VERYSILENT','/SUPPRESSMSGBOXES','/SP-','/NORESTART',"/TESTPROGRAMDIR=$program") + $parameters)) { $start.ArgumentList.Add($parameter) }
    $process = [Diagnostics.Process]::Start($start)
    try {
        if (!$process.WaitForExit(60000)) { throw 'Read-only bridge test timed out' }
        return $process.ExitCode
    } finally { $process.Dispose() }
}
$probePath = Join-Path $workspace '发现结果.json'
$null = InvokeEngine @("/PLUSPROBE=$probePath")
$snapshot = Get-Content -LiteralPath $probePath -Raw | ConvertFrom-Json
Check ($snapshot.Version -ne '' -and $snapshot.DefaultProgram -eq $program -and $snapshot.Copies.Count -eq 0) 'Test discovery is isolated from installed Plus'
Check (!(Test-Path -LiteralPath $program) -and !(Test-Path -LiteralPath $data)) 'Discovery does not create application or resource directories'
Check (!(Test-Path 'HKCU:\Software\StarwardPlus\InstallerTest')) 'Discovery does not create installation state'
$checkPath = Join-Path $workspace 'valid.json'
$null = InvokeEngine @("/PLUSCHECK=$checkPath","/DIR=$program","/DATADIR=$data",'/PLUSMODE=new')
$valid = Get-Content -LiteralPath $checkPath -Raw | ConvertFrom-Json
Check ($valid.Error -eq '') 'Valid Unicode folders pass engine validation'
Check (!(Test-Path -LiteralPath $program) -and !(Test-Path -LiteralPath $data)) 'Validation does not prepare or write target directories'
$checkPath = Join-Path $workspace 'overlap.json'
$null = InvokeEngine @("/PLUSCHECK=$checkPath","/DIR=$program","/DATADIR=$program\Data",'/PLUSMODE=new')
Check ((Get-Content -LiteralPath $checkPath -Raw | ConvertFrom-Json).Error -ne '') 'Engine rejects overlapping folders before deployment'
$checkPath = Join-Path $workspace 'missing-copy.json'
$null = InvokeEngine @("/PLUSCHECK=$checkPath","/PLUSCOPY=$workspace\不存在的Plus","/DIR=$program","/DATADIR=$data",'/PLUSMODE=existing')
Check ((Get-Content -LiteralPath $checkPath -Raw | ConvertFrom-Json).Error -ne '') 'A vanished selected copy is rejected before deployment'
Check (!(Test-Path 'HKCU:\Software\StarwardPlus\InstallerTest')) 'Rejected validation leaves installation state untouched'
$checkPath = Join-Path $workspace 'vanished-original.json'
$null = InvokeEngine @("/PLUSCHECK=$checkPath","/DIR=$program","/DATADIR=$data",'/PLUSMODE=new','/IMPORTSTARWARD=1',"/IMPORTSOURCE=$workspace\不存在的原版")
Check ((Get-Content -LiteralPath $checkPath -Raw | ConvertFrom-Json).Error -ne '') 'A vanished selected import source cannot silently fall back to another original'
$copyRoot = Join-Path $workspace '已有 Plus'
$oldData = Join-Path $workspace '最初确认的数据'
$newData = Join-Path $workspace '后来更换的数据'
$copyApp = Join-Path $copyRoot 'app-0.1.0-preview.14'
New-Item -ItemType Directory -Path $copyApp,$oldData,$newData | Out-Null
[IO.File]::WriteAllText((Join-Path $copyApp 'StarwardPlus.exe'), 'discovery-only fixture')
[IO.File]::WriteAllText((Join-Path $copyApp 'StarwardPlus.dll'), 'discovery-only fixture')
[IO.File]::WriteAllText((Join-Path $oldData '.starward-plus-data'), ('a' * 64))
[IO.File]::WriteAllText((Join-Path $newData '.starward-plus-data'), ('b' * 64))
[IO.File]::WriteAllLines((Join-Path $copyRoot 'StarwardPlus.storage'), @('StarwardPlus.Storage.v1',$newData,('b' * 64)))
$checkPath = Join-Path $workspace 'changed-location.json'
$null = InvokeEngine @("/PLUSCHECK=$checkPath","/PLUSCOPY=$copyRoot","/DIR=$copyRoot","/DATADIR=$oldData",'/PLUSMODE=existing',('/PLUSIDENTITY='+('a' * 64)))
Check ((Get-Content -LiteralPath $checkPath -Raw | ConvertFrom-Json).Error -ne '') 'Changed data location since discovery requires a fresh scan'
$checkPath = Join-Path $workspace 'changed-identity.json'
$null = InvokeEngine @("/PLUSCHECK=$checkPath","/PLUSCOPY=$copyRoot","/DIR=$copyRoot","/DATADIR=$newData",'/PLUSMODE=existing',('/PLUSIDENTITY='+('a' * 64)))
Check ((Get-Content -LiteralPath $checkPath -Raw | ConvertFrom-Json).Error -ne '') 'Changed data identity at the same path is rejected'
$nearbyOriginal = Join-Path $workspace '安装包旁的原版'
New-Item -ItemType Directory -Path $nearbyOriginal | Out-Null
[IO.File]::WriteAllText((Join-Path $nearbyOriginal 'Starward.exe'), 'discovery-only fixture')
$nearbySetup = Join-Path $nearbyOriginal 'Plus-Setup-Test.exe'
New-Item -ItemType HardLink -Path $nearbySetup -Value ([IO.Path]::GetFullPath($SetupPath)) | Out-Null
$activeSetup = $nearbySetup
$checkPath = Join-Path $workspace 'nearby-original.json'
$null = InvokeEngine @("/PLUSCHECK=$checkPath","/PLUSPACKAGEDIR=$nearbyOriginal","/DIR=$nearbyOriginal\Plus","/DATADIR=$data",'/PLUSMODE=new')
Check ((Get-Content -LiteralPath $checkPath -Raw | ConvertFrom-Json).Error -ne '') 'Original next to the outer package remains protected'
$nearbySetup = Join-Path $copyRoot 'Plus-Setup-Test.exe'
New-Item -ItemType HardLink -Path $nearbySetup -Value ([IO.Path]::GetFullPath($SetupPath)) | Out-Null
$activeSetup = $nearbySetup
$probePath = Join-Path $workspace 'nearby-plus.json'
$null = InvokeEngine @("/PLUSPROBE=$probePath")
$nearby = Get-Content -LiteralPath $probePath -Raw | ConvertFrom-Json
Check (@($nearby.Copies | Where-Object { $_.ProgramDir -eq $copyRoot -and $_.DataIdentity -eq ('b' * 64) }).Count -eq 1) 'Plus next to the outer package is discovered with its identity'
@{ Passed=$true; SetupSHA256=(Get-FileHash -LiteralPath $SetupPath).Hash; Checks=$checks; Workspace=$workspace } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $root '.build/installer-ui-bridge-validation.json')
