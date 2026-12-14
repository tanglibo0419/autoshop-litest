param(
    [Parameter(Mandatory=$true)][string]$SpecPath,
    [Parameter(Mandatory=$true)][string]$OutputPath,
    [switch]$NoClipboard
)
$ErrorActionPreference = 'Stop'
$template = Join-Path $PSScriptRoot '..\assets\fc-skillprobe-plus.bin'
$builder = Join-Path $PSScriptRoot 'fc-clipboard.js'
& node $builder build-block $template $SpecPath $OutputPath
if ($LASTEXITCODE -ne 0) { throw 'AutoShop FC generation failed.' }
if ($NoClipboard) { return }
& (Join-Path $PSScriptRoot 'write-clipboard.ps1') -Kind FC -InputPath $OutputPath
