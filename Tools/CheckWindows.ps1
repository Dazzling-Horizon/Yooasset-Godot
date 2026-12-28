#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Client,
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z][A-Za-z0-9_]*$')][string]$Name,
    [Parameter(Mandatory)][string]$Report,
    [version]$MinimumRuntime='10.0.16',
    [switch]$RequireSigned
)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $Client).Path
$files=@(Get-ChildItem -LiteralPath $root -Force -File -Recurse)
$issues=[Collections.Generic.List[string]]::new()
$exe=Join-Path $root "$Name.exe"
$forbidden=@($files|Where-Object {
    $_.Extension -in '.pdb','.pem','.key','.pfx','.p12','.jks','.keystore','.cs','.user','.tmp','.log' -or
    $_.Name -in 'export_credentials.cfg','binding.json','.env','private.json' })
foreach($file in $forbidden){ $issues.Add("Excluded file: $([IO.Path]::GetRelativePath($root,$file.FullName))") }
if(!(Test-Path -LiteralPath "$root/$Name.pck" -PathType Leaf)){ $issues.Add("Missing $Name.pck") }
$signature='Missing'
if(Test-Path -LiteralPath $exe -PathType Leaf){
    $signature=(Get-AuthenticodeSignature -LiteralPath $exe).Status.ToString()
    if ($RequireSigned -and $signature -ne 'Valid') { $issues.Add("Windows signature: $signature") }
}else{ $issues.Add("Missing $Name.exe") }
$runtime=$null
$configs=@($files|Where-Object Name -eq "$Name.runtimeconfig.json")
if ($configs.Count -ne 1){$issues.Add("Expected one $Name.runtimeconfig.json")}
else {
    $folder=$configs[0].DirectoryName
    $config=(Get-Content -LiteralPath $configs[0].FullName -Raw | ConvertFrom-Json).runtimeOptions
    $runtime=($config.includedFrameworks | Where-Object name -eq 'Microsoft.NETCore.App').version
    if ($config.tfm -ne 'net10.0' -or !$runtime -or ([version]$runtime).Major -ne 10 -or ([version]$runtime) -lt $MinimumRuntime) {
        $issues.Add("Unsupported runtime: $($config.tfm) $runtime. Require .NET 10 >= $MinimumRuntime")
    }
    foreach($file in 'coreclr.dll','hostfxr.dll','System.Private.CoreLib.dll',"$Name.dll","$Name.deps.json"){
        if(!(Test-Path -LiteralPath (Join-Path $folder $file) -PathType Leaf)) { $issues.Add("Missing $file") }
    }
    if ($runtime) {
        $depsPath=Join-Path $folder "$Name.deps.json"
        if (Test-Path -LiteralPath $depsPath) {
            $libraries=(Get-Content -LiteralPath $depsPath -Raw|ConvertFrom-Json -AsHashtable).libraries
            if ($libraries.Keys -notcontains "runtimepack.Microsoft.NETCore.App.Runtime.win-x64/$runtime") {
                $issues.Add("Dependency manifest does not match win-x64 runtime $runtime")
            }
        }
    }
}
$result=[ordered]@{
    app=$Name; platform='Windows-x64'; utc=[DateTime]::UtcNow.ToString('o')
    files=$files.Count; bytes=($files|Measure-Object Length -Sum).Sum
    runtime=$runtime; minimumRuntime=$MinimumRuntime.ToString()
    signature=$signature; signedRequired=$RequireSigned.IsPresent
    packageChecksPassed=($issues.Count -eq 0); errors=$issues.ToArray()
}
$result | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $Report -Encoding utf8
if($issues.Count){ throw ($issues -join [Environment]::NewLine) }
Write-Output "WINDOWS_PAYLOAD_PASS app=$Name runtime=$runtime signature=$signature files=$($files.Count)"
