# Проба: собирает ли компилятор Windows Phone 8.1 (Visual C++ 2013) библиотеку Mbed TLS.
# Запуск: powershell -File tools/tls/probe.ps1 <папка Mbed TLS> <папка для результата>
param([string]$Source, [string]$Out)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\..\.."
$pf = ${env:ProgramFiles(x86)}
$vc = "$pf\Microsoft Visual Studio 12.0\VC"
$kit = "$pf\Windows Phone Kits\8.1"
$crypto = "$Source\tf-psa-crypto"

$files = @(foreach ($folder in "$Source\library", "$crypto\core", "$crypto\platform", "$crypto\utilities", "$crypto\extras", "$crypto\drivers\builtin\src") {
    Get-ChildItem "$folder\*.c" | ForEach-Object FullName
}) + "$root\src\Golub.Tls\Native\msvc2013.c"
$includes = @("$root\src\Golub.Tls\Native", "$Source\include", "$Source\library") + @('include', 'core', 'dispatch', 'platform', 'utilities', 'extras',
    'drivers\builtin\include', 'drivers\builtin\src', 'drivers\everest\include', 'drivers\p256-m' | ForEach-Object { "$crypto\$_" })
$phone = '/DWINAPI_FAMILY=WINAPI_FAMILY_PHONE_APP', '/D_WINDLL', '/D_UNICODE', '/DUNICODE'
$systemPath = $env:PATH
$phoneHeaders = @("$kit\Include") + @(Get-ChildItem "$kit\Include" -Directory | ForEach-Object FullName)
$desktopHeaders = 'um', 'shared', 'winrt' | ForEach-Object { "$pf\Windows Kits\8.1\Include\$_" }

function Invoke-Compiler($name, $arch, $headers, $options, $extra = @()) {
    $folder = "$Out\$name"
    New-Item -ItemType Directory -Force $folder | Out-Null
    $bin = if ($arch -eq 'arm') { "$vc\bin\x86_arm" } else { "$vc\bin" }
    $env:PATH = "$bin;$vc\bin;$systemPath"
    $env:INCLUDE = (@("$vc\include") + $headers) -join ';'
    $arguments = @('/nologo', '/c', '/TC', '/O2', '/GS', '/W3', '/MD', '/FImsvc2013.h', "/Fo$folder\",
        '"/DMBEDTLS_CONFIG_FILE=<mbedtls_config.h>"', '"/DTF_PSA_CRYPTO_CONFIG_FILE=<crypto_config.h>"') +
        $options + @($includes | ForEach-Object { "`"/I$_`"" }) + @($files + $extra | ForEach-Object { "`"$_`"" })
    Set-Content "$folder\options.rsp" $arguments -Encoding ASCII
    $log = & "$bin\cl.exe" "@$folder\options.rsp" 2>&1 | ForEach-Object { "$_" }
    $code = $LASTEXITCODE
    Set-Content "$folder\build.log" $log -Encoding UTF8

    $built = @(Get-ChildItem "$folder\*.obj" -ErrorAction SilentlyContinue).Count
    $errors = @($log | Where-Object { $_ -match ': (fatal )?error ' })
    $warnings = @($log | Where-Object { $_ -match ': warning ' } | Sort-Object -Unique)
    "=== ${name}: собрано $built из $($files.Count + $extra.Count), ошибок $($errors.Count), предупреждений $($warnings.Count), код $code"
    $errors | ForEach-Object { [regex]::Match($_, 'error C\d+').Value } | Group-Object | Sort-Object Count -Descending | ForEach-Object { "  $($_.Count) x $($_.Name)" }
    $errors | Select-Object -First 30 | ForEach-Object { '  ' + $_.Replace($Source, '') }
    $warnings | ForEach-Object { [regex]::Match($_, 'warning C\d+').Value } | Group-Object | Sort-Object Count -Descending | ForEach-Object { "  $($_.Count) x $($_.Name)" }
    $warnings | Select-Object -First 25 | ForEach-Object { '  ' + $_.Replace($Source, '') }
    if ($code -ne 0 -and -not $errors) { $log | Select-Object -Last 20 }
}

# Временно: почему компилятор для ARM не может загрузить свою вторую половину.
$env:PATH = "$vc\bin;$systemPath"
Get-ChildItem "$vc\bin\x86_arm", "$vc\bin\amd64_arm" -File | ForEach-Object { "$($_.Directory.Name)\$($_.Name) $($_.Length)" }
& "$vc\bin\link.exe" /dump /nologo /dependents "$vc\bin\x86_arm\c2.dll"
& "$vc\bin\link.exe" /dump /nologo /dependents "$vc\bin\c2.dll"
Get-ChildItem "$vc\bin\*.dll" | ForEach-Object Name
Get-ChildItem "$pf\MSBuild" -Recurse -Filter Microsoft.Build.Utilities.v12.0.dll | ForEach-Object FullName
Get-ChildItem "$pf\MSBuild\Microsoft\WindowsXaml" -Directory | ForEach-Object FullName

foreach ($arch in 'arm', 'x86') {
    Invoke-Compiler $arch $arch $phoneHeaders $phone
}

# Тот же компилятор и те же исходники, но для обычной Windows: так собранный код можно запустить и проверить.
'=== Запуск на компьютере (x86, тот же компилятор)'
Invoke-Compiler 'desktop' 'x86' $desktopHeaders @('/DGOLUB_TLS_PC', '/DGOLUB_TLS_SELF_TEST') @("$PSScriptRoot\probe.c")
$env:LIB = "$vc\lib;$pf\Windows Kits\8.1\Lib\winv6.3\um\x86"
$objects = @(Get-ChildItem "$Out\desktop\*.obj" | ForEach-Object { "`"$($_.FullName)`"" })
Set-Content "$Out\desktop\link.rsp" (@('/nologo', "/OUT:$Out\probe.exe", 'ws2_32.lib', 'bcrypt.lib', 'kernel32.lib') + $objects) -Encoding ASCII
& "$vc\bin\link.exe" "@$Out\desktop\link.rsp" 2>&1 | ForEach-Object { "  $_" }
$env:PATH = $systemPath
$env:INCLUDE = $env:LIB = ''
if (Test-Path "$Out\probe.exe") {
    & "$Out\probe.exe" selftest
    "самопроверка: код $LASTEXITCODE"
    python -m pip install --quiet --disable-pip-version-check cryptography
    python "$PSScriptRoot\certificates.py" "$Out\certificates"
    $env:PYTHONIOENCODING = 'utf-8'
    python "$PSScriptRoot\check.py" "$Out\probe.exe" "$Out\certificates"
    "соединения: код $LASTEXITCODE"
}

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
