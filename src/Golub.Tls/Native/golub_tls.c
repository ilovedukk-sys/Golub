#include "golub_tls.h"

#include "mbedtls/error.h"
#include "mbedtls/ssl.h"
#include "mbedtls/threading.h"
#include "mbedtls/x509_crt.h"
#include "psa/crypto.h"

#include <stdlib.h>
#include <string.h>

#define MAX_PROTOCOLS 4
#define MAX_PROTOCOL_LIST 64

/* Самая длинная запись TLS: 16 КБ данных, а с ними заголовок и проверочный код. */
#define OUTPUT_SIZE (17 * 1024)
#define INPUT_SIZE (16 * 1024)

struct golub_tls_client {
    mbedtls_ssl_config config;
    mbedtls_x509_crt roots;
    int roots_count;
    int roots_skipped;
    char protocol_list[MAX_PROTOCOL_LIST];
    const char *protocols[MAX_PROTOCOLS + 1];
};

struct golub_tls_session {
    mbedtls_ssl_context ssl;
    int error; /* после ошибки соединение не оживает */
    int is_input_ended;
    size_t input_start;
    size_t input_end;
    size_t output_start;
    size_t output_end;
    uint8_t input[INPUT_SIZE];
    uint8_t output[OUTPUT_SIZE];
};

/* --- Запуск Mbed TLS: один раз на всю программу --- */

static int start_result = PSA_ERROR_BAD_STATE;

#ifdef _WIN32
#include <windows.h>

static int mutex_init(mbedtls_platform_mutex_t *m) { return InitializeCriticalSectionEx(m, 0, 0) ? 0 : MBEDTLS_ERR_THREADING_USAGE_ERROR; }
static void mutex_free(mbedtls_platform_mutex_t *m) { DeleteCriticalSection(m); }
static int mutex_lock(mbedtls_platform_mutex_t *m) { EnterCriticalSection(m); return 0; }
static int mutex_unlock(mbedtls_platform_mutex_t *m) { LeaveCriticalSection(m); return 0; }
static int cond_init(mbedtls_platform_condition_variable_t *c) { InitializeConditionVariable(c); return 0; }
static void cond_free(mbedtls_platform_condition_variable_t *c) { (void) c; }
static int cond_signal(mbedtls_platform_condition_variable_t *c) { WakeConditionVariable(c); return 0; }
static int cond_broadcast(mbedtls_platform_condition_variable_t *c) { WakeAllConditionVariable(c); return 0; }
static int cond_wait(mbedtls_platform_condition_variable_t *c, mbedtls_platform_mutex_t *m)
{
    return SleepConditionVariableCS(c, m, INFINITE) ? 0 : MBEDTLS_ERR_THREADING_USAGE_ERROR;
}

static INIT_ONCE start_once = INIT_ONCE_STATIC_INIT;

static BOOL CALLBACK start_library(PINIT_ONCE once, PVOID parameter, PVOID *context)
{
    (void) once;
    (void) parameter;
    (void) context;
    mbedtls_threading_set_alt(mutex_init, mutex_free, mutex_lock, mutex_unlock,
                              cond_init, cond_free, cond_signal, cond_broadcast, cond_wait);
    start_result = psa_crypto_init();
    return TRUE;
}

static int start(void)
{
    InitOnceExecuteOnce(&start_once, start_library, NULL, NULL);
    return start_result;
}
#else
#include <pthread.h>

static pthread_once_t start_once = PTHREAD_ONCE_INIT;

static void start_library(void)
{
    start_result = psa_crypto_init();
}

static int start(void)
{
    pthread_once(&start_once, start_library);
    return start_result;
}
#endif

/* Mbed TLS берёт отсюда все случайные числа: своего генератора у неё в этой сборке нет. */
psa_status_t mbedtls_psa_external_get_random(mbedtls_psa_external_random_context_t *context,
                                             uint8_t *output, size_t output_size, size_t *output_length)
{
    (void) context;
    *output_length = 0;
    if (golub_tls_random(output, output_size) != 0) {
        return PSA_ERROR_INSUFFICIENT_ENTROPY;
    }
    *output_length = output_size;
    return PSA_SUCCESS;
}

/* --- Общее для всех соединений --- */

static int read_roots(golub_tls_client *client, const uint8_t *roots, size_t length)
{
    const mbedtls_x509_crt *root;
    int result;
    /* Разбор PEM требует, чтобы текст кончался нулём. */
    uint8_t *text = malloc(length + 1);
    if (text == NULL) {
        return MBEDTLS_ERR_X509_ALLOC_FAILED;
    }
    memcpy(text, roots, length);
    text[length] = 0;
    result = mbedtls_x509_crt_parse(&client->roots, text, length + 1);
    free(text);
    if (result < 0) {
        return result;
    }
    client->roots_skipped = result;
    for (root = &client->roots; root != NULL && root->raw.p != NULL; root = root->next) {
        client->roots_count++;
    }
    return client->roots_count > 0 ? 0 : MBEDTLS_ERR_X509_CERT_UNKNOWN_FORMAT;
}

static int read_protocols(golub_tls_client *client, const char *protocols)
{
    int count = 0;
    size_t length;
    char *at = client->protocol_list;
    if (protocols == NULL || *protocols == 0) {
        return 0;
    }
    length = strlen(protocols);
    if (length >= MAX_PROTOCOL_LIST) {
        return MBEDTLS_ERR_SSL_BAD_INPUT_DATA;
    }
    memcpy(at, protocols, length + 1);
    while (at != NULL) {
        char *comma = strchr(at, ',');
        if (count == MAX_PROTOCOLS) {
            return MBEDTLS_ERR_SSL_BAD_INPUT_DATA;
        }
        client->protocols[count++] = at;
        if (comma != NULL) {
            *comma++ = 0;
        }
        at = comma;
    }
    return mbedtls_ssl_conf_alpn_protocols(&client->config, client->protocols);
}

int golub_tls_client_create(const uint8_t *roots, size_t length, const char *protocols, golub_tls_client **result)
{
    golub_tls_client *client;
    int code = start();
    *result = NULL;
    if (code != PSA_SUCCESS) {
        return code;
    }
    client = calloc(1, sizeof(*client));
    if (client == NULL) {
        return MBEDTLS_ERR_SSL_ALLOC_FAILED;
    }
    mbedtls_ssl_config_init(&client->config);
    mbedtls_x509_crt_init(&client->roots);
    code = read_roots(client, roots, length);
    if (code == 0) {
        code = mbedtls_ssl_config_defaults(&client->config, MBEDTLS_SSL_IS_CLIENT, MBEDTLS_SSL_TRANSPORT_STREAM, MBEDTLS_SSL_PRESET_DEFAULT);
    }
    if (code == 0) {
        code = read_protocols(client, protocols);
    }
    if (code != 0) {
        golub_tls_client_free(client);
        return code;
    }
    /* Проверка сертификата обязательна, и выключить её нельзя: такой настройки намеренно нет. */
    mbedtls_ssl_conf_authmode(&client->config, MBEDTLS_SSL_VERIFY_REQUIRED);
    mbedtls_ssl_conf_ca_chain(&client->config, &client->roots, NULL);
    *result = client;
    return 0;
}

void golub_tls_client_free(golub_tls_client *client)
{
    if (client == NULL) {
        return;
    }
    mbedtls_ssl_config_free(&client->config);
    mbedtls_x509_crt_free(&client->roots);
    free(client);
}

int golub_tls_client_roots(const golub_tls_client *client, int *skipped)
{
    if (skipped != NULL) {
        *skipped = client->roots_skipped;
    }
    return client->roots_count;
}

/* --- Обмен с сервером через память --- */

static int send_output(void *context, const unsigned char *data, size_t length)
{
    golub_tls_session *session = context;
    size_t room = OUTPUT_SIZE - session->output_end;
    if (room == 0) {
        return MBEDTLS_ERR_SSL_WANT_WRITE;
    }
    if (length > room) {
        length = room;
    }
    memcpy(session->output + session->output_end, data, length);
    session->output_end += length;
    return (int) length;
}

static int receive_input(void *context, unsigned char *data, size_t size)
{
    golub_tls_session *session = context;
    size_t ready = session->input_end - session->input_start;
    if (ready == 0) {
        return session->is_input_ended ? 0 : MBEDTLS_ERR_SSL_WANT_READ;
    }
    if (size > ready) {
        size = ready;
    }
    memcpy(data, session->input + session->input_start, size);
    session->input_start += size;
    return (int) size;
}

int golub_tls_feed(golub_tls_session *session, const uint8_t *data, size_t length)
{
    size_t room;
    if (length == 0) {
        session->is_input_ended = 1;
        return 0;
    }
    if (session->input_start > 0) {
        session->input_end -= session->input_start;
        memmove(session->input, session->input + session->input_start, session->input_end);
        session->input_start = 0;
    }
    room = INPUT_SIZE - session->input_end;
    if (length > room) {
        length = room;
    }
    memcpy(session->input + session->input_end, data, length);
    session->input_end += length;
    return (int) length;
}

int golub_tls_take(golub_tls_session *session, uint8_t *data, size_t size)
{
    size_t ready = session->output_end - session->output_start;
    if (size > ready) {
        size = ready;
    }
    memcpy(data, session->output + session->output_start, size);
    session->output_start += size;
    if (session->output_start == session->output_end) {
        session->output_start = session->output_end = 0;
    }
    return (int) size;
}

/* --- Соединение --- */

int golub_tls_session_create(golub_tls_client *client, const char *host, golub_tls_session **result)
{
    int code;
    golub_tls_session *session;
    *result = NULL;
    /* Без имени Mbed TLS не стала бы сверять его с сертификатом. */
    if (host == NULL || *host == 0) {
        return MBEDTLS_ERR_SSL_BAD_INPUT_DATA;
    }
    session = calloc(1, sizeof(*session));
    if (session == NULL) {
        return MBEDTLS_ERR_SSL_ALLOC_FAILED;
    }
    mbedtls_ssl_init(&session->ssl);
    code = mbedtls_ssl_setup(&session->ssl, &client->config);
    if (code == 0) {
        code = mbedtls_ssl_set_hostname(&session->ssl, host);
    }
    if (code != 0) {
        golub_tls_session_free(session);
        return code;
    }
    mbedtls_ssl_set_bio(&session->ssl, session, send_output, receive_input, NULL);
    *result = session;
    return 0;
}

void golub_tls_session_free(golub_tls_session *session)
{
    if (session == NULL) {
        return;
    }
    mbedtls_ssl_free(&session->ssl);
    free(session);
}

/* Переводит коды Mbed TLS в наши и запоминает ошибку. */
static int finish(golub_tls_session *session, int code)
{
    if (code >= 0) {
        return code;
    }
    if (code == MBEDTLS_ERR_SSL_WANT_READ) {
        return GOLUB_TLS_WANT_READ;
    }
    if (code == MBEDTLS_ERR_SSL_WANT_WRITE) {
        return GOLUB_TLS_WANT_WRITE;
    }
    if (code == MBEDTLS_ERR_SSL_PEER_CLOSE_NOTIFY) {
        code = GOLUB_TLS_CLOSED;
    } else if (code == MBEDTLS_ERR_SSL_CONN_EOF) {
        code = GOLUB_TLS_TRUNCATED;
    }
    session->error = code;
    return code;
}

int golub_tls_handshake(golub_tls_session *session)
{
    return session->error != 0 ? session->error : finish(session, mbedtls_ssl_handshake(&session->ssl));
}

int golub_tls_read(golub_tls_session *session, uint8_t *data, size_t size)
{
    int code;
    if (session->error != 0) {
        return session->error;
    }
    /* До конца рукопожатия read начал бы его сам, и ошибки сертификата выглядели бы ошибками чтения. */
    if (size == 0 || !mbedtls_ssl_is_handshake_over(&session->ssl)) {
        return MBEDTLS_ERR_SSL_BAD_INPUT_DATA;
    }
    code = mbedtls_ssl_read(&session->ssl, data, size);
    /* Ноль здесь — не честный конец, а обрыв связи: о конце сервер сообщает отдельно. */
    return finish(session, code == 0 ? MBEDTLS_ERR_SSL_CONN_EOF : code);
}

int golub_tls_write(golub_tls_session *session, const uint8_t *data, size_t length)
{
    /* Сервер, который закончил передавать, может ещё принимать. */
    if (session->error != 0 && session->error != GOLUB_TLS_CLOSED) {
        return session->error;
    }
    if (length == 0 || !mbedtls_ssl_is_handshake_over(&session->ssl)) {
        return MBEDTLS_ERR_SSL_BAD_INPUT_DATA;
    }
    return finish(session, mbedtls_ssl_write(&session->ssl, data, length));
}

int golub_tls_close(golub_tls_session *session)
{
    int code;
    if ((session->error != 0 && session->error != GOLUB_TLS_CLOSED) || !mbedtls_ssl_is_handshake_over(&session->ssl)) {
        return 0;
    }
    code = mbedtls_ssl_close_notify(&session->ssl);
    return code == MBEDTLS_ERR_SSL_WANT_WRITE ? GOLUB_TLS_WANT_WRITE : code;
}

/* --- Сведения --- */

const char *golub_tls_version(const golub_tls_session *session)
{
    return mbedtls_ssl_get_version(&session->ssl);
}

const char *golub_tls_cipher(const golub_tls_session *session)
{
    return mbedtls_ssl_get_ciphersuite(&session->ssl);
}

const char *golub_tls_protocol(const golub_tls_session *session)
{
    return mbedtls_ssl_get_alpn_protocol(&session->ssl);
}

int golub_tls_certificate_problem(const golub_tls_session *session)
{
    uint32_t flags = mbedtls_ssl_get_verify_result(&session->ssl);
    if (flags == 0 || flags == (uint32_t) -1) { /* -1: до проверки дело не дошло */
        return GOLUB_TLS_CERTIFICATE_OK;
    }
    if (flags & MBEDTLS_X509_BADCERT_NOT_TRUSTED) {
        return GOLUB_TLS_CERTIFICATE_UNTRUSTED;
    }
    if (flags & MBEDTLS_X509_BADCERT_CN_MISMATCH) {
        return GOLUB_TLS_CERTIFICATE_WRONG_HOST;
    }
    if (flags & MBEDTLS_X509_BADCERT_EXPIRED) {
        return GOLUB_TLS_CERTIFICATE_EXPIRED;
    }
    if (flags & MBEDTLS_X509_BADCERT_FUTURE) {
        return GOLUB_TLS_CERTIFICATE_NOT_YET_VALID;
    }
    return GOLUB_TLS_CERTIFICATE_BAD;
}

void golub_tls_describe(int code, char *text, size_t size)
{
    const char *own = code == GOLUB_TLS_WANT_READ ? "waiting for data from the server"
        : code == GOLUB_TLS_WANT_WRITE ? "waiting for data to be sent"
        : code == GOLUB_TLS_CLOSED ? "the server closed the connection"
        : code == GOLUB_TLS_TRUNCATED ? "the connection was cut off" : NULL;
    size_t length;
    if (size == 0) {
        return;
    }
    if (own == NULL) {
        mbedtls_strerror(code, text, size);
        return;
    }
    length = strlen(own);
    if (length >= size) {
        length = size - 1;
    }
    memcpy(text, own, length);
    text[length] = 0;
}
