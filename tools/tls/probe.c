/* Проверка собранной Mbed TLS на компьютере: встроенные проверки криптографии и настоящее соединение.
 *   probe selftest
 *   probe connect <адрес> <порт> <имя> <файл корневых сертификатов>
 * Это инструмент для пробы сборки, в библиотеку он не входит. */
#define MBEDTLS_DECLARE_PRIVATE_IDENTIFIERS /* встроенные проверки не входят в открытый API */
#include "mbedtls/build_info.h"
#include "mbedtls/net_sockets.h"
#include "mbedtls/ssl.h"
#include "mbedtls/threading.h"
#include "mbedtls/x509_crt.h"
#include "mbedtls/error.h"
#include "mbedtls/version.h"
#include "psa/crypto.h"

#include "mbedtls/private/aes.h"
#include "mbedtls/private/bignum.h"
#include "mbedtls/private/chacha20.h"
#include "mbedtls/private/chachapoly.h"
#include "mbedtls/private/ecp.h"
#include "mbedtls/private/gcm.h"
#include "mbedtls/private/poly1305.h"
#include "mbedtls/private/sha256.h"
#include "mbedtls/private/sha512.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
#include <windows.h>
#include <bcrypt.h>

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

static void start_threads(void)
{
    mbedtls_threading_set_alt(mutex_init, mutex_free, mutex_lock, mutex_unlock,
                              cond_init, cond_free, cond_signal, cond_broadcast, cond_wait);
}

static int system_random(unsigned char *output, size_t size)
{
    return BCryptGenRandom(NULL, output, (ULONG) size, BCRYPT_USE_SYSTEM_PREFERRED_RNG) == 0;
}
#else
#include <sys/random.h>

static void start_threads(void)
{
}

static int system_random(unsigned char *output, size_t size)
{
    while (size > 0) {
        ssize_t got = getrandom(output, size, 0);
        if (got <= 0) {
            return 0;
        }
        output += got;
        size -= (size_t) got;
    }
    return 1;
}
#endif

psa_status_t mbedtls_psa_external_get_random(mbedtls_psa_external_random_context_t *context,
                                             uint8_t *output, size_t output_size, size_t *output_length)
{
    (void) context;
    if (!system_random(output, output_size)) {
        return PSA_ERROR_INSUFFICIENT_ENTROPY;
    }
    *output_length = output_size;
    return PSA_SUCCESS;
}

#ifdef GOLUB_TLS_SELF_TEST
static int self_test(void)
{
    static const struct { const char *name; int (*run)(int); } tests[] = {
        { "AES", mbedtls_aes_self_test }, { "GCM", mbedtls_gcm_self_test },
        { "ChaCha20", mbedtls_chacha20_self_test }, { "Poly1305", mbedtls_poly1305_self_test },
        { "ChaCha20-Poly1305", mbedtls_chachapoly_self_test }, { "SHA-256", mbedtls_sha256_self_test },
        { "SHA-384", mbedtls_sha384_self_test }, { "SHA-512", mbedtls_sha512_self_test },
        { "MPI", mbedtls_mpi_self_test }, { "ECP", mbedtls_ecp_self_test },
    };
    size_t i;
    int failed = 0;
    for (i = 0; i < sizeof(tests) / sizeof(tests[0]); i++) {
        int bad = tests[i].run(0) != 0;
        printf("%-18s %s\n", tests[i].name, bad ? "FAILED" : "ok");
        failed |= bad;
    }
    return failed;
}
#endif

static int fail(const char *what, int code)
{
    char text[128];
    mbedtls_strerror(code, text, sizeof(text));
    printf("%s: -0x%04x %s\n", what, (unsigned) -code, text);
    return 1;
}

static int connect_to(const char *address, const char *port, const char *name, const char *roots_file)
{
    static const char *protocols[] = { "http/1.1", NULL };
    static unsigned char roots_text[1 << 20];
    unsigned char answer[256];
    char request[512];
    mbedtls_net_context net;
    mbedtls_ssl_context ssl;
    mbedtls_ssl_config config;
    mbedtls_x509_crt roots;
    size_t length;
    int ret;
    FILE *file = fopen(roots_file, "rb");
    if (file == NULL) {
        return fail("roots", MBEDTLS_ERR_X509_FILE_IO_ERROR);
    }
    length = fread(roots_text, 1, sizeof(roots_text) - 1, file);
    fclose(file);

    mbedtls_net_init(&net);
    mbedtls_ssl_init(&ssl);
    mbedtls_ssl_config_init(&config);
    mbedtls_x509_crt_init(&roots);
    if ((ret = mbedtls_x509_crt_parse(&roots, roots_text, length + 1)) < 0) {
        return fail("roots", ret);
    }
    if ((ret = mbedtls_net_connect(&net, address, port, MBEDTLS_NET_PROTO_TCP)) != 0) {
        return fail("connect", ret);
    }
    if ((ret = mbedtls_ssl_config_defaults(&config, MBEDTLS_SSL_IS_CLIENT, MBEDTLS_SSL_TRANSPORT_STREAM, MBEDTLS_SSL_PRESET_DEFAULT)) != 0) {
        return fail("config", ret);
    }
    mbedtls_ssl_conf_authmode(&config, MBEDTLS_SSL_VERIFY_REQUIRED);
    mbedtls_ssl_conf_ca_chain(&config, &roots, NULL);
    if ((ret = mbedtls_ssl_conf_alpn_protocols(&config, protocols)) != 0 ||
        (ret = mbedtls_ssl_setup(&ssl, &config)) != 0 || (ret = mbedtls_ssl_set_hostname(&ssl, name)) != 0) {
        return fail("setup", ret);
    }
    mbedtls_ssl_set_bio(&ssl, &net, mbedtls_net_send, mbedtls_net_recv, NULL);
    while ((ret = mbedtls_ssl_handshake(&ssl)) != 0) {
        if (ret != MBEDTLS_ERR_SSL_WANT_READ && ret != MBEDTLS_ERR_SSL_WANT_WRITE) {
            uint32_t flags = mbedtls_ssl_get_verify_result(&ssl);
            if (flags != 0 && flags != (uint32_t) -1) { /* -1: до проверки сертификата дело не дошло */
                char reason[256];
                mbedtls_x509_crt_verify_info(reason, sizeof(reason), "  ", flags);
                printf("%s", reason);
            }
            return fail("handshake", ret);
        }
    }
    printf("%s %s, ALPN %s\n", mbedtls_ssl_get_version(&ssl), mbedtls_ssl_get_ciphersuite(&ssl),
           mbedtls_ssl_get_alpn_protocol(&ssl) != NULL ? mbedtls_ssl_get_alpn_protocol(&ssl) : "-");

    strcpy(request, "GET / HTTP/1.1\r\nHost: ");
    strcat(request, name);
    strcat(request, "\r\nConnection: close\r\n\r\n");
    if ((ret = mbedtls_ssl_write(&ssl, (const unsigned char *) request, strlen(request))) < 0) {
        return fail("write", ret);
    }
    do {
        ret = mbedtls_ssl_read(&ssl, answer, sizeof(answer) - 1);
    } while (ret == MBEDTLS_ERR_SSL_WANT_READ || ret == MBEDTLS_ERR_SSL_RECEIVED_NEW_SESSION_TICKET);
    if (ret < 0) {
        return fail("read", ret);
    }
    answer[ret] = 0;
    answer[strcspn((char *) answer, "\r\n")] = 0;
    printf("%s\n", (char *) answer);
    mbedtls_ssl_close_notify(&ssl);
    mbedtls_net_free(&net);
    mbedtls_ssl_free(&ssl);
    mbedtls_ssl_config_free(&config);
    mbedtls_x509_crt_free(&roots);
    return 0;
}

int main(int argc, char **argv)
{
    psa_status_t status;
    start_threads();
    status = psa_crypto_init();
    if (status != PSA_SUCCESS) {
        return fail("psa_crypto_init", status);
    }
#ifdef GOLUB_TLS_SELF_TEST
    if (argc == 2 && strcmp(argv[1], "selftest") == 0) {
        printf("%s\n", MBEDTLS_VERSION_STRING_FULL);
        return self_test();
    }
#endif
    if (argc == 6 && strcmp(argv[1], "connect") == 0) {
        return connect_to(argv[2], argv[3], argv[4], argv[5]);
    }
    printf("probe selftest | probe connect <address> <port> <name> <roots.pem>\n");
    return 2;
}
