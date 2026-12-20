$ErrorActionPreference = 'Stop'
$sourceRoot = Split-Path $PSScriptRoot
$publishRoot = Join-Path $sourceRoot 'artifacts/StarwardPlus-0.1.0-preview.14'
$publishedDll = Join-Path $publishRoot 'app-0.1.0-preview.14/StarwardPlus.dll'
$reports = @(Get-ChildItem -LiteralPath $publishRoot -Recurse -Filter 'plus-verification.json')
if ($reports.Count -ne 1) { throw '需要唯一的原生验证报告。' }
$report = Get-Content -LiteralPath $reports[0].FullName -Raw | ConvertFrom-Json
if (!$report.Passed -or $report.DllSHA256 -ne (Get-FileHash -LiteralPath $publishedDll -Algorithm SHA256).Hash) {
    throw '原生验证未通过，或当前程序集与已验证版本不一致。'
}
$restartReports = @(Get-Content -LiteralPath (Join-Path $sourceRoot '.build/restart-verification.json') -Raw | ConvertFrom-Json)
if ($restartReports.Count -lt 3 -or @($restartReports | Where-Object { !$_.Passed -or $_.DllSHA256 -ne $report.DllSHA256 }).Count -gt 0) {
    throw '当前程序集必须通过至少三次携带已有游戏和缓存状态的冷启动回归。'
}
$packageRoot = Join-Path $sourceRoot ('artifacts/package-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
$packageApp = Join-Path $packageRoot 'StarwardPlus-0.1.0-preview.14'
New-Item -ItemType Directory -Path $packageApp -Force | Out-Null
foreach ($file in Get-ChildItem -LiteralPath $publishRoot -Recurse -File) {
    $relative = [IO.Path]::GetRelativePath($publishRoot, $file.FullName)
    $segments = $relative.Replace([char]92, [char]47).Split('/')
    if (@($segments | Where-Object { $_ -in @('StarwardPlus.Development','UserData','Cache','Logs','Backups','WebView2') }).Count -gt 0) { continue }
    $destination = Join-Path $packageApp $relative
    New-Item -ItemType Directory -Path (Split-Path $destination) -Force | Out-Null
    Copy-Item -LiteralPath $file.FullName -Destination $destination
}
Copy-Item -LiteralPath (Join-Path $sourceRoot 'PLUS-README.md') -Destination (Join-Path $packageApp '试用说明.md')
Copy-Item -LiteralPath (Join-Path $sourceRoot 'PLUS-VALIDATION.md') -Destination (Join-Path $packageApp '验证记录.md')
Copy-Item -LiteralPath (Join-Path $sourceRoot 'docs/ThirdParty.md') -Destination (Join-Path $packageApp 'ThirdParty.md')
Copy-Item -LiteralPath (Join-Path $sourceRoot 'docs/GAME-FONTS.md') -Destination (Join-Path $packageApp '游戏字体说明.md')
Copy-Item -LiteralPath (Join-Path $sourceRoot '.build/font-research/downloaded-font-metadata.json') -Destination (Join-Path $packageApp 'font-assets.json')
$zip = Join-Path $sourceRoot 'artifacts/StarwardPlus-0.1.0-preview.14-Windows-x64.zip'
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($packageRoot, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    foreach ($entry in $archive.Entries) {
        $segments = $entry.FullName.Replace([char]92,[char]47).Split('/')
        if (@($segments | Where-Object { $_ -in @('StarwardPlus.Development','UserData','Cache','Logs','Backups','WebView2') }).Count -gt 0) { throw "ZIP 包含运行数据：$($entry.FullName)" }
    }
} finally { $archive.Dispose() }
Get-FileHash -LiteralPath $zip -Algorithm SHA256
