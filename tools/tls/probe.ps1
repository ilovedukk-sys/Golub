# Собирает ядро Golub.Tls вместе с Mbed TLS компилятором Windows Phone 8.1 (Visual C++ 2013) и проверяет, что вышло.
# Запуск: powershell -File tools/tls/probe.ps1 <папка Mbed TLS> <папка для результата>
param([string]$Source, [string]$Out)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\..\.."
$pf = ${env:ProgramFiles(x86)}
$vc = "$pf\Microsoft Visual Studio 12.0\VC"
$kit = "$pf\Windows Phone Kits\8.1"
$crypto = "$Source\tf-psa-crypto"

$files = @(foreach ($folder in "$Source\library", "$crypto\core", "$crypto\platform", "$crypto\utilities", "$crypto\extras", "$crypto\drivers\builtin\src", "$root\src\Golub.Tls\Native") {
    Get-ChildItem "$folder\*.c" | ForEach-Object FullName
})
$includes = @("$root\src\Golub.Tls\Native", "$Source\include", "$Source\library") + @('include', 'core', 'dispatch', 'platform', 'utilities', 'extras',
    'drivers\builtin\include', 'drivers\builtin\src', 'drivers\everest\include', 'drivers\p256-m' | ForEach-Object { "$crypto\$_" })
$phone = '/DWINAPI_FAMILY=WINAPI_FAMILY_PHONE_APP', '/D_WINDLL', '/D_UNICODE', '/DUNICODE'
$systemPath = $env:PATH
$failed = @()
$phoneHeaders = @("$kit\Include") + @(Get-ChildItem "$kit\Include" -Directory | ForEach-Object FullName)
$desktopHeaders = 'um', 'shared', 'winrt' | ForEach-Object { "$pf\Windows Kits\8.1\Include\$_" }

function Invoke-Compiler($name, $arch, $headers, $options, $extra = @()) {
    $folder = "$Out\$name"
    New-Item -ItemType Directory -Force $folder | Out-Null
    $bin = @{ arm = "$vc\bin\x86_arm"; x86 = "$vc\bin"; x64 = "$vc\bin\x86_amd64" }[$arch]
    $env:PATH = "$bin;$vc\bin;$pf\Microsoft Visual Studio 12.0\Common7\IDE;$systemPath"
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
    if ($code -ne 0) { $script:failed += $name }
}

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
    if ($LASTEXITCODE -ne 0) { $failed += 'самопроверка' }
    python -m pip install --quiet --disable-pip-version-check cryptography
    python "$PSScriptRoot\certificates.py" "$Out\certificates"
    $env:PYTHONIOENCODING = 'utf-8'
    python "$PSScriptRoot\check.py" "$Out\probe.exe" "$Out\certificates"
    if ($LASTEXITCODE -ne 0) { $failed += 'соединения' }
}
else { $failed += 'программа для проверки' }

# И библиотека x64 для тестов .NET: out/tls/golub_tls.dll. Компилятор тот же, меняется только процессор.
Invoke-Compiler 'library' 'x64' $desktopHeaders @('/DGOLUB_TLS_PC')
New-Item -ItemType Directory -Force "$root\out\tls" | Out-Null
$env:LIB = "$vc\lib\amd64;$pf\Windows Kits\8.1\Lib\winv6.3\um\x64"
$objects = @(Get-ChildItem "$Out\library\*.obj" | ForEach-Object { "`"$($_.FullName)`"" })
Set-Content "$Out\library\link.rsp" (@('/nologo', '/DLL', '/MACHINE:X64', "/OUT:$root\out\tls\golub_tls.dll", 'bcrypt.lib', 'kernel32.lib') + $objects) -Encoding ASCII
& "$vc\bin\x86_amd64\link.exe" "@$Out\library\link.rsp" 2>&1 | ForEach-Object { "  $_" }
if ($LASTEXITCODE -ne 0) { $failed += 'библиотека x64' }
$env:PATH = $systemPath
$env:INCLUDE = $env:LIB = ''

# Настоящая DLL для телефона. Каких системных функций в Windows Phone 8.1 нет, видно только при компоновке.
$msbuild = "$pf\MSBuild\14.0\Bin\MSBuild.exe"
foreach ($platform in 'ARM', 'Win32') {
    $folder = "$Out\component-$platform"
    New-Item -ItemType Directory -Force $folder | Out-Null
    $log = & $msbuild "$PSScriptRoot\component\Probe.vcxproj" /nologo /v:n /p:Configuration=Release "/p:Platform=$platform" /p:VisualStudioVersion=14.0 `
        "/p:MbedTls=$Source" "/p:OutDir=$folder\" "/p:IntDir=$folder\obj\" 2>&1 | ForEach-Object { "$_" }
    $code = $LASTEXITCODE
    $errors = @($log | Where-Object { $_ -match ': (fatal )?error ' } | Sort-Object -Unique)
    "=== Компонент ${platform}: код $code, ошибок $($errors.Count)"
    $errors | Select-Object -First 40 | ForEach-Object { '  ' + $_.Replace($Source, '') }
    if ($code -ne 0) { $log | Where-Object { $_ -match '\\(CL|link)\.exe ' } | ForEach-Object { '  ' + $_.Trim() } | Select-Object -First 3 }
    @($log | Where-Object { $_ -match ': warning ' } | Sort-Object -Unique) | Select-Object -First 15 | ForEach-Object { '  ' + $_.Trim().Replace($Source, '') }
    $results = @(Get-ChildItem $folder -Recurse -Include *.dll, *.winmd)
    $results | ForEach-Object { "  $($_.FullName) $($_.Length)" }
    # Что внутри: процессор, признак приложения из магазина и системные функции, которые берёт библиотека.
    $env:PATH = "$vc\bin;$systemPath"
    foreach ($dll in $results | Where-Object Extension -eq '.dll') {
        & "$vc\bin\link.exe" /dump /nologo /headers $dll.FullName | Where-Object { $_ -match 'machine \(|App Container|subsystem' } | ForEach-Object { '  ' + $_.Trim() }
        & "$vc\bin\link.exe" /dump /nologo /imports $dll.FullName | Where-Object { $_ -match '^\s+\S+\.dll$|^\s+[0-9A-F]+ [A-Za-z_]\w+$' } |
            ForEach-Object { $_.Trim() -replace '^[0-9A-F]+ ', '' } | Join-String -Separator ' ' -OutputPrefix '  '
    }
    $env:PATH = $systemPath
    if ($code -ne 0 -or -not ($results | Where-Object Extension -eq '.dll')) {
        $log | Select-Object -Last 25
        $failed += "компонент $platform"
    }
}
if ($failed) { throw "Не вышло: $($failed -join ', ')" }
'Собралось всё, проверки прошли'
$global:LASTEXITCODE = 0
