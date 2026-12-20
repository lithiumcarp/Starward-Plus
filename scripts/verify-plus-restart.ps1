param(
    [Parameter(Mandatory)][string]$AppDirectory,
    [Parameter(Mandatory)][string]$FixtureDataRoot,
    [ValidateRange(2,10)][int]$Cycles = 3
)
$ErrorActionPreference = 'Stop'
$sourceRoot = Split-Path $PSScriptRoot
$fixtureRoot = [IO.Path]::GetFullPath($FixtureDataRoot)
if (!$fixtureRoot.StartsWith((Join-Path $sourceRoot '.build') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw '重启验证仅允许使用工作区 .build 中的独立数据副本。'
}
$results = @()
$identityPath = Join-Path $sourceRoot '.build/verification-process.json'
for ($cycle = 1; $cycle -le $Cycles; $cycle++) {
    if (Test-Path -LiteralPath $identityPath) { Remove-Item -LiteralPath $identityPath }
    try {
        & (Join-Path $PSScriptRoot 'verify-plus.ps1') -AppDirectory $AppDirectory -DataRoot $fixtureRoot
        $report = Get-Content (Join-Path $fixtureRoot 'Cache/plus-verification.json') -Raw | ConvertFrom-Json
        $results += @{Cycle=$cycle;Passed=$report.Passed;Checks=$report.Checks.Count;DllSHA256=$report.DllSHA256}
    } finally {
        if (Test-Path -LiteralPath $identityPath) {
            $identity = Get-Content -LiteralPath $identityPath -Raw | ConvertFrom-Json
            $running = Get-Process -Id $identity.Id -ErrorAction SilentlyContinue
            if ($running -and $running.Path -eq $identity.Path) { Stop-Process -Id $running.Id; $running.WaitForExit(5000) | Out-Null }
        }
    }
}
$results | ConvertTo-Json | Set-Content (Join-Path $sourceRoot '.build/restart-verification.json')
Write-Output "通过 $Cycles 次独立进程冷启动和全部原生检查。"
