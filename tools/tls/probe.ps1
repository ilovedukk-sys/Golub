# Проба: собирает ли компилятор Windows Phone 8.1 (Visual C++ 2013) библиотеку Mbed TLS.
# Запуск: powershell -File tools/tls/probe.ps1 <папка Mbed TLS> <папка для результата>
param([string]$Source, [string]$Out)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\..\.."
$pf = ${env:ProgramFiles(x86)}
$vc = "$pf\Microsoft Visual Studio 12.0\VC"
$kit = "$pf\Windows Phone Kits\8.1"
$crypto = "$Source\tf-psa-crypto"

'=== Что поставилось'
Get-ChildItem "$pf\Microsoft Visual Studio 1*" -Recurse -Filter cl.exe -ErrorAction SilentlyContinue | ForEach-Object { "$($_.FullName)  $($_.VersionInfo.FileVersion)" }
Get-ChildItem "$pf\MSBuild\Microsoft.Cpp" -Recurse -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Parent.Name -eq 'PlatformToolsets' } | ForEach-Object FullName
Get-ChildItem $vc, $kit -Recurse -Include msvcrt.lib, libcmt.lib, WindowsPhoneCore.lib, vccorlib.lib, vcvars*.bat -ErrorAction SilentlyContinue | ForEach-Object FullName
Get-ChildItem "$kit\Include" -Directory -ErrorAction SilentlyContinue | ForEach-Object FullName
Get-ChildItem "$pf\Windows Kits\8.1\Lib" -Recurse -Filter kernel32.lib -ErrorAction SilentlyContinue | ForEach-Object FullName

$files = @(foreach ($folder in "$Source\library", "$crypto\core", "$crypto\platform", "$crypto\utilities", "$crypto\extras", "$crypto\drivers\builtin\src") {
    Get-ChildItem "$folder\*.c" | ForEach-Object FullName
})
$includes = @("$root\src\Golub.Tls\Native", "$Source\include", "$Source\library") + @('include', 'core', 'dispatch', 'platform', 'utilities', 'extras',
    'drivers\builtin\include', 'drivers\builtin\src', 'drivers\everest\include', 'drivers\p256-m' | ForEach-Object { "$crypto\$_" })
$phone = '/DWINAPI_FAMILY=WINAPI_FAMILY_PHONE_APP', '/D_WINDLL', '/D_UNICODE', '/DUNICODE'
$systemPath = $env:PATH

function Invoke-Compiler($name, $arch, $options) {
    $folder = "$Out\$name"
    New-Item -ItemType Directory -Force $folder | Out-Null
    $bin = if ($arch -eq 'arm') { "$vc\bin\x86_arm" } else { "$vc\bin" }
    $env:PATH = "$bin;$vc\bin;$systemPath"
    $env:INCLUDE = (@("$vc\include") + @(Get-ChildItem "$kit\Include" -Directory | ForEach-Object FullName)) -join ';'
    $arguments = @('/nologo', '/c', '/TC', '/MP', '/O2', '/GS', '/W3', '/MD', "/Fo$folder\",
        '"/DMBEDTLS_CONFIG_FILE=<mbedtls_config.h>"', '"/DTF_PSA_CRYPTO_CONFIG_FILE=<crypto_config.h>"') +
        $options + @($includes | ForEach-Object { "`"/I$_`"" }) + @($files | ForEach-Object { "`"$_`"" })
    Set-Content "$folder\options.rsp" $arguments -Encoding ASCII
    $log = & "$bin\cl.exe" "@$folder\options.rsp" 2>&1 | ForEach-Object { "$_" }
    $code = $LASTEXITCODE
    Set-Content "$folder\build.log" $log -Encoding UTF8

    $built = @(Get-ChildItem "$folder\*.obj" -ErrorAction SilentlyContinue).Count
    $errors = @($log | Where-Object { $_ -match ': (fatal )?error ' })
    $warnings = @($log | Where-Object { $_ -match ': warning ' } | Sort-Object -Unique)
    "=== ${name}: собрано $built из $($files.Count), ошибок $($errors.Count), предупреждений $($warnings.Count), код $code"
    $errors | ForEach-Object { [regex]::Match($_, 'error C\d+').Value } | Group-Object | Sort-Object Count -Descending | ForEach-Object { "  $($_.Count) x $($_.Name)" }
    $errors | Select-Object -First 40 | ForEach-Object { '  ' + $_.Replace($Source, '') }
    $warnings | ForEach-Object { [regex]::Match($_, 'warning C\d+').Value } | Group-Object | Sort-Object Count -Descending | ForEach-Object { "  $($_.Count) x $($_.Name)" }
    $warnings | Select-Object -First 25 | ForEach-Object { '  ' + $_.Replace($Source, '') }
    if ($code -ne 0 -and -not $errors) { $log | Select-Object -Last 20 }
}

foreach ($arch in 'arm', 'x86') {
    Invoke-Compiler "$arch-as-is" $arch $phone
    Invoke-Compiler "$arch-inline" $arch ($phone + '/Dinline=__inline')
}
$env:PATH = $systemPath
$env:INCLUDE = ''

# Настоящая DLL для телефона. Каких системных функций в Windows Phone 8.1 нет, видно только при компоновке.
$msbuild = "$pf\MSBuild\14.0\Bin\MSBuild.exe"
foreach ($platform in 'ARM', 'Win32') {
    $folder = "$Out\component-$platform"
    New-Item -ItemType Directory -Force $folder | Out-Null
    $log = & $msbuild "$PSScriptRoot\component\Probe.vcxproj" /nologo /v:m /p:Configuration=Release "/p:Platform=$platform" /p:VisualStudioVersion=14.0 `
        "/p:MbedTls=$Source" "/p:OutDir=$folder\\" "/p:IntDir=$folder\obj\\" 2>&1 | ForEach-Object { "$_" }
    $code = $LASTEXITCODE
    $errors = @($log | Where-Object { $_ -match ': (fatal )?error ' } | Sort-Object -Unique)
    "=== Компонент ${platform}: код $code, ошибок $($errors.Count)"
    $errors | Select-Object -First 40 | ForEach-Object { '  ' + $_.Replace($Source, '') }
    if ($code -ne 0 -and -not $errors) { $log | Select-Object -Last 20 }
    Get-ChildItem "$folder\*" -Include *.dll, *.winmd -ErrorAction SilentlyContinue | ForEach-Object { "  $($_.Name) $($_.Length)" }
}
$global:LASTEXITCODE = 0
