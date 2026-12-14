param(
    [Parameter(Mandatory=$true)][string]$SpecPath,
    [Parameter(Mandatory=$true)][string]$OutputPath,
    [switch]$NoClipboard
)
$ErrorActionPreference = 'Stop'
$template = Join-Path $PSScriptRoot '..\assets\fb-complex.bin'
$builder = Join-Path $PSScriptRoot 'clipboard.js'
& node $builder build-block $template $SpecPath $OutputPath
if ($LASTEXITCODE -ne 0) { throw 'AutoShop FB generation failed.' }
if ($NoClipboard) { return }
& (Join-Path $PSScriptRoot 'write-clipboard.ps1') -InputPath $OutputPath
