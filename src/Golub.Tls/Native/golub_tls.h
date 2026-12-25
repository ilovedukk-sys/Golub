/* Ядро Golub.Tls: клиент TLS 1.2 и 1.3 поверх Mbed TLS. О сокетах и телефоне оно ничего не знает: зашифрованные данные ему
 * передают и забирают у него, поэтому вся работа проверяется на компьютере.
 *
 * Как пользоваться: вызвать действие (handshake, read, write, close); забрать всё из take и отправить серверу; если действие
 * вернуло WANT_READ, получить данные от сервера, отдать их в feed и повторить; если WANT_WRITE — просто повторить.
 *
 * Одним соединением сразу из нескольких потоков пользоваться нельзя, разными — можно. */
#ifndef GOLUB_TLS_H
#define GOLUB_TLS_H

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* Отдельной библиотекой ядро собирается только для проверок на компьютере. */
#if defined(GOLUB_TLS_PC) && defined(_WIN32)
#define GOLUB_TLS_API __declspec(dllexport)
#else
#define GOLUB_TLS_API
#endif

/* Коды ниже нуля. Все остальные отрицательные — ошибки Mbed TLS, после них соединением пользоваться больше нельзя. */
enum {
    GOLUB_TLS_WANT_READ = -1,
    GOLUB_TLS_WANT_WRITE = -2,
    GOLUB_TLS_CLOSED = -3,    /* сервер закончил передачу, как положено */
    GOLUB_TLS_TRUNCATED = -4, /* связь оборвалась: сервер мог ещё не всё передать, или передачу кто-то оборвал нарочно */
};

/* Что не так с сертификатом. Если причин несколько, называется самая важная. */
enum {
    GOLUB_TLS_CERTIFICATE_OK = 0,
    GOLUB_TLS_CERTIFICATE_UNTRUSTED = 1,
    GOLUB_TLS_CERTIFICATE_WRONG_HOST = 2,
    GOLUB_TLS_CERTIFICATE_EXPIRED = 3,
    GOLUB_TLS_CERTIFICATE_NOT_YET_VALID = 4,
    GOLUB_TLS_CERTIFICATE_BAD = 5, /* слабый ключ или хеш, не то назначение */
};

typedef struct golub_tls_client golub_tls_client;
typedef struct golub_tls_session golub_tls_session;

/* Корневые сертификаты и настройки, общие для всех соединений. Должен жить дольше любого из них.
 * roots — файл PEM; protocols — список для ALPN через запятую, например "http/1.1", или пустая строка. */
GOLUB_TLS_API int golub_tls_client_create(const uint8_t *roots, size_t length, const char *protocols, golub_tls_client **client);
GOLUB_TLS_API void golub_tls_client_free(golub_tls_client *client);

/* Сколько корневых сертификатов прочитано и сколько прочитать не удалось. */
GOLUB_TLS_API int golub_tls_client_roots(const golub_tls_client *client, int *skipped);

/* host — имя сервера латиницей: оно и отправляется серверу, и сверяется с сертификатом. */
GOLUB_TLS_API int golub_tls_session_create(golub_tls_client *client, const char *host, golub_tls_session **session);
GOLUB_TLS_API void golub_tls_session_free(golub_tls_session *session);

/* 0 — соединение установлено, и сертификат проверен. */
GOLUB_TLS_API int golub_tls_handshake(golub_tls_session *session);

/* Сколько байт прочитано или записано. После WANT_READ и WANT_WRITE запись повторяют с теми же данными. */
GOLUB_TLS_API int golub_tls_read(golub_tls_session *session, uint8_t *data, size_t size);
GOLUB_TLS_API int golub_tls_write(golub_tls_session *session, const uint8_t *data, size_t length);

/* Сообщает серверу, что данных больше не будет. */
GOLUB_TLS_API int golub_tls_close(golub_tls_session *session);

/* Отдаёт ядру данные от сервера; length == 0 — связь закончилась. Возвращает, сколько принято: остаток передают ещё раз. */
GOLUB_TLS_API int golub_tls_feed(golub_tls_session *session, const uint8_t *data, size_t length);

/* Забирает данные для сервера. 0 — отправлять нечего. */
GOLUB_TLS_API int golub_tls_take(golub_tls_session *session, uint8_t *data, size_t size);

/* Сведения о соединении. Строки живут, пока живо соединение; protocol может быть NULL. */
GOLUB_TLS_API const char *golub_tls_version(const golub_tls_session *session);
GOLUB_TLS_API const char *golub_tls_cipher(const golub_tls_session *session);
GOLUB_TLS_API const char *golub_tls_protocol(const golub_tls_session *session);
GOLUB_TLS_API int golub_tls_certificate_problem(const golub_tls_session *session);

/* Описание кода ошибки по-английски, для журнала. */
GOLUB_TLS_API void golub_tls_describe(int code, char *text, size_t size);

/* Это даёт платформа: криптографически стойкие случайные числа системы. 0 — успех. */
int golub_tls_random(uint8_t *data, size_t length);

#ifdef __cplusplus
}
#endif

#endif
