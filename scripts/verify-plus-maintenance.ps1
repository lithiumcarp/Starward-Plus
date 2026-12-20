# Test a normal first launch with disposable program files and data. No registration.
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$version=[regex]::Match((Get-Content "$root/src/Starward/PlusIdentity.cs" -Raw),'const string Version = "([^"]+)"').Groups[1].Value
$workspace=Join-Path $root ('.build/maintenance-'+[guid]::NewGuid().ToString('N'))
$program=Join-Path $workspace '程序 123'
$data=Join-Path $workspace '隔离数据'
$catalog=Join-Path $program 'manifests'
$backups=Join-Path $data 'Backups'
$entry=Join-Path $program 'StarwardPlus.Launch.exe'
$app=Join-Path $program "app-$version"
$exe=Join-Path $app 'StarwardPlus.exe'
$id=[guid]::NewGuid().ToString('N')+[guid]::NewGuid().ToString('N')
$checks=[Collections.Generic.List[string]]::new()
function Confirm-Maintenance([bool]$ok,[string]$message) {
    if (!$ok) {throw $message}
    $checks.Add($message)
    Write-Output "PASS $message"
}
New-Item -ItemType Directory -Path $catalog,$backups -Force | Out-Null
Copy-Item -LiteralPath "$root/.build/plus-entry/StarwardPlus.Launch.exe" -Destination $entry
foreach($v in @('1.2.0','1.2.2',$version)) {
    $source="$root/artifacts/StarwardPlus-Installer-$v/app-$v"
    $dest=Join-Path $program "app-$v"
    foreach($line in [IO.File]::ReadAllLines("$root/.build/plus-entry/manifests/$v.sha256")){
        $relative = $line.Substring(66)
        $target = [IO.Path]::GetFullPath((Join-Path $dest $relative))
        if (!$target.StartsWith($dest+'\',[StringComparison]::OrdinalIgnoreCase)) {throw 'Invalid fixture path'}
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
        [IO.File]::Copy((Join-Path $source $relative),$target)
    }
    Copy-Item -LiteralPath "$root/installer/Installed.marker" -Destination "$dest/StarwardPlus.installed"
    Copy-Item -LiteralPath "$root/.build/plus-entry/manifests/$v.sha256" -Destination $catalog
}
[IO.File]::WriteAllLines("$program/StarwardPlus.storage",@('StarwardPlus.Storage.v1',$data,$id))
[IO.File]::WriteAllText("$data/.starward-plus-data",$id)
[IO.File]::WriteAllLines("$program/StarwardPlus.current",@($version,'1.2.2','BeforeInstall-20261207-123456-000'))
$cache=New-Item -ItemType Directory -Force "$data/Cache/cache"
$expired=Join-Path $cache.FullName ('F'*48)
[IO.File]::WriteAllText($expired,'image')
[IO.File]::SetLastWriteTimeUtc($expired,[datetime]::UtcNow.AddDays(-60))
[IO.File]::SetLastAccessTimeUtc($expired,[datetime]::UtcNow.AddDays(-60))
[IO.File]::WriteAllText("$cache/download.tmp",'keep')
[IO.File]::WriteAllText("$backups/Manual.7z",'keep')
foreach($i in 1..7) {
    $dir=New-Item -ItemType Directory "$backups/BeforeInstall-2026120$i-123456-000"
    foreach($db in @('GameFile.db','StarwardDatabase.db')) {
        Copy-Item -LiteralPath "$root/.build/122-native/UserData/$db" -Destination $dir.FullName
    }
    [IO.File]::WriteAllText("$dir/config.ini", [string][Math]::Min(6,$i))
    if($i -in 1,7) { [IO.File]::WriteAllText("$dir/.plus-pending",$version) }
    else {
        $lines=foreach($file in Get-ChildItem $dir -File | Sort-Object Name -CaseSensitive -Culture 'en-US') { $file.Name+':'+(Get-FileHash $file.FullName).Hash }
        [Array]::Sort($lines,[StringComparer]::Ordinal)
        [IO.File]::WriteAllText("$dir/.plus-confirmed",($lines -join "`n")+"`n")
    }
}
$held=[IO.File]::Open("$program/app-1.2.0/StarwardPlus.dll",'Open','Read','None')
try {
    $child=Start-Process -FilePath $entry -WindowStyle Hidden -WorkingDirectory $program -PassThru
    Start-Sleep -Seconds 6
    Confirm-Maintenance (Test-Path "$program/app-1.2.2/StarwardPlus.exe") 'Rollback files retained before health confirmation'
    for ($i=0;$i -lt 75 -and (Test-Path "$program/app-1.2.2");$i++) {Start-Sleep -Seconds 1}
    Start-Sleep -Seconds 2
    for ($i=0;$i -lt 35 -and @(Get-ChildItem -LiteralPath $backups -Recurse -Filter 'Snapshot.zip').Count -lt 2;$i++) {Start-Sleep -Seconds 1}
    Confirm-Maintenance (Test-Path "$app/Plus.ready") 'Fixed launcher opened and confirmed a healthy install'
    Confirm-Maintenance (!(Test-Path "$program/app-1.2.2")) 'Verified old payload removed'
    Confirm-Maintenance (Test-Path "$program/app-1.2.0/StarwardPlus.exe") 'Locked release retained'
    Confirm-Maintenance ((Test-Path "$cache/download.tmp") -and !(Test-Path $expired)) 'Temporary download retained and stale image removed'
    Confirm-Maintenance ((Get-ChildItem -LiteralPath $backups -Recurse -Force -Filter '.plus-confirmed').Count -eq 3) 'Three distinct confirmed backups retained'
    Confirm-Maintenance ((Test-Path "$backups/Manual.7z") -and (Test-Path "$backups/BeforeInstall-20261201-123456-000/.plus-pending")) 'User and failed backups retained'
    Confirm-Maintenance ((Get-FileHash "$app/StarwardPlus.dll").Hash -eq (Get-FileHash "$root/artifacts/StarwardPlus-Installer-$version/app-$version/StarwardPlus.dll").Hash) 'Current release untouched'
    $zips=@(Get-ChildItem -LiteralPath $backups -Recurse -Filter 'Snapshot.zip')
    Confirm-Maintenance ($zips.Count -eq 2 -and (Test-Path "$backups/BeforeInstall-20261207-123456-000/StarwardDatabase.db")) 'Two older checked snapshots packed, newest preserved'
    foreach ($zip in $zips) {
        $archive=[IO.Compression.ZipFile]::OpenRead($zip.FullName)
        try {
            foreach ($db in @('StarwardDatabase.db','GameFile.db')) {
                $inputStream=$archive.GetEntry($db).Open()
                try { $hash=(Get-FileHash -InputStream $inputStream).Hash } finally { $inputStream.Dispose() }
                Confirm-Maintenance ($hash -eq (Get-FileHash "$root/.build/122-native/UserData/$db").Hash) "Restored $db bytes verified"
            }
        } finally { $archive.Dispose() }
    }
    @{Passed=$true;Workspace=$workspace;Checks=$checks;DllSHA256=(Get-FileHash "$app/StarwardPlus.dll").Hash} | ConvertTo-Json | Set-Content "$root/.build/maintenance-verification.json"
} finally {
    $held.Dispose()
    foreach($p in Get-Process StarwardPlus -ErrorAction SilentlyContinue) {
        if ($p.Path -eq $exe -and $exe.StartsWith($workspace+'\',[StringComparison]::OrdinalIgnoreCase)) {Stop-Process -Id $p.Id}
    }
}
