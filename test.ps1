# Runs all tests with a simulated light. Nothing is sent to real lights.
$ErrorActionPreference='Stop'
$exe=Join-Path $PSScriptRoot 'out\test\H6098Test.exe'
if(!(Test-Path $exe)){throw 'Run build.ps1 first.'}
# Two groups side by side, each in its own folder because the tests write settings files.
# The capture tests stay in one group: Windows allows only a few screen captures at once.
$jobs=foreach($g in @('a','selftest','richtest','traytest','fasttest'),@('b','filmtest','livetest')){
 $dir=Join-Path $PSScriptRoot "out\test\$($g[0])";$null=New-Item -ItemType Directory -Force $dir;Copy-Item $exe $dir -Force
 Start-Job -ArgumentList $dir,$g[1..9] -ScriptBlock{
  param($dir,$tests)
  Set-Location $dir
  foreach($t in $tests){
   $log=& .\H6098Test.exe $t "$dir\$t.png";$code=$LASTEXITCODE
   [pscustomobject]@{Test=$t;Passed=$code -eq 0;Detail=if($code){$log -match 'FAILED' -join ' '}else{''}}
  }
 }
}
$null=$jobs|Wait-Job -Timeout 240
$done=@($jobs|Receive-Job);$jobs|Remove-Job -Force
$done|Format-Table Test,Passed,Detail -AutoSize
if($done.Count -ne 6 -or $done.Passed -contains $false){Write-Host 'Some tests failed or did not finish.';exit 1}
'All tests passed.'
