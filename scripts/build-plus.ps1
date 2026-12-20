param([switch]$TrialTrim, [switch]$TrialOptimizer, [switch]$NoRestore, [string]$OutputRoot, [ValidateSet("Debug","Release")][string]$Configuration = "Release")
$ErrorActionPreference = 'Stop'
$sourceRoot = Split-Path $PSScriptRoot
$plusVersion = [regex]::Match((Get-Content (Join-Path $sourceRoot 'src/Starward/PlusIdentity.cs') -Raw), 'const string Version = "([^"]+)"').Groups[1].Value
if (!$plusVersion) { throw '无法读取 Plus 版本。' }
$dotnet = if ($env:DOTNET_ROOT -and (Test-Path (Join-Path $env:DOTNET_ROOT 'dotnet.exe'))) {
    Join-Path $env:DOTNET_ROOT 'dotnet.exe'
} else {
    (Get-Command dotnet.exe -ErrorAction Stop).Source
}
$env:DOTNET_CLI_HOME = Join-Path $sourceRoot '.build/cli'
if (!$env:NUGET_PACKAGES) { $env:NUGET_PACKAGES = Join-Path $env:USERPROFILE '.nuget/packages' }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_CLI_USE_MSBUILD_SERVER = '0'
$env:MSBUILDDISABLENODEREUSE = '1'
$outputRoot = if ($OutputRoot) { [IO.Path]::GetFullPath($OutputRoot) } else { Join-Path $sourceRoot "artifacts/StarwardPlus-$plusVersion" }
$appOutput = Join-Path $outputRoot "app-$plusVersion"
New-Item -ItemType Directory -Path (Join-Path $sourceRoot '.build') -Force | Out-Null
$arguments = @('publish','src/Starward/Starward.csproj','-c',$Configuration,'-r','win-x64','-p:Platform=x64',"-p:Version=$plusVersion",'-p:CsWinRTAotOptimizerEnabled=false','-p:PublishReadyToRun=false','-p:PublishTrimmed=false','-p:EnableTrimAnalyzer=false','-o',$appOutput,'--nologo','-v:minimal')
$winmd = Join-Path $env:NUGET_PACKAGES 'microsoft.windows.sdk.net.ref/10.0.26100.87/winmd'
if (Test-Path -LiteralPath $winmd) { $arguments += "-p:CsWinRTWindowsMetadata=$winmd" }
if ($TrialTrim -or $TrialOptimizer) {
    if (!$outputRoot.StartsWith((Join-Path $sourceRoot '.build')+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) { throw '裁剪实验只能在独立的 .build 目录进行。' }
    $arguments = @($arguments | Where-Object { $_ -notmatch '^-p:(CsWinRTAotOptimizerEnabled|PublishTrimmed|EnableTrimAnalyzer)=' })
    $arguments += @('-p:CsWinRTAotOptimizerEnabled=true', '-p:TrimMode=partial', '-p:TrimmerSingleWarn=false',
        ('-p:PublishTrimmed='+$TrialTrim.IsPresent.ToString().ToLowerInvariant()),'-p:EnableTrimAnalyzer=true')
}
# The SDK's default intermediate dependency manifest can survive a change
# in trim mode. Never reuse it across a trial and the normal build.
$arguments += "-p:PublishDepsFilePath=$appOutput\StarwardPlus.deps.json"
if ($NoRestore) { $arguments += '--no-restore' }
Push-Location $sourceRoot
try {
    & $dotnet @arguments *> '.build/build-plus.log'
    $result = $LASTEXITCODE
    Get-Content '.build/build-plus.log' -Tail 8
    if ($result -ne 0) { throw "构建失败：$sourceRoot/.build/build-plus.log" }
    Set-Content (Join-Path $outputRoot 'version.ini') "version=$plusVersion"
    Copy-Item (Join-Path $sourceRoot 'LICENSE') (Join-Path $outputRoot 'LICENSE-Starward.txt')
    $noticeRoot = Join-Path $appOutput 'Licenses'
    New-Item -ItemType Directory -Force $noticeRoot | Out-Null
    Copy-Item (Join-Path $sourceRoot 'LICENSE') (Join-Path $noticeRoot 'LICENSE-Starward.txt')
    Copy-Item (Join-Path $sourceRoot 'docs/ThirdParty.md') $noticeRoot
    Copy-Item (Join-Path $sourceRoot 'docs/GAME-FONTS.md') $noticeRoot

    $dependencies = Get-Content (Join-Path $appOutput 'StarwardPlus.deps.json') -Raw | ConvertFrom-Json -AsHashtable
    if (!$TrialTrim -and !(Select-String -Quiet -LiteralPath "$appOutput/StarwardPlus.deps.json" -SimpleMatch 'System.Runtime.CompilerServices.Unsafe.dll')) {
        throw '未裁剪包的依赖清单不完整，请使用新的构建输出目录。'
    }
    $packagePaths = foreach ($library in $dependencies.libraries.GetEnumerator()) {
        if ($library.Value.path) { $library.Value.path }
        elseif ($library.Key.StartsWith('runtimepack.')) { $library.Key.Substring(12).ToLowerInvariant() }
    }
    $packagePaths += 'microsoft.windowsdesktop.app.runtime.win-x64/11.0.0'
    $inventory = foreach ($packagePath in $packagePaths | Sort-Object -Unique) {
        $packageRoot = Join-Path $env:NUGET_PACKAGES $packagePath
        if (!(Test-Path -LiteralPath $packageRoot -PathType Container)) { continue }
        $noticeFiles = @(Get-ChildItem -LiteralPath $packageRoot -File -Recurse | Where-Object {
            $_.Name -match '^(licen[cs]e|notice|copying|copyright|third[-_. ]?party[-_. ]?notices?)([._-].*)?$'
        })
        foreach ($notice in $noticeFiles) {
            $destination = Join-Path (Join-Path $noticeRoot $packagePath) ([IO.Path]::GetRelativePath($packageRoot, $notice.FullName))
            New-Item -ItemType Directory -Force (Split-Path $destination) | Out-Null
            Copy-Item -LiteralPath $notice.FullName -Destination $destination
        }
        $nuspec = Get-ChildItem -LiteralPath $packageRoot -Filter '*.nuspec' -File | Select-Object -First 1
        if ($nuspec) {
            $metadata = ([xml](Get-Content -LiteralPath $nuspec.FullName -Raw)).package.metadata
            $license = if ($metadata.license -is [System.Xml.XmlElement]) { $metadata.license.InnerText } else { $metadata.license }
            "$packagePath | $license | $($metadata.copyright) | $($metadata.repository.url) | $($metadata.licenseUrl)"
        }
    }
    @('Package | Declared license | Copyright | Repository | License URL', $inventory) | Set-Content (Join-Path $noticeRoot 'Package-licenses.txt')
    $innoLicense = Join-Path $sourceRoot '.build/tools/inno7/license.txt'
    if (Test-Path -LiteralPath $innoLicense) { Copy-Item -LiteralPath $innoLicense -Destination (Join-Path $noticeRoot 'Inno-Setup-LICENSE.txt') }
    Write-Output $appOutput
} finally { Pop-Location }
