# Собирает пакет NuGet библиотеки Golub.Media. Нужно то же, что и приложению: .NET SDK 10 и MSBuild 14 с инструментами Windows Phone 8.1.
# Запуск: powershell -File tools/phone/pack-media.ps1
# Готовый файл: out/media/Golub.Media.*.nupkg. Номер версии — в src/Golub.Media/Golub.Media.csproj.
$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\..\.."
$out = "$root\out\media"
$msbuild = "${env:ProgramFiles(x86)}\MSBuild\14.0\Bin\MSBuild.exe"
if (-not (Test-Path $msbuild)) { throw 'Нет MSBuild 14: поставьте Visual Studio 2015 с инструментами Windows Phone 8.1' }
if (Test-Path $out) { Remove-Item "$out\*.nupkg" }

dotnet build "$root\src\Golub.Media" -c Release -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Golub.Media не собралась' }
& $msbuild "$root\src\Golub.Media.Phone\Golub.Media.Phone.csproj" /nologo /v:m /p:Configuration=Release /p:Platform=AnyCPU /p:VisualStudioVersion=14.0
if ($LASTEXITCODE -ne 0) { throw 'Golub.Media.Phone не собралась' }
dotnet pack "$root\src\Golub.Media" -c Release --no-build -nologo -o $out
if ($LASTEXITCODE -ne 0) { throw 'Пакет не собрался' }

Add-Type -AssemblyName System.IO.Compression.FileSystem
$package = Get-ChildItem "$out\*.nupkg"
$zip = [IO.Compression.ZipFile]::OpenRead($package.FullName)
try { $files = $zip.Entries | ForEach-Object FullName }
finally { $zip.Dispose() }
foreach ($needed in 'lib/wpa81/Golub.Media.dll', 'lib/wpa81/Golub.Media.Phone.dll', 'lib/netstandard1.2/Golub.Media.dll', 'README.md', 'LICENSE', 'THIRD-PARTY.txt') {
    if ($needed -notin $files) { throw "В пакете нет $needed" }
}
"Готово: $($package.FullName)"
