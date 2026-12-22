# Для сборки на GitHub: складывает поставленные инструменты в один файл и достаёт их из него на другой машине.
param([ValidateSet('save', 'restore')][string]$Action, [string]$File)

$ErrorActionPreference = 'Stop'
$root = ${env:ProgramFiles(x86)}
$folders = 'MSBuild\14.0', 'MSBuild\12.0', 'MSBuild\Microsoft', 'Reference Assemblies\Microsoft\Framework\WindowsPhoneApp',
    'Windows Phone Kits\8.1', 'Windows Kits\8.1\bin', 'Microsoft SDKs\WindowsPhoneApp', 'Microsoft SDKs\Windows\v8.1', 'Microsoft SDKs\Windows\v8.1A'
$keys = 'MSBuild\14.0', 'MSBuild\ToolsVersions', 'Microsoft SDKs', 'Windows Kits', 'Windows Phone Kits'

if ($Action -eq 'save') {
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
    foreach ($needed in 'MSBuild\14.0\Bin\MSBuild.exe', 'MSBuild\Microsoft\WindowsXaml\v14.0\Microsoft.Windows.UI.Xaml.CSharp.targets',
        'Reference Assemblies\Microsoft\Framework\WindowsPhoneApp\v8.1\System.Runtime.dll', 'Windows Phone Kits\8.1\References') {
        if (-not (Test-Path "$root\$needed")) { throw "В архиве не хватает $needed. $errors" }
    }
    Get-ChildItem $package -Recurse -Filter System.Threading.Tasks.Dataflow.dll | Select-Object -First 1 | Copy-Item -Destination "$root\MSBuild\14.0\Bin\"
    Get-ChildItem "$root\MSBuild\Microsoft\GolubRegistry\*.reg" | ForEach-Object { reg.exe import $_.FullName 2>&1 | Out-Null }
}
$global:LASTEXITCODE = 0
