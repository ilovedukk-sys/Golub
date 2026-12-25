# Подписывает пакет приложения. Запуск: tools/phone/sign.ps1 Приложение.appx
param([string]$Package)

$ErrorActionPreference = 'Stop'
# Без подписи телефон пакет не поставит, а самодельного сертификата для установки с компьютера хватает.
# Он создаётся на одну сборку; имя в нём должно совпадать с Publisher в манифесте.
$certificate = New-SelfSignedCertificate -Type Custom -Subject 'CN=Golub' -KeyUsage DigitalSignature -CertStoreLocation Cert:\CurrentUser\My `
    -NotAfter (Get-Date).AddYears(10) -TextExtension '2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}'
try {
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\*\bin" -Recurse -Filter signtool.exe |
        Where-Object { $_.Directory.Name -in 'x86', 'x64' } | Sort-Object FullName | Select-Object -Last 1
    & $signtool.FullName sign /q /fd SHA256 /sha1 $certificate.Thumbprint $Package
    if ($LASTEXITCODE -ne 0) { throw 'Пакет не подписан' }
}
finally { Remove-Item "Cert:\CurrentUser\My\$($certificate.Thumbprint)" }
