# Собирает приложение для Windows Phone 8.1. Нужны .NET SDK 10 и MSBuild 14 с инструментами Windows Phone 8.1.
# Запуск: powershell -File tools/phone/build.ps1
# Готовый файл: out/phone/Golub.appx
param([string]$Configuration = 'Release')

$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\..\.."
$msbuild = "${env:ProgramFiles(x86)}\MSBuild\14.0\Bin\MSBuild.exe"
if (-not (Test-Path $msbuild)) { throw 'Нет MSBuild 14: поставьте Visual Studio 2015 с инструментами Windows Phone 8.1' }

# Приложение всегда берёт ядро, собранное в Release: отладочное на телефоне слишком медленное.
dotnet build "$root\src\Golub.Screens" -c Release -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Ядро не собралось' }

# Журнал нужен и в файле: на GitHub из него берётся текст ошибок.
New-Item -ItemType Directory -Force "$root\out\phone" | Out-Null
& $msbuild "$root\src\Golub.App\Golub.App.csproj" /nologo /v:m "/flp:LogFile=$root\out\phone\build.log;Verbosity=normal;Encoding=UTF-8" `
    /p:Configuration=$Configuration /p:Platform=ARM /p:VisualStudioVersion=14.0 `
    "/p:AppxPackageDir=$root\out\phone\package\\" /p:GenerateAppxPackageOnBuild=true 2>&1 | Tee-Object "$root\out\phone\console.log"
if ($LASTEXITCODE -ne 0) { throw 'Приложение не собралось' }

$package = Get-ChildItem "$root\out\phone\package" -Recurse -Include *.appx | Where-Object { $_.Directory.Name -ne 'ARM' -and $_.Name -notmatch 'VCLibs' } | Select-Object -First 1
Copy-Item $package.FullName "$root\out\phone\Golub.appx"
"Готово: $root\out\phone\Golub.appx, $([Math]::Round($package.Length / 1MB, 1)) МБ"
