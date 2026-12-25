/* Настройка TF-PSA-Crypto 1.1 (криптография внутри Mbed TLS 4.1) для Golub.Tls: только то, что нужно клиенту TLS и проверке
 * сертификатов. Описание каждой настройки: tf-psa-crypto/include/psa/crypto_config.h в Mbed TLS. */
#define TF_PSA_CRYPTO_CONFIG_VERSION 0x01000000

/* Шифры. */
#define PSA_WANT_ALG_GCM 1
#define PSA_WANT_ALG_CHACHA20_POLY1305 1
#define PSA_WANT_KEY_TYPE_AES 1
#define PSA_WANT_KEY_TYPE_CHACHA20 1

/* Хеши и вывод ключей. */
#define PSA_WANT_ALG_SHA_256 1
#define PSA_WANT_ALG_SHA_384 1
#define PSA_WANT_ALG_SHA_512 1
#define PSA_WANT_ALG_HMAC 1
#define PSA_WANT_ALG_HKDF_EXTRACT 1
#define PSA_WANT_ALG_HKDF_EXPAND 1
#define PSA_WANT_ALG_TLS12_PRF 1
#define PSA_WANT_KEY_TYPE_HMAC 1
#define PSA_WANT_KEY_TYPE_DERIVE 1

/* SHA-1 нужен, только чтобы прочитать несколько старых корневых сертификатов Mozilla: сами себя они подписали им, а подпись
 * корня не проверяется. Серверу он не предлагается, и сертификат сервера с такой подписью не пройдёт проверку. */
#define PSA_WANT_ALG_SHA_1 1

/* Обмен ключами. */
#define PSA_WANT_ALG_ECDH 1
#define PSA_WANT_ECC_MONTGOMERY_255 1
#define PSA_WANT_ECC_SECP_R1_256 1
#define PSA_WANT_ECC_SECP_R1_384 1
#define PSA_WANT_ECC_SECP_R1_521 1
#define PSA_WANT_KEY_TYPE_ECC_KEY_PAIR_BASIC 1
#define PSA_WANT_KEY_TYPE_ECC_KEY_PAIR_IMPORT 1
#define PSA_WANT_KEY_TYPE_ECC_KEY_PAIR_EXPORT 1
#define PSA_WANT_KEY_TYPE_ECC_KEY_PAIR_GENERATE 1

/* Подписи серверов и сертификатов. */
#define PSA_WANT_ALG_ECDSA 1
#define PSA_WANT_ALG_RSA_PKCS1V15_SIGN 1
#define PSA_WANT_ALG_RSA_PSS 1
#define PSA_WANT_KEY_TYPE_ECC_PUBLIC_KEY 1
#define PSA_WANT_KEY_TYPE_RSA_PUBLIC_KEY 1
#define PSA_WANT_KEY_TYPE_RSA_KEY_PAIR_BASIC 1 /* клиенту закрытый ключ не нужен, но без этого Mbed TLS не включает ECDHE-RSA */

/* Разбор сертификатов. */
#define MBEDTLS_MD_C
#define MBEDTLS_PK_C
#define MBEDTLS_PK_PARSE_C
#define MBEDTLS_ASN1_PARSE_C
#define MBEDTLS_ASN1_WRITE_C
#define MBEDTLS_BASE64_C
#define MBEDTLS_PEM_PARSE_C

/* Своего генератора случайных чисел в библиотеке нет: каждое берётся у системы, из mbedtls_psa_external_get_random. */
#define MBEDTLS_PSA_CRYPTO_C
#define MBEDTLS_PSA_CRYPTO_EXTERNAL_RNG
#define MBEDTLS_PSA_KEY_STORE_DYNAMIC

/* Часы нужны для проверки срока сертификата. */
#define MBEDTLS_PLATFORM_C
#define MBEDTLS_HAVE_TIME
#define MBEDTLS_HAVE_TIME_DATE

/* Приложение может открывать соединения из разных потоков. */
#define MBEDTLS_THREADING_C
#ifdef _WIN32
#define MBEDTLS_THREADING_ALT
#else
#define MBEDTLS_THREADING_PTHREAD
#endif

#define MBEDTLS_HAVE_ASM
#define MBEDTLS_AESNI_C
#define MBEDTLS_ECP_NIST_OPTIM

/* Встроенные проверки криптографии: ими проба убеждается, что старый компилятор ничего не испортил. */
#ifdef GOLUB_TLS_SELF_TEST
#define MBEDTLS_SELF_TEST
#endif
