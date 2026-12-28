[CmdletBinding()]
param([Parameter(Mandatory)][string]$Godot)
$ErrorActionPreference='Stop'
$gd=(Resolve-Path -LiteralPath $Godot).Path
$vlab=Join-Path ([IO.Path]::GetTempPath()) ("Yoo-test-"+[Guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $vlab
Push-Location -LiteralPath (Split-Path $PSScriptRoot -Parent)
try {
dotnet run --project Tests
if ($LASTEXITCODE) { throw 'Update tests failed' }
dotnet build YooAssetGodot.sln
if ($LASTEXITCODE) { throw 'Build failed' }
$import=& $gd --headless --path . --import 2>&1
if ($LASTEXITCODE -or $import -match '^ERROR:') { throw "Import failed $import" }
$smoke=& $gd --headless --path . --quit-after 600 -- --smoke-test 2>&1
if ($LASTEXITCODE -or !($smoke -match 'YOOASSET_GODOT_PASS') -or $smoke -match '^ERROR:|^WARNING:') { throw "Smoke failed $smoke" }
$smoke
$log=& $gd --headless --path . res://addons/yooasset_editor/Build.tscn --quit-after 600 2>&1; $log | Select-Object -Last 24; if(!($log -match 'YOO_BUILD_PASS')){throw 'build PCK failed'}
dotnet run --project Tools/YooPack -- keygen "$vlab/secret.pem" "$vlab/pub.pem"
if($LASTEXITCODE){throw 'Failed to prepare an ephemeral test key'}
dotnet run --project Tools/YooPack --no-restore -- publish DemoContent Windows-x64 1 artifacts/Packs/DemoContent/Windows-x64/1 "$vlab/game-feed" "$vlab/secret.pem";if($LASTEXITCODE){throw 'pack failure'}
$bin=New-Item -ItemType Directory -Path "$vlab/release" -Force; $export=& $gd --headless --path . --export-release "Windows Desktop" "$bin/YooAssetGodot.exe" 2>&1; $export | Set-Content "$vlab/export.log"; $export | Select-String '^ERROR:|^WARNING:|savepack .*Demo/Content' | Select-Object -First 6; if($LASTEXITCODE -or $export -match '^ERROR:|^WARNING:'){throw 'export error'}; Get-ChildItem $bin -Name;
$bin="$vlab/release"
$null=New-Item -ItemType Directory -Path "$vlab/symbols"
foreach ($symbol in Get-ChildItem -LiteralPath $bin -Recurse -File -Filter '*.pdb') {
    Move-Item -LiteralPath $symbol.FullName -Destination "$vlab/symbols"
}
& "$PSScriptRoot/CheckWindows.ps1" -Client $bin -Name YooAssetGodot -Report "$vlab/windows-checks.json"
$cache=Join-Path $vlab ("cache-"+[Guid]::NewGuid().ToString("N"))
$listener=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0); $listener.Start(); $port=$listener.LocalEndpoint.Port; $listener.Stop()
function Test-YooRelease([string]$mode,[string]$expect) {
  $params=@('--headless','--quit-after','1800','--','--release-test',"--url=http://127.0.0.1:$port/","--public=`"$vlab/pub.pem`"","--cache=`"$cache`"")
  $proc=Start-Process -FilePath "$bin/YooAssetGodot.exe" -WorkingDirectory $bin -ArgumentList $params -WindowStyle Hidden -PassThru -RedirectStandardOutput "$vlab/$mode.out" -RedirectStandardError "$vlab/$mode.err"
  if(!$proc.WaitForExit(30000)){throw "Client timeout"}
  $log=Get-Content -LiteralPath "$vlab/$mode.out","$vlab/$mode.err" -Raw | Out-String; $log.Trim()
  if($proc.ExitCode -ne 0 -or $log -notmatch $expect -or $log -match 'ERROR:|WARNING:'){throw "$mode failed"}
}
$http=Start-Process -FilePath (Get-Command python.exe).Source -WorkingDirectory "$vlab/game-feed" -ArgumentList @('-m','http.server',"$port",'--bind','127.0.0.1') -WindowStyle Hidden -PassThru -RedirectStandardError "$vlab/server.log"
try{
    Start-Sleep -Milliseconds 500
    Test-YooRelease stage YOO_STAGE_PASS
    Test-YooRelease enable YOO_DLC_PASS
}finally{if(!$http.HasExited){$http.Kill()}}
Test-YooRelease offline YOO_PACK_PASS
Get-Content "$vlab/server.log" | Select-Object -Last 6
Write-Output "YOO_RELEASE_PASS $vlab/release"
}finally{
    Pop-Location
    $key=Join-Path $vlab 'secret.pem'
    if(Test-Path -LiteralPath $key){Remove-Item -LiteralPath $key}
}
