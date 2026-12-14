param(
    [Parameter(Mandatory=$true)][string]$InputPath,
    [ValidateSet('FB','FC')][string]$Kind = 'FB',
    [switch]$ValidateOnly
)
$ErrorActionPreference = 'Stop'
$format = if ($Kind -eq 'FC') { 'H530 FC ST Clip Format' } else { 'H530 FB ST Clip Format' }
$bytes = [IO.File]::ReadAllBytes([IO.Path]::GetFullPath($InputPath))
if ($bytes.Length -ne 8192 -or $bytes[0] -ne 0xFF -or $bytes[1] -ne 0xFE -or $bytes[2] -ne 0xFF) {
    throw 'Not a supported H530 ST payload.'
}
$tool = if ($Kind -eq 'FC') { 'fc-clipboard.js' } else { 'clipboard.js' }
$script = Join-Path $PSScriptRoot $tool
$report = & node $script inspect ([IO.Path]::GetFullPath($InputPath))
if ($LASTEXITCODE -ne 0) { throw "Not a valid $Kind clipboard payload." }
$info = ($report -join [Environment]::NewLine) | ConvertFrom-Json
$sha = [Security.Cryptography.SHA256]::Create()
try { $hash = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '') }
finally { $sha.Dispose() }
if ($info.format -ne $format -or $hash -ne $info.sha256) { throw 'Payload changed or wrong clipboard format.' }
if ($ValidateOnly) { return "$format validated, clipboard unchanged." }
Add-Type -AssemblyName System.Windows.Forms
$stream = [IO.MemoryStream]::new($bytes,0,$bytes.Length,$false,$true)
$data = [System.Windows.Forms.DataObject]::new()
$data.SetData($format,$false,$stream)
[System.Windows.Forms.Clipboard]::SetDataObject($data,$true,3,100)
$check = [System.Windows.Forms.Clipboard]::GetDataObject().GetData($format,$false)
if ($check -isnot [IO.MemoryStream]) { throw 'Clipboard round-trip returned the wrong data type.' }
$readback = $check.ToArray()
if (-not [System.Collections.StructuralComparisons]::StructuralEqualityComparer.Equals($readback,$bytes)) {
    throw 'Clipboard round-trip changed the payload.'
}
"$format payload written to clipboard."
