/* Проверка ядра Golub.Tls на компьютере: встроенные проверки криптографии и настоящее соединение через обычный сокет.
 *   probe selftest
 *   probe connect <адрес IPv4> <порт> <имя> <файл корневых сертификатов>
 * Данные передаются ядру кусками случайной длины, часто по одному байту: так проверяется, что оно переживает любую нарезку. */
#include "golub_tls.h"

#define MBEDTLS_DECLARE_PRIVATE_IDENTIFIERS /* встроенные проверки не входят в открытый API */
#include "mbedtls/build_info.h"
#include "mbedtls/version.h"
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
#include <winsock2.h>
#define close closesocket
#else
#include <arpa/inet.h>
#include <netinet/in.h>
#include <sys/socket.h>
#include <unistd.h>
typedef int SOCKET;
#endif

static int self_test(void)
{
#ifdef GOLUB_TLS_SELF_TEST
    static const struct { const char *name; int (*run)(int); } tests[] = {
        { "AES", mbedtls_aes_self_test }, { "GCM", mbedtls_gcm_self_test },
        { "ChaCha20", mbedtls_chacha20_self_test }, { "Poly1305", mbedtls_poly1305_self_test },
        { "ChaCha20-Poly1305", mbedtls_chachapoly_self_test }, { "SHA-256", mbedtls_sha256_self_test },
        { "SHA-384", mbedtls_sha384_self_test }, { "SHA-512", mbedtls_sha512_self_test },
        { "MPI", mbedtls_mpi_self_test }, { "ECP", mbedtls_ecp_self_test },
    };
    size_t i;
    int failed = 0;
    printf("%s\n", MBEDTLS_VERSION_STRING_FULL);
    for (i = 0; i < sizeof(tests) / sizeof(tests[0]); i++) {
        int bad = tests[i].run(0) != 0;
        printf("%-18s %s\n", tests[i].name, bad ? "FAILED" : "ok");
        failed |= bad;
    }
    return failed;
#else
    printf("built without self-tests\n");
    return 1;
#endif
}

static int fail(const char *what, int code)
{
    char text[200];
    golub_tls_describe(code, text, sizeof(text));
    printf("%s: %d %s\n", what, code, text);
    return 1;
}

static size_t any_size(size_t max)
{
    size_t size = rand() % 4 == 0 ? 1 : 1 + (size_t) rand() % 1500;
    return size < max ? size : max;
}

static int send_all(SOCKET server, golub_tls_session *session)
{
    uint8_t data[2048];
    int ready;
    while ((ready = golub_tls_take(session, data, any_size(sizeof(data)))) > 0) {
        int sent = 0;
        while (sent < ready) {
            int part = (int) send(server, (const char *) data + sent, ready - sent, 0);
            if (part <= 0) {
                return -1;
            }
            sent += part;
        }
    }
    return 0;
}

static int receive_some(SOCKET server, golub_tls_session *session)
{
    uint8_t data[2048];
    int got = (int) recv(server, (char *) data, (int) any_size(sizeof(data)), 0);
    int fed = 0;
    if (got <= 0) {
        golub_tls_feed(session, data, 0);
        return 0;
    }
    while (fed < got) {
        fed += golub_tls_feed(session, data + fed, (size_t) (got - fed));
    }
    return 0;
}

enum action { HANDSHAKE, WRITE, READ, CLOSE };

static int run(SOCKET server, golub_tls_session *session, enum action action, uint8_t *data, size_t size)
{
    for (;;) {
        int result = action == HANDSHAKE ? golub_tls_handshake(session)
            : action == WRITE ? golub_tls_write(session, data, size)
            : action == READ ? golub_tls_read(session, data, size) : golub_tls_close(session);
        if (send_all(server, session) != 0) {
            golub_tls_feed(session, NULL, 0);
        }
        if (result == GOLUB_TLS_WANT_READ) {
            receive_some(server, session);
        } else if (result != GOLUB_TLS_WANT_WRITE) {
            return result;
        }
    }
}

static int connect_to(const char *address, int port, const char *name, const char *roots_file)
{
    static const char *problems[] = { "", "untrusted", "wrong host", "expired", "not yet valid", "bad certificate" };
    static uint8_t roots[1 << 20];
    static uint8_t answer[100000];
    size_t length = 0;
    int result, skipped;
    char request[512];
    struct sockaddr_in target;
    SOCKET server;
    golub_tls_client *client;
    golub_tls_session *session;
    FILE *file = fopen(roots_file, "rb");
    if (file == NULL) {
        printf("no file %s\n", roots_file);
        return 1;
    }
    length = fread(roots, 1, sizeof(roots), file);
    fclose(file);
    if ((result = golub_tls_client_create(roots, length, "http/1.1", &client)) != 0) {
        return fail("client", result);
    }
    printf("roots %d, ", golub_tls_client_roots(client, &skipped));
    if ((result = golub_tls_session_create(client, name, &session)) != 0) {
        return fail("session", result);
    }

    memset(&target, 0, sizeof(target));
    target.sin_family = AF_INET;
    target.sin_port = htons((unsigned short) port);
    target.sin_addr.s_addr = inet_addr(address);
    server = socket(AF_INET, SOCK_STREAM, 0);
    if (connect(server, (struct sockaddr *) &target, sizeof(target)) != 0) {
        printf("no connection\n");
        return 1;
    }

    result = run(server, session, HANDSHAKE, NULL, 0);
    if (result != 0) {
        printf("%s ", problems[golub_tls_certificate_problem(session)]);
        fail("handshake", result);
    } else {
        const char *protocol = golub_tls_protocol(session);
        printf("%s %s, ALPN %s\n", golub_tls_version(session), golub_tls_cipher(session), protocol != NULL ? protocol : "-");
        strcpy(request, "GET / HTTP/1.1\r\nHost: ");
        strcat(request, name);
        strcat(request, "\r\nConnection: close\r\n\r\n");
        result = run(server, session, WRITE, (uint8_t *) request, strlen(request));
        length = 0;
        while (result > 0 && length < sizeof(answer) - 1) {
            result = run(server, session, READ, answer + length, sizeof(answer) - 1 - length);
            length += result > 0 ? (size_t) result : 0;
        }
        answer[length] = 0;
        answer[strcspn((char *) answer, "\r\n")] = 0;
        printf("%s, %d bytes, ", (char *) answer, (int) length);
        run(server, session, CLOSE, NULL, 0);
        fail("end", result);
        result = result == GOLUB_TLS_CLOSED ? 0 : 1;
    }
    close(server);
    golub_tls_session_free(session);
    golub_tls_client_free(client);
    return result != 0;
}

int main(int argc, char **argv)
{
#ifdef _WIN32
    WSADATA data;
    WSAStartup(MAKEWORD(2, 2), &data);
#endif
    if (argc == 2 && strcmp(argv[1], "selftest") == 0) {
        return self_test();
    }
    if (argc == 6 && strcmp(argv[1], "connect") == 0) {
        srand((unsigned) atoi(argv[3]));
        return connect_to(argv[2], atoi(argv[3]), argv[4], argv[5]);
    }
    printf("probe selftest | probe connect <address> <port> <name> <roots.pem>\n");
    return 2;
}
