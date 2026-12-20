param([string]$Compiler = (Join-Path (Split-Path $PSScriptRoot) '.build/tools/inno7/ISCC.exe'), [switch]$TestBuild, [switch]$EngineOnly)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$identity = Get-Content (Join-Path $root 'src/Starward/PlusIdentity.cs') -Raw
$version = [regex]::Match($identity, 'const string Version = "([^"]+)"').Groups[1].Value
if (!$version) { throw '无法读取 Plus 版本。' }
$payload = Join-Path $root "artifacts/StarwardPlus-Installer-$version/app-$version"
$dll = Join-Path $payload 'StarwardPlus.dll'
if (!(Test-Path $dll)) { throw '请先构建安装器版程序。' }
$entry = Join-Path $root '.build/plus-entry'
$catalog = Join-Path $entry 'manifests'
New-Item -ItemType Directory -Force $catalog | Out-Null
$compile = @('/nologo','/target:winexe','/optimize+',"/out:$entry\StarwardPlus.Launch.exe","/win32icon:$root\src\logo.ico",'/reference:Microsoft.CSharp.dll','/reference:System.Windows.Forms.dll')
if ($TestBuild) { $compile += '/define:TEST' }
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" @compile (Join-Path $root 'installer/Entry.cs')
if ($LASTEXITCODE) { throw '固定入口构建失败' }
foreach ($release in Get-ChildItem "$root/artifacts" -Directory -Filter 'StarwardPlus-Installer-*') {
    $v = $release.Name.Substring('StarwardPlus-Installer-'.Length)
    if ($v -notmatch '^\d+\.\d+\.\d+(-preview\.\d+)?$') {continue}
    $dir = Join-Path $release.FullName "app-$v"
    $manifest = Join-Path $catalog "$v.sha256"
    if (!(Test-Path "$dir/StarwardPlus.dll")) {continue}
    $files = Get-ChildItem -LiteralPath $dir -Recurse -File | Where-Object {
        $_.Extension -ne '.pdb' -and $_.FullName.Substring($dir.Length+1) -notmatch '^(StarwardPlus\.Development|UserData|Cache|Logs|Backups|WebView2|StarwardPlus\.storage)(\\|$)'
    }
    if ($v -ne $version -and (Test-Path $manifest) -and !($files | Where-Object LastWriteTime -gt (Get-Item $manifest).LastWriteTime)) {continue}
    $lines = foreach ($file in $files) { (Get-FileHash -LiteralPath $file.FullName).Hash + '  ' + $file.FullName.Substring($dir.Length+1) }
    [IO.File]::WriteAllLines($manifest,[string[]]$lines,[Text.UTF8Encoding]::new($false))
}
if (!$TestBuild) {
    $proof = Get-Content (Join-Path $root '.build/installer-validation.json') -Raw | ConvertFrom-Json
    if ($proof.EntrySHA256 -ne (Get-FileHash "$root/installer/Entry.cs").Hash -or !$proof.Passed -or $proof.PayloadSHA256 -ne (Get-FileHash $dll).Hash -or
        $proof.ScriptSHA256 -ne (Get-FileHash (Join-Path $root 'installer/StarwardPlus.iss')).Hash -or
        $proof.BridgeSHA256 -ne (Get-FileHash (Join-Path $root 'installer/EngineBridge.iss')).Hash) {
        throw '当前程序尚未通过安装、升级和数据保留验证。'
    }
}
$output = Join-Path $root '.build/installer-engine'
New-Item -ItemType Directory -Force $output | Out-Null
$args = @('/Qp',"/DAppVersion=$version","/DPayloadDir=$payload","/DOutputFolder=$output")
$baseVersion = $version.Split('-')[0]
$preview = [regex]::Match($version, '-preview\.(\d+)')
$revision = if ($preview.Success) { $preview.Groups[1].Value } else { '0' }
$args += "/DFileVersion=$baseVersion.$revision"
if ($TestBuild) { $args += '/DTestBuild' }
& $Compiler @args (Join-Path $root 'installer/StarwardPlus.iss')
if ($LASTEXITCODE -ne 0) { throw '安装器编译失败。' }
$suffix = if ($TestBuild) { '-Test' } else { '' }
$engine = Join-Path $output "StarwardPlus-$version-Setup$suffix.exe"
if ($EngineOnly) { Get-Item -LiteralPath $engine | Select-Object FullName,Length; return }
$dotnet = if ($env:DOTNET_ROOT -and (Test-Path (Join-Path $env:DOTNET_ROOT 'dotnet.exe'))) {
    Join-Path $env:DOTNET_ROOT 'dotnet.exe'
} else {
    (Get-Command dotnet.exe -ErrorAction Stop).Source
}
$env:DOTNET_CLI_HOME = Join-Path $root '.build/cli'
$env:NUGET_PACKAGES = Join-Path $root '.build/installer-packages'
$env:DOTNET_CLI_USE_MSBUILD_SERVER = '0'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$frontend = Join-Path $root ".build/installer-frontend-$version$suffix"
$publishArguments = @('publish',(Join-Path $root 'installer/Frontend/StarwardPlus.Installer.csproj'),'-c','Release','-o',$frontend,
    '-p:NuGetAudit=false',"-p:Version=$version","-p:BackendPath=$engine",("-p:BackendSHA256="+(Get-FileHash -LiteralPath $engine).Hash),('-p:InstallerTest='+$TestBuild.ToString().ToLowerInvariant()),'--nologo','-v:minimal')
& $dotnet @publishArguments *> (Join-Path $root '.build/installer-frontend-build.log')
Get-Content -LiteralPath (Join-Path $root '.build/installer-frontend-build.log') -Tail 8
if ($LASTEXITCODE -ne 0) { throw '安装界面编译失败。' }
$distribution = Join-Path $root 'artifacts/installers'
New-Item -ItemType Directory -Force $distribution | Out-Null
$destination = Join-Path $distribution "StarwardPlus-$version-Setup$suffix.exe"
Copy-Item -LiteralPath (Join-Path $frontend 'StarwardPlus.Setup.exe') -Destination $destination
if (!$TestBuild) {
    $hash = (Get-FileHash -LiteralPath $destination).Hash
    [IO.File]::WriteAllText($destination + '.sha256', "$hash  $([IO.Path]::GetFileName($destination))`n")
}
Get-Item -LiteralPath $destination | Select-Object FullName,Length
