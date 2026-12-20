param(
    [string]$AppDirectory = (Join-Path (Split-Path $PSScriptRoot) 'artifacts/StarwardPlus-0.1.0-preview.14/app-0.1.0-preview.14'),
    [string]$DataRoot
)
$ErrorActionPreference = 'Stop'
$cache = if ($DataRoot) { Join-Path $DataRoot 'Cache' } else { Join-Path $AppDirectory 'StarwardPlus.Development/Cache' }
$reportPath = Join-Path $cache 'plus-verification.json'
if (Test-Path -LiteralPath $reportPath) { Remove-Item -LiteralPath $reportPath }
$launchArguments = @('--plus-verify')
if ($DataRoot) { $launchArguments += '--plus-root64=' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([IO.Path]::GetFullPath($DataRoot))) }
$plusProcess = Start-Process -FilePath (Join-Path $AppDirectory 'StarwardPlus.exe') -ArgumentList $launchArguments -WorkingDirectory $AppDirectory -WindowStyle Hidden -PassThru
@{Id=$plusProcess.Id;Path=(Join-Path $AppDirectory 'StarwardPlus.exe')} | ConvertTo-Json | Set-Content (Join-Path (Split-Path $PSScriptRoot) '.build/verification-process.json')
try {
for ($i=0; $i -lt 180; $i++) {
    Start-Sleep -Milliseconds 500
    if (Test-Path -LiteralPath $reportPath) {
        $report = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
        $report | Select-Object Passed,Error,@{N='Checks';E={$_.Checks.Count}},@{N='Frames';E={$_.Frames.Count}} | ConvertTo-Json
        if (!$report.Passed) { throw $report.Error }
        return
    }
    if ($plusProcess.HasExited) {
        Get-ChildItem $cache -Filter '*progress.txt' | ForEach-Object { Get-Content $_.FullName }
        throw ('Plus异常退出：0x'+$plusProcess.ExitCode.ToString('X'))
    }
}
throw '原生验证未在90秒内生成报告。'
} finally {
    $plusProcess.Refresh()
    if (!$plusProcess.HasExited -and $plusProcess.Path -eq (Join-Path $AppDirectory 'StarwardPlus.exe')) {
        Stop-Process -Id $plusProcess.Id
        $plusProcess.WaitForExit(5000) | Out-Null
    }
}
