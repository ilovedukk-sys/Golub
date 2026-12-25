# Собирает приложение для Windows Phone 8.1. Нужны .NET SDK 10 и MSBuild 14 с инструментами Windows Phone 8.1.
# Запуск: powershell -File tools/phone/build.ps1
# Готовый файл: out/phone/Golub.appx
# Чтобы поставить новую сборку поверх прежней, увеличьте номер: -BuildNumber 2
param([string]$Configuration = 'Release', [int]$BuildNumber = 0)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\..\.."
$msbuild = "${env:ProgramFiles(x86)}\MSBuild\14.0\Bin\MSBuild.exe"
if (-not (Test-Path $msbuild)) { throw 'Нет MSBuild 14: поставьте Visual Studio 2015 с инструментами Windows Phone 8.1' }

# Приложение всегда берёт ядро, собранное в Release: отладочное на телефоне слишком медленное.
foreach ($project in 'Golub.Screens', 'Golub.Media') {
    dotnet build "$root\src\$project" -c Release -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "Ядро не собралось: $project" }
}

# Журнал нужен и в файле: на GitHub из него берётся текст ошибок.
New-Item -ItemType Directory -Force "$root\out\phone" | Out-Null
function Fail($message) {
    Add-Content "$root\out\phone\build.log" "error GOLUB1: $message" -Encoding UTF8
    throw $message
}

# Имён цветов и стилей темы компилятор не проверяет: с неизвестным именем приложение упало бы уже на телефоне.
$design = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Phone Kits\8.1" -Recurse -Include themeresources.xaml, generic.xaml
if (-not $design) { throw 'Нет файлов темы Windows Phone 8.1' }
$known = $design | Select-String -Pattern 'x:Key="([^"]+)"' -AllMatches | ForEach-Object { $_.Matches } | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
$used = Get-ChildItem "$root\src\Golub.App" -Recurse -Include *.xaml, *.cs | Select-String -Pattern '\{ThemeResource (\w+)\}|Theme\("(\w+)"\)' -AllMatches |
    ForEach-Object { $_.Matches } | ForEach-Object { $_.Groups[1].Value + $_.Groups[2].Value } | Sort-Object -Unique
$unknown = $used | Where-Object { $_ -cnotin $known }
if ($unknown) {
    Fail "в теме нет имён: $($unknown -join ', '). Есть: $(($known | Where-Object { $_ -match '^Phone.*Brush$' }) -join ', ')"
}
$(if ($env:GITHUB_ACTIONS) { '::notice title=Тема::' }) + "использовано имён: $(@($used).Count), в теме их $(@($known).Count)"

# Фоновой задаче нужен winmdexp. MSBuild 14 ищет его в SDK, который вместе с этими инструментами не ставится.
$winmdexp = Get-ChildItem "${env:ProgramFiles(x86)}\Microsoft SDKs\Windows" -Recurse -Filter winmdexp.exe -ErrorAction SilentlyContinue |
    Where-Object { $_.Directory.Name -notmatch '64' } | Sort-Object FullName | Select-Object -Last 1
if (-not $winmdexp) { Fail 'нет winmdexp.exe: поставьте .NET Framework 4.8 Developer Pack' }
& $msbuild "$root\src\Golub.App\Golub.App.csproj" /nologo /v:m "/flp:LogFile=$root\out\phone\build.log;Verbosity=normal;Encoding=UTF-8" `
    /p:Configuration=$Configuration /p:Platform=ARM /p:VisualStudioVersion=14.0 /p:BuildNumber=$BuildNumber `
    "/p:AppxPackageDir=$root\out\phone\package\\" /p:GenerateAppxPackageOnBuild=true "/p:WinMdExpToolPath=$($winmdexp.DirectoryName)" 2>&1 | Tee-Object "$root\out\phone\console.log"
if ($LASTEXITCODE -ne 0) { throw 'Приложение не собралось' }

$package = Get-ChildItem "$root\out\phone\package" -Recurse -Include *.appx | Where-Object { $_.Directory.Name -ne 'ARM' -and $_.Name -notmatch 'VCLibs' } | Select-Object -First 1
$result = "$root\out\phone\Golub.appx"
Copy-Item $package.FullName $result

# Если фоновой задачи в пакете нет или она не описана в манифесте, телефон просто не станет её запускать и ничего не скажет.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($result)
try {
    $files = $zip.Entries | ForEach-Object FullName
    $sizes = $zip.Entries | ForEach-Object { "$($_.FullName) $($_.Length)" }
    $reader = New-Object IO.StreamReader(($zip.Entries | Where-Object FullName -eq 'AppxManifest.xml').Open())
    $manifest = $reader.ReadToEnd()
}
finally { $zip.Dispose() }
foreach ($needed in 'EntryPoint="Golub.Background.CheckTask"', 'ActivatableClassId="Golub.Background.CheckTask"', 'ToastCapable="true"') {
    if (-not $manifest.Contains($needed)) { Fail "в манифесте пакета нет $needed" }
}
foreach ($needed in 'Golub.Background.winmd', 'Golub.Client.dll', 'Golub.Media.dll', 'Golub.Media.Phone.dll', 'Golub.Screens.dll', 'Concentus.dll', 'Golub.Calls.dll', 'BouncyCastle.Crypto.dll', 'WindowsPhoneReservedAppInfo.xml', 'THIRD-PARTY.txt') {
    if ($needed -notin $files) { Fail "в пакете нет $needed" }
}

# Если телефон откажется ставить пакет, по этому списку видно, чем он отличается от прежнего: сам пакет GitHub отдаёт только после входа.
$about = "$([regex]::Match($manifest, '<Identity[^>]+>').Value)`n$([regex]::Matches($manifest, '<(Device)?Capability [^>]+>').Value -join ' ')`n" +
    (($sizes | Sort-Object) -join "`n")
if ($env:GITHUB_ACTIONS) { '::notice title=Пакет::' + ($about -replace '%', '%25' -replace "`r", '' -replace "`n", '%0A') } else { $about }

# Без подписи телефон пакет не поставит, а самодельного сертификата для установки с компьютера хватает.
# Он создаётся на одну сборку; имя в нём должно совпадать с Publisher в манифесте.
$certificate = New-SelfSignedCertificate -Type Custom -Subject 'CN=Golub' -KeyUsage DigitalSignature -CertStoreLocation Cert:\CurrentUser\My `
    -NotAfter (Get-Date).AddYears(10) -TextExtension '2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}'
try {
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\*\bin" -Recurse -Filter signtool.exe |
        Where-Object { $_.Directory.Name -in 'x86', 'x64' } | Sort-Object FullName | Select-Object -Last 1
    & $signtool.FullName sign /q /fd SHA256 /sha1 $certificate.Thumbprint $result
    if ($LASTEXITCODE -ne 0) { throw 'Пакет не подписан' }
}
finally { Remove-Item "Cert:\CurrentUser\My\$($certificate.Thumbprint)" }
"Готово: $result, $([Math]::Round((Get-Item $result).Length / 1MB, 1)) МБ"
