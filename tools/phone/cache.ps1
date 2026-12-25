# Для сборки на GitHub: складывает поставленные инструменты в один файл и достаёт их из него на другой машине.
# С ключом -Cpp — вместе с компилятором C++ для телефона: он нужен только библиотеке Golub.Tls и занимает намного больше места.
param([ValidateSet('save', 'restore')][string]$Action, [string]$File, [switch]$Cpp)

$ErrorActionPreference = 'Stop'
$root = ${env:ProgramFiles(x86)}
$folders = 'MSBuild\14.0', 'MSBuild\12.0', 'MSBuild\Microsoft', 'Reference Assemblies\Microsoft\Framework\WindowsPhoneApp',
    'Microsoft Visual Studio 14.0\VC\bin', 'Windows Phone Kits\8.1', 'Windows Kits\8.1\bin', 'Microsoft SDKs\WindowsPhoneApp', 'Microsoft SDKs\Windows\v8.1', 'Microsoft SDKs\Windows\v8.1A'
$keys = 'VisualStudio\14.0\Setup', 'MSBuild\14.0', 'MSBuild\ToolsVersions', 'Microsoft SDKs', 'Windows Kits', 'Windows Phone Kits'
if ($Cpp) {
    $folders += 'Microsoft Visual Studio 12.0', 'Microsoft Visual Studio 14.0\VC', 'MSBuild\Microsoft.Cpp', 'Windows Kits\8.1\Include', 'Windows Kits\8.1\Lib'
    $keys += 'VisualStudio\12.0', 'VisualStudio\14.0\VC', 'VisualStudio\SxS'
}

# Без любого из этих файлов приложение не соберётся: vcmeta.dll нужен компилятору разметки, msvcr100.dll — MakePri.
function Test-Tools($hint) {
    foreach ($needed in 'MSBuild\14.0\Bin\MSBuild.exe', 'MSBuild\Microsoft\WindowsXaml\v14.0\Microsoft.Windows.UI.Xaml.CSharp.targets',
        'Reference Assemblies\Microsoft\Framework\WindowsPhoneApp\v8.1\System.Runtime.dll', 'Windows Phone Kits\8.1\References',
        'Microsoft Visual Studio 14.0\VC\bin\vcmeta.dll', 'Windows Kits\8.1\bin\x86\msvcr100.dll') {
        if (-not (Test-Path "$root\$needed")) { throw "Не хватает $needed. $hint" }
    }
}

if ($Action -eq 'save') {
    # Библиотеки Visual C++ 2010 ставятся в папку Windows, поэтому нужная копируется к MakePri.
    Copy-Item "$env:SystemRoot\SysWOW64\msvcr100.dll" "$root\Windows Kits\8.1\bin\x86\"
    Test-Tools (Get-ChildItem "$root\Microsoft Visual Studio*" -Recurse -Filter vcmeta.dll -ErrorAction SilentlyContinue | ForEach-Object FullName | Out-String)
    $registry = New-Item -ItemType Directory -Force "$root\MSBuild\Microsoft\GolubRegistry"
    $i = 0
    foreach ($key in $keys) {
        foreach ($branch in 'HKLM\SOFTWARE\WOW6432Node\Microsoft', 'HKLM\SOFTWARE\Microsoft') {
            reg.exe query "$branch\$key" 2>&1 | Out-Null
            if ($LASTEXITCODE -eq 0) { reg.exe export "$branch\$key" "$registry\$((++$i)).reg" /y | Out-Null }
        }
    }
    $existing = $folders | Where-Object { Test-Path "$root\$_" }
    & "$env:SystemRoot\System32\tar.exe" -cf $File -C $root $existing
    if ($LASTEXITCODE -ne 0) { throw 'Архив не создан' }
}
else {
    # Эту библиотеку установщик кладёт не к MSBuild, а в папку Windows, и в архив она не попадает.
    $package = Join-Path (Split-Path $File) 'dataflow'
    curl.exe -fsSL --retry 5 -o "$package.zip" 'https://api.nuget.org/v3-flatcontainer/microsoft.tpl.dataflow/4.5.24/microsoft.tpl.dataflow.4.5.24.nupkg'
    Expand-Archive "$package.zip" $package -Force

    # Часть файлов на новой машине уже есть, и заменить их система не даёт. Поэтому важен не код tar, а то, что получилось.
    $errors = & "$env:SystemRoot\System32\tar.exe" -xkf $File -C $root 2>&1 | Select-Object -Last 5 | Out-String
    Test-Tools $errors
    Get-ChildItem $package -Recurse -Filter System.Threading.Tasks.Dataflow.dll | Select-Object -First 1 | Copy-Item -Destination "$root\MSBuild\14.0\Bin\"
    # А эту сборка проектов C++ ищет в общем хранилище .NET, которое в архив тоже не попадает.
    if ($Cpp) { Copy-Item "$root\MSBuild\12.0\Bin\Microsoft.Build.Utilities.v12.0.dll" "$root\MSBuild\14.0\Bin\" }
    Get-ChildItem "$root\MSBuild\Microsoft\GolubRegistry\*.reg" | ForEach-Object { reg.exe import $_.FullName 2>&1 | Out-Null }
}
$global:LASTEXITCODE = 0
