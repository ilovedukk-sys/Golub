# Временный скрипт: печатает, какие типы и члены есть в описаниях Windows Phone 8.1.
$ErrorActionPreference = 'Stop'
$file = Get-ChildItem 'C:\Program Files (x86)\Windows Phone Kits\8.1' -Recurse -Filter 'Windows.winmd' | Select-Object -First 1
"$($file.FullName)"
$stream = [IO.File]::OpenRead($file.FullName)
$pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
$md = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
$spaces = 'Windows.Media.Effects', 'Windows.Media.Editing', 'Windows.Media.Transcoding'
$names = 'MediaCapture', 'MediaCaptureInitializationSettings', 'VideoRotation', 'CaptureElement', 'VideoDeviceController', 'FileOpenPicker', 'Panel', 'EnclosureLocation', 'VideoEncodingProperties', 'VideoEncodingQuality', 'DisplayRequest'
foreach ($handle in $md.TypeDefinitions) {
    $type = $md.GetTypeDefinition($handle)
    $space = $md.GetString($type.Namespace); $name = $md.GetString($type.Name)
    if ($spaces -notcontains $space -and $names -notcontains $name) { continue }
    if ($name.StartsWith('I') -and $name.Length -gt 1 -and [char]::IsUpper($name[1])) { continue }
    $members = @()
    foreach ($p in $type.GetProperties()) { $members += $md.GetString($md.GetPropertyDefinition($p).Name) }
    foreach ($m in $type.GetMethods()) { $n = $md.GetString($md.GetMethodDefinition($m).Name); if ($n -notmatch '^(get_|put_|set_|add_|remove_)') { $members += "$n()" } }
    foreach ($f in $type.GetFields()) { $members += $md.GetString($md.GetFieldDefinition($f).Name) }
    "API $space.$name : " + (($members | Select-Object -Unique) -join ', ')
}
