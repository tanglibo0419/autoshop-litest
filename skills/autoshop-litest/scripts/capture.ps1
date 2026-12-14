param(
    [Parameter(Mandatory=$true)][string]$OutputPath,
    [ValidateSet('FB','FC')][string]$Kind = 'FB',
    [ValidateRange(0,3600)][int]$WaitSeconds = 0
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$format = if ($Kind -eq 'FC') { 'H530 FC ST Clip Format' } else { 'H530 FB ST Clip Format' }
$deadline = [DateTime]::UtcNow.AddSeconds($WaitSeconds)
do {
    $data = [System.Windows.Forms.Clipboard]::GetDataObject()
    if ($null -ne $data -and $data.GetDataPresent($format, $false)) { break }
    if ([DateTime]::UtcNow -ge $deadline) { break }
    Start-Sleep -Milliseconds 500
} while ($true)
if ($null -eq $data -or -not $data.GetDataPresent($format, $false)) {
    throw "The clipboard does not contain $format. Copy the whole $Kind node in AutoShop, not only its source text."
}
$stream = $data.GetData($format, $false)
if ($stream -isnot [System.IO.MemoryStream]) { throw 'Unexpected clipboard data type.' }
$resolved = [IO.Path]::GetFullPath($OutputPath)
$parent = [IO.Path]::GetDirectoryName($resolved)
if (-not [IO.Directory]::Exists($parent)) { [IO.Directory]::CreateDirectory($parent) | Out-Null }
$outputFile = [IO.File]::Open($resolved, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
try { $stream.WriteTo($outputFile) }
finally { $outputFile.Dispose() }
Get-Item -LiteralPath $resolved | Select-Object FullName,Length
