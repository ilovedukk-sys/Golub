# Собирает пакет NuGet библиотеки Golub.Tls, а из него — приложение-пример. Нужно то же, что и «Голубю»: .NET SDK 10 и MSBuild 14
# с инструментами Windows Phone 8.1, а ещё Python 3.
# Запуск: powershell -File tools/tls/pack.ps1
# Готовые файлы: out/tls/Golub.Tls.*.nupkg и out/tls/sample. Номер версии — в src/Golub.Tls/Golub.Tls.csproj.
param([int]$BuildNumber = 0)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\..\.."
$out = "$root\out\tls"
$pf = ${env:ProgramFiles(x86)}
$msbuild = "$pf\MSBuild\14.0\Bin\MSBuild.exe"
if (-not (Test-Path $msbuild)) { throw 'Нет MSBuild 14: поставьте Visual Studio 2015 с инструментами Windows Phone 8.1' }

function Invoke-MSBuild([string]$project, [string[]]$options) {
    & $msbuild "$root\$project" /nologo /v:m /p:Configuration=Release /p:VisualStudioVersion=14.0 @options
    if ($LASTEXITCODE -ne 0) { throw "Не собралось: $project" }
}

python "$PSScriptRoot\fetch.py" $out
if ($LASTEXITCODE -ne 0) { throw 'Исходники Mbed TLS не скачались' }
foreach ($platform in 'ARM', 'Win32') { Invoke-MSBuild 'src\Golub.Tls.Native\Golub.Tls.Native.vcxproj' "/p:Platform=$platform" }
New-Item -ItemType Directory -Force "$root\src\Golub.Tls.Native\bin\types" | Out-Null
Copy-Item "$root\src\Golub.Tls.Native\bin\ARM\Golub.Tls.Native.winmd" "$root\src\Golub.Tls.Native\bin\types\"
dotnet build "$root\src\Golub.Tls" -c Release -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Golub.Tls не собралась' }
Invoke-MSBuild 'src\Golub.Tls.Phone\Golub.Tls.Phone.csproj' '/p:Platform=AnyCPU'

Get-ChildItem "$out\*.nupkg" | Remove-Item
dotnet pack "$root\src\Golub.Tls" -c Release --no-build -nologo -o $out
if ($LASTEXITCODE -ne 0) { throw 'Пакет не собрался' }
$package = Get-ChildItem "$out\*.nupkg"

# Пример берёт библиотеку из этого самого пакета: если в нём чего-то не хватает, он не соберётся.
if (Test-Path "$out\package") { Remove-Item "$out\package" -Recurse }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory($package.FullName, "$out\package")
Invoke-MSBuild 'samples\Golub.Tls.Sample\Golub.Tls.Sample.csproj' '/p:Platform=ARM', "/p:AppxPackageDir=$out\sample-package\", '/p:GenerateAppxPackageOnBuild=true', "/p:BuildNumber=$BuildNumber"

$folder = "$out\sample"
New-Item -ItemType Directory -Force $folder | Out-Null
$packages = Get-ChildItem "$out\sample-package" -Recurse -Filter *.appx
$app = $packages | Where-Object Name -like 'Golub.Tls.Sample*' | Select-Object -First 1
$library = $packages | Where-Object { $_.Name -like '*VCLibs*' -and $_.FullName -match 'ARM' } | Select-Object -First 1
if (-not $library) { throw "Нет пакета Visual C++ для телефона. Есть: $($packages.FullName -join ', ')" }
Copy-Item $app.FullName "$folder\Golub.Tls.Sample.appx"
Copy-Item $library.FullName "$folder\"

# Телефон найдёт ядро, только если оно описано в манифесте приложения.
$zip = [IO.Compression.ZipFile]::OpenRead("$folder\Golub.Tls.Sample.appx")
try {
    $files = $zip.Entries | ForEach-Object FullName
    $reader = New-Object IO.StreamReader(($zip.Entries | Where-Object FullName -eq 'AppxManifest.xml').Open())
    $manifest = $reader.ReadToEnd()
}
finally { $zip.Dispose() }
foreach ($needed in 'Golub.Tls.dll', 'Golub.Tls.Phone.dll', 'Golub.Tls.Native.dll', 'Golub.Tls.Native.winmd', 'THIRD-PARTY.txt') {
    if ($needed -notin $files) { throw "В примере нет $needed. Есть: $($files -join ', ')" }
}
foreach ($needed in 'ActivatableClassId="Golub.Tls.Native.TlsCore"', 'Microsoft.VCLibs.120.00.Phone') {
    if (-not $manifest.Contains($needed)) { throw "В манифесте примера нет $needed`n$manifest" }
}
& "$PSScriptRoot\..\phone\sign.ps1" "$folder\Golub.Tls.Sample.appx"
"Готово: $($package.FullName), $folder"
Get-ChildItem $folder | ForEach-Object { "  $($_.Name) $($_.Length)" }
