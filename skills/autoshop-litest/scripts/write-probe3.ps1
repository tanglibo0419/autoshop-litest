param([Parameter(Mandatory=$true)][string]$TemplatePath)
# Experimental writer for one exact held-out source: ProbeValue := 3;
# It cannot create arbitrary FBs and must only be pasted into a test project.
Add-Type -AssemblyName System.Windows.Forms
$bytes = [IO.File]::ReadAllBytes([IO.Path]::GetFullPath($TemplatePath))
$hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
if ($hash -ne '09887BCCBB95266D849F9C579BF0967B00C112FA65B5469360B54ED45F78A17B') {
    throw 'Template does not match the captured ProbeValue := 1; sample.'
}
if ($bytes.Length -ne 8192 -or [BitConverter]::ToUInt32($bytes,504) -ne 16 -or $bytes[522] -ne 0xAE) {
    throw 'Unexpected template layout.'
}
$bytes[522] = 0xAC
$stream = [IO.MemoryStream]::new($bytes,0,$bytes.Length,$false,$true)
$data = [System.Windows.Forms.DataObject]::new()
$data.SetData('H530 FB ST Clip Format',$false,$stream)
[System.Windows.Forms.Clipboard]::SetDataObject($data,$true,3,100)
$check = [System.Windows.Forms.Clipboard]::GetDataObject().GetData('H530 FB ST Clip Format',$false)
if ($check -isnot [IO.MemoryStream]) { throw 'Clipboard round-trip returned the wrong data type.' }
$readback = $check.ToArray()
if ($readback.Length -ne $bytes.Length -or $readback[522] -ne 0xAC) { throw 'Clipboard round-trip did not preserve the patch.' }
'Experimental SkillProbe payload for ProbeValue := 3; is now on the clipboard.'
