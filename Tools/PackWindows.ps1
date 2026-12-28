#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Release,
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]{0,50}$')][string]$Version,
    [switch]$RequireSigned
)
$ErrorActionPreference='Stop'
$source=(Resolve-Path -LiteralPath $Release).Path
if (!(Test-Path -LiteralPath "$source/YooAssetGodot.exe")) { throw 'Use the release folder printed by Verify.ps1.' }
$output=Join-Path $PSScriptRoot "../artifacts/Yooasset-Godot-$Version"
$null=New-Item -ItemType Directory -Path $output
$bin=Join-Path $output 'win64'
Copy-Item -LiteralPath $source -Destination $bin -Recurse
Copy-Item -LiteralPath "$PSScriptRoot/../Notices" -Destination $bin -Recurse
'完整解压后运行 YooAssetGodot.exe，通过 Load asset / Release / Clear unused 管理资源。按 F3 检查当前引用。此为 Windows x64 离线验证包。' | Set-Content "$bin/README.txt" -Encoding utf8
& "$PSScriptRoot/CheckWindows.ps1" -Client $bin -Name YooAssetGodot -Report "$output/windows-checks.json" -RequireSigned:$RequireSigned
$zip=Join-Path $output "Yooasset-Godot-$Version-Windows-x64.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($bin,$zip,[IO.Compression.CompressionLevel]::Optimal,$true)
$archive=[IO.Compression.ZipFile]::OpenRead($zip)
try {
    foreach($entry in $archive.Entries) {
        if ($entry.Name.Length -eq 0) {continue}
        $stream=$entry.Open()
        try {
            if ((Get-FileHash -InputStream $stream).Hash -ne (Get-FileHash -LiteralPath (Join-Path $output $entry.FullName)).Hash) {
                throw "Archive mismatch: $($entry.FullName)"
            }
        } finally { $stream.Dispose() }
    }
} finally { $archive.Dispose() }
"$((Get-FileHash -LiteralPath $zip).Hash)  $(Split-Path -Leaf $zip)" | Set-Content "$zip.sha256" -Encoding ascii
Write-Output "YOO_PACKAGE_PASS $zip"
