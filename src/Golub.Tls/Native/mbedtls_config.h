/* Настройка Mbed TLS 4.1 для Golub.Tls: только клиент, TLS 1.2 и 1.3, только шифры с проверкой целостности (AEAD).
 * Чего здесь нет, того нет и в собранной библиотеке. Описание каждой настройки: include/mbedtls/mbedtls_config.h в Mbed TLS. */
#define MBEDTLS_CONFIG_VERSION 0x04000000

#define MBEDTLS_SSL_TLS_C
#define MBEDTLS_SSL_CLI_C
#define MBEDTLS_SSL_PROTO_TLS1_2
#define MBEDTLS_SSL_PROTO_TLS1_3

/* TLS 1.2: только обмен ключами с временным ключом. */
#define MBEDTLS_KEY_EXCHANGE_ECDHE_ECDSA_ENABLED
#define MBEDTLS_KEY_EXCHANGE_ECDHE_RSA_ENABLED
#define MBEDTLS_SSL_EXTENDED_MASTER_SECRET

/* TLS 1.3. Режим совместимости нужен, чтобы посредники в сети не рвали незнакомое им соединение. */
#define MBEDTLS_SSL_TLS1_3_KEY_EXCHANGE_MODE_EPHEMERAL_ENABLED
#define MBEDTLS_SSL_TLS1_3_COMPATIBILITY_MODE

#define MBEDTLS_SSL_SERVER_NAME_INDICATION
#define MBEDTLS_SSL_ALPN
#define MBEDTLS_SSL_ALL_ALERT_MESSAGES
#define MBEDTLS_SSL_KEEP_PEER_CERTIFICATE

#define MBEDTLS_X509_USE_C
#define MBEDTLS_X509_CRT_PARSE_C
#define MBEDTLS_X509_RSASSA_PSS_SUPPORT

#define MBEDTLS_ERROR_C
#define MBEDTLS_VERSION_C

/* Только для проверок на компьютере: сокеты и журнал. В телефоне обмен идёт через StreamSocket. */
#ifdef GOLUB_TLS_PC
#define MBEDTLS_NET_C
#endif
