# Ставит инструменты Windows Phone 8.1 с образа Visual Studio 2015: 7 ГБ загрузки и около 20 минут установки.
# Запуск от имени администратора: powershell -File tools/phone/install.ps1
# Маленький установщик с сайта Microsoft больше не работает: часть ссылок внутри него мертва.
param([string]$Folder = $env:TEMP)

$ErrorActionPreference = 'Stop'
$iso = Join-Path $Folder 'vs2015.iso'
if (-not (Test-Path $iso)) {
    curl.exe -fsSL --retry 5 -o $iso 'https://download.microsoft.com/download/b/e/d/bedddfc4-55f4-4748-90a8-ffe38a40e89f/vs2015.3.com_enu.iso'
    if ($LASTEXITCODE -ne 0) { throw 'Образ не скачался' }
}
$disk = (Mount-DiskImage $iso -PassThru | Get-Volume).DriveLetter
$setup = "${disk}:\vs_community.exe"
if ((Get-AuthenticodeSignature $setup).SignerCertificate.Subject -notlike 'CN=Microsoft Corporation,*') { throw 'Установщик подписан не Microsoft' }
$log = Join-Path $Folder 'vs2015.log'
# Второй пункт — инструменты C++: без их vcmeta.dll падает компилятор разметки (ошибка WMC9999).
$items = 'ToolsForWin81_WP80_WP81V1;NativeLanguageSupport_VCV1'
$process = Start-Process $setup -Wait -PassThru -ArgumentList '/quiet', '/norestart', '/NoRefresh', '/InstallSelectableItems', $items, '/Log', $log
Dismount-DiskImage $iso | Out-Null
if ($process.ExitCode -notin 0, 3010) { throw "Установка не удалась, код $($process.ExitCode), журнал: $log" }
Remove-Item $iso
