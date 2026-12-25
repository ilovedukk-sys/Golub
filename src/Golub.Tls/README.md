# Golub.Tls

[По-русски](#по-русски) · [In English](#in-english)

## По-русски

TLS 1.2 и 1.3 для приложений Windows Phone 8.1 (WinRT/XAML). Сама система знает TLS не новее 1.2 и давно не обновляет
корневые сертификаты, поэтому многие сайты на ней не открываются. Внутри — [Mbed TLS](https://github.com/Mbed-TLS/mbedtls) 4.1.

```csharp
var http = new HttpClient(new TlsHttpHandler(PhoneTls.Platform)); // один на всё приложение
using (var response = await http.GetAsync("https://example.com/"))
{
    var text = await response.Content.ReadAsStringAsync();
    var tls = TlsHttpHandler.ConnectionOf(response);
    Debug.WriteLine($"{tls.Version}, {tls.CipherSuite}, {tls.HandshakeTime.TotalMilliseconds} мс");
}
```

Не HTTP? `new TlsClient(PhoneTls.Platform).ConnectAsync("example.com", 993)` вернёт обычный `Stream`.

**Что умеет**
- TLS 1.2 и 1.3, шифры AES-GCM и ChaCha20-Poly1305, SNI, ALPN, таймауты и отмена.
- `TlsHttpHandler`: HTTP/1.1, chunked, gzip, переходы, повторное использование соединений.
- Цепочка сертификатов, имя сервера и срок проверяются всегда. Отключить проверку нельзя: такой настройки нет.
- Корневые сертификаты Mozilla вложены в библиотеку. Свой набор задаёт `TlsOptions.Roots`.
- Случайные числа берутся только у системы.

**Ошибки.** `TlsClient` бросает `TlsException`, а `HttpClient` — `HttpRequestException`, внутри которого лежит `TlsException`. Причина —
в свойстве `Error`: `UntrustedCertificate`, `WrongHost`, `CertificateExpired`, `Timeout` и другие. Если `CertificateExpired` или
`CertificateNotYetValid` приходят от всех сайтов сразу, на телефоне неверные часы.

**Назовите своё приложение:** `http.DefaultRequestHeaders.UserAgent.ParseAdd("MyApp/1.0")`. Без этого некоторые сайты, например Википедия, отвечают 403.

**Скорость.** На Lumia 435, одном из самых слабых телефонов, рукопожатие TLS 1.3 заняло около 220 мс, загрузка шла со скоростью 4,6 МБ/с.

**Чего нет**
- Отозванные сертификаты не распознаются.
- Старые шифры (CBC), TLS 1.0 и 1.1, сертификаты с подписью SHA-1 не поддерживаются намеренно.
- Если сервер TLS 1.3 решит сменить ключи посреди соединения, оно оборвётся: Mbed TLS этого не умеет.
- Нет HTTP/2, адресов `http://`, прокси и хранилища cookie. Заголовки `Set-Cookie` доступны в ответе.
- Имена не латиницей передавайте в виде Punycode: `xn--…`.

**Установка.** На nuget.org пакета пока нет. Возьмите `Golub.Tls.*.nupkg` из GitHub Actions («Golub.Tls» → последний запуск →
`golub-tls-nuget`) и укажите папку с ним как источник пакетов в Visual Studio 2015. В проекте выберите платформу ARM или x86, но не
Any CPU: ядро библиотеки написано на C. Приложению нужно право `internetClientServer`.

**Обновление корневых сертификатов:** `python3 tools/tls/update_roots.py`, затем новая сборка.

**Сборка.** Тесты на компьютере: `python3 tools/tls/build_core.py && dotnet test --project tests/Golub.Tls.Tests`. Пакет и приложение-пример:
`powershell -File tools/tls/pack.ps1`, нужны [инструменты Windows Phone 8.1](../../README.md#приложение-для-телефона).

**Лицензия** — [MIT](LICENSE). Mbed TLS — Apache-2.0, набор корневых сертификатов — MPL-2.0. Их условия — в
[THIRD-PARTY.txt](THIRD-PARTY.txt): приложите его к своему приложению.

## In English

TLS 1.2 and 1.3 for Windows Phone 8.1 (WinRT/XAML) apps. The system itself knows nothing newer than TLS 1.2 and has not updated its root
certificates for years, so many sites do not open there. [Mbed TLS](https://github.com/Mbed-TLS/mbedtls) 4.1 is inside.

```csharp
var http = new HttpClient(new TlsHttpHandler(PhoneTls.Platform)); // one for the whole app
using (var response = await http.GetAsync("https://example.com/"))
{
    var text = await response.Content.ReadAsStringAsync();
    var tls = TlsHttpHandler.ConnectionOf(response);
    Debug.WriteLine($"{tls.Version}, {tls.CipherSuite}, {tls.HandshakeTime.TotalMilliseconds} ms");
}
```

Not HTTP? `new TlsClient(PhoneTls.Platform).ConnectAsync("example.com", 993)` returns an ordinary `Stream`.

**Features**
- TLS 1.2 and 1.3, AES-GCM and ChaCha20-Poly1305, SNI, ALPN, timeouts and cancellation.
- `TlsHttpHandler`: HTTP/1.1, chunked, gzip, redirects, connection reuse.
- The certificate chain, the host name and the validity period are always checked. There is no option to turn this off.
- Mozilla root certificates are built in. `TlsOptions.Roots` replaces them.
- Random numbers come only from the system.

**Errors.** `TlsClient` throws `TlsException`; `HttpClient` throws `HttpRequestException` with a `TlsException` inside. The reason is in `Error`:
`UntrustedCertificate`, `WrongHost`, `CertificateExpired`, `Timeout` and so on. If every site gives `CertificateExpired` or
`CertificateNotYetValid`, the clock of the phone is wrong.

**Introduce your app:** `http.DefaultRequestHeaders.UserAgent.ParseAdd("MyApp/1.0")`. Without it some sites, such as Wikipedia, answer 403.

**Speed.** On a Lumia 435, one of the slowest phones, a TLS 1.3 handshake took about 220 ms, and downloads ran at 4.6 MB/s.

**Not supported**
- Revoked certificates are not detected.
- Old ciphers (CBC), TLS 1.0 and 1.1 and certificates signed with SHA-1 are left out on purpose.
- If a TLS 1.3 server changes its keys during a connection, the connection breaks: Mbed TLS cannot do that.
- No HTTP/2, no `http://` addresses, no proxies, no cookie store. `Set-Cookie` headers are available in the response.
- Write host names with non-Latin letters in Punycode: `xn--…`.

**Installation.** The package is not on nuget.org yet. Take `Golub.Tls.*.nupkg` from GitHub Actions ("Golub.Tls" → the latest run →
`golub-tls-nuget`) and add its folder as a package source in Visual Studio 2015. Choose ARM or x86 as the platform, not Any CPU: the core of
the library is written in C. The app needs the `internetClientServer` capability.

**Updating the root certificates:** `python3 tools/tls/update_roots.py`, then rebuild.

**Building.** Tests on a PC: `python3 tools/tls/build_core.py && dotnet test --project tests/Golub.Tls.Tests`. The package and the sample app:
`powershell -File tools/tls/pack.ps1`; it needs the Windows Phone 8.1 tools, which `tools/phone/install.ps1` installs.

**License:** [MIT](LICENSE). Mbed TLS is under Apache-2.0 and the root certificates under MPL-2.0. Their terms are in
[THIRD-PARTY.txt](THIRD-PARTY.txt), and you should ship it with your app.
