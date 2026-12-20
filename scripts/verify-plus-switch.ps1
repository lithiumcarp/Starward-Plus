param([Parameter(Mandatory)][string]$AppDirectory, [Parameter(Mandatory)][string]$DataRoot)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$fullData=[IO.Path]::GetFullPath($DataRoot)
if(!$fullData.StartsWith((Join-Path $root '.build')+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Only isolated workspace data is allowed'}
$reportPath=Join-Path $fullData 'Cache/plus-switch-verification.json'
if(Test-Path $reportPath){Remove-Item -LiteralPath $reportPath}
$arg='--plus-root64='+[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($fullData))
$exe=Join-Path $AppDirectory 'StarwardPlus.exe'
$p=Start-Process -FilePath $exe -ArgumentList @('--plus-switch-stress',$arg) -WorkingDirectory $AppDirectory -WindowStyle Hidden -PassThru
try{
 for($i=0;$i -lt 240;$i++){
  Start-Sleep -Milliseconds 500
  if(Test-Path $reportPath){
   $report=Get-Content $reportPath -Raw|ConvertFrom-Json
   $report|ConvertTo-Json
   if(!$report.Passed -or $report.Completed -ne 240){throw 'Switch stress failed'}
   return
  }
  if($p.HasExited){Get-Content (Join-Path $fullData 'Cache/plus-switch-progress.txt');throw ('Switch process exited: '+$p.ExitCode)}
 }
 throw 'Switch stress timed out'
}finally{
 $p.Refresh()
 if(!$p.HasExited -and $p.Path -eq $exe){Stop-Process -Id $p.Id; $p.WaitForExit(5000) | Out-Null}
}
