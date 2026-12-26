# Собирает «Стрижа» для Windows Phone 8.1. Нужно то же, что и для Golub.Tls: .NET SDK 10, Python 3 и MSBuild 14 с инструментами
# Windows Phone 8.1.
# Запуск: powershell -File tools/strizh/build.ps1
# Готовые файлы: out/strizh/Strizh.appx и пакет Visual C++ рядом. Чтобы поставить новую сборку поверх прежней, увеличьте номер:
# -BuildNumber 2
param([int]$BuildNumber = 0)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\..\.."
$out = "$root\out\strizh"
$pf = ${env:ProgramFiles(x86)}

# Имён цветов и стилей темы компилятор не проверяет: с неизвестным именем приложение упало бы уже на телефоне.
$known = Get-ChildItem "$pf\Windows Phone Kits\8.1" -Recurse -Include themeresources.xaml, generic.xaml | Select-String -Pattern 'x:Key="([^"]+)"' -AllMatches |
    ForEach-Object { $_.Matches } | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
if (-not $known) { throw 'Нет файлов темы Windows Phone 8.1' }
$used = Get-ChildItem "$root\src\Strizh.App" -Recurse -Include *.xaml | Select-String -Pattern '\{ThemeResource (\w+)\}' -AllMatches |
    ForEach-Object { $_.Matches } | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
$unknown = $used | Where-Object { $_ -cnotin $known }
if ($unknown) { throw "error: в теме нет имён: $($unknown -join ', ')" }

# Golub.Tls приложение берёт готовым пакетом, как взяло бы любое другое.
if (-not (Test-Path "$root\out\tls\package")) { & "$PSScriptRoot\..\tls\pack.ps1" }
dotnet build "$root\src\Strizh.Core" -c Release -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Ядро не собралось' }

New-Item -ItemType Directory -Force $out | Out-Null
if (Test-Path "$out\package") { Remove-Item "$out\package" -Recurse }
& "$pf\MSBuild\14.0\Bin\MSBuild.exe" "$root\src\Strizh.App\Strizh.App.csproj" /nologo /v:m /p:Configuration=Release /p:Platform=ARM /p:VisualStudioVersion=14.0 `
    "/p:BuildNumber=$BuildNumber" "/p:AppxPackageDir=$out\package\\" /p:GenerateAppxPackageOnBuild=true
if ($LASTEXITCODE -ne 0) { throw 'Приложение не собралось' }

$packages = Get-ChildItem "$out\package" -Recurse -Filter *.appx
$app = $packages | Where-Object Name -like 'Strizh.App*' | Select-Object -First 1
$library = $packages | Where-Object { $_.Name -like '*VCLibs*' -and $_.FullName -match 'ARM' } | Select-Object -First 1
if (-not $app -or -not $library) { throw "Собрались не все пакеты. Есть: $($packages.FullName -join ', ')" }
Copy-Item $app.FullName "$out\Strizh.appx"
Copy-Item $library.FullName "$out\"

# Чего нет в пакете или в его манифесте, того телефон не найдёт, а скажет об этом только падением.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead("$out\Strizh.appx")
try {
    $files = $zip.Entries | ForEach-Object FullName
    $reader = New-Object IO.StreamReader(($zip.Entries | Where-Object FullName -eq 'AppxManifest.xml').Open())
    $manifest = $reader.ReadToEnd()
}
finally { $zip.Dispose() }
foreach ($needed in 'Strizh.Core.dll', 'Golub.Tls.dll', 'Golub.Tls.Phone.dll', 'Golub.Tls.Native.dll', 'Golub.Tls.Native.winmd', 'THIRD-PARTY.txt') {
    if ($needed -notin $files) { throw "В пакете нет $needed. Есть: $($files -join ', ')" }
}
foreach ($needed in 'ActivatableClassId="Golub.Tls.Native.TlsCore"', 'Microsoft.VCLibs.120.00.Phone') {
    if (-not $manifest.Contains($needed)) { throw "В манифесте пакета нет $needed`n$manifest" }
}
& "$PSScriptRoot\..\phone\sign.ps1" "$out\Strizh.appx"
"Готово: $out\Strizh.appx, $([Math]::Round((Get-Item "$out\Strizh.appx").Length / 1MB, 1)) МБ. Ключ Google: $(if ($env:GOOGLE_CLIENT_ID) { 'есть' } else { 'нет' })"
