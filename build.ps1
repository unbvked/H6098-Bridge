# Builds out\H6098Bridge.exe, a console build for the tests, and with -Zip a release zip in dist.
param([switch]$Zip,[string]$Version='1.0.0')
$ErrorActionPreference='Stop'
$fw="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319";$md="$env:WINDIR\System32\WinMetadata"
$out=Join-Path $PSScriptRoot 'out';$null=New-Item -ItemType Directory -Force "$out\test"
$refs='System.Runtime.dll','System.Runtime.InteropServices.WindowsRuntime.dll','System.Drawing.dll','System.Windows.Forms.dll'|ForEach-Object{"/r:$fw\$_"}
$refs+='Windows.Foundation.winmd','Windows.Devices.winmd','Windows.Storage.winmd'|ForEach-Object{"/r:$md\$_"}
$src=Get-ChildItem (Join-Path $PSScriptRoot 'src\*.cs')|ForEach-Object FullName
foreach($b in @('winexe','H6098Bridge.exe'),@('exe','test\H6098Test.exe')){
 & "$fw\csc.exe" /nologo /optimize /platform:x64 "/target:$($b[0])" "/out:$out\$($b[1])" $refs $src
 if($LASTEXITCODE){throw "Build failed: $($b[1])"}
 "Built out\$($b[1])"
}
if($Zip){
 $dist=Join-Path $PSScriptRoot 'dist';$null=New-Item -ItemType Directory -Force $dist
 $files="$out\H6098Bridge.exe",'README.md','LICENSE','THIRD-PARTY-NOTICES.md','docs','signalrgb'|ForEach-Object{if(Split-Path $_ -IsAbsolute){$_}else{Join-Path $PSScriptRoot $_}}
 Compress-Archive -Path $files -DestinationPath "$dist\H6098Bridge-v$Version.zip" -Force
 "Packed dist\H6098Bridge-v$Version.zip"
}
