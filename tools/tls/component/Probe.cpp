// Пробный компонент WinRT: связывает Mbed TLS с тем, что есть в Windows Phone 8.1. Если какой-то системной функции там
// нет, об этом скажет компоновщик. Соединяться он не умеет: это проба сборки, а не библиотека.
#include <windows.h>
#include <string>

#include "mbedtls/ssl.h"
#include "mbedtls/threading.h"
#include "mbedtls/version.h"
#include "mbedtls/x509_crt.h"
#include "psa/crypto.h"

using namespace Platform;
using namespace Windows::Security::Cryptography;

extern "C" psa_status_t mbedtls_psa_external_get_random(mbedtls_psa_external_random_context_t *, uint8_t *output, size_t size, size_t *length)
{
    *length = 0;
    try {
        Array<unsigned char>^ bytes;
        CryptographicBuffer::CopyToByteArray(CryptographicBuffer::GenerateRandom(static_cast<unsigned int>(size)), &bytes);
        if (bytes == nullptr || bytes->Length != size) {
            return PSA_ERROR_INSUFFICIENT_ENTROPY;
        }
        memcpy(output, bytes->Data, size);
        SecureZeroMemory(bytes->Data, size);
        *length = size;
        return PSA_SUCCESS;
    } catch (Exception^) {
        return PSA_ERROR_INSUFFICIENT_ENTROPY;
    }
}

namespace {

int MutexInit(CRITICAL_SECTION *m) { return InitializeCriticalSectionEx(m, 0, 0) ? 0 : MBEDTLS_ERR_THREADING_USAGE_ERROR; }
void MutexFree(CRITICAL_SECTION *m) { DeleteCriticalSection(m); }
int MutexLock(CRITICAL_SECTION *m) { EnterCriticalSection(m); return 0; }
int MutexUnlock(CRITICAL_SECTION *m) { LeaveCriticalSection(m); return 0; }
int ConditionInit(CONDITION_VARIABLE *c) { InitializeConditionVariable(c); return 0; }
void ConditionFree(CONDITION_VARIABLE *) {}
int ConditionSignal(CONDITION_VARIABLE *c) { WakeConditionVariable(c); return 0; }
int ConditionBroadcast(CONDITION_VARIABLE *c) { WakeAllConditionVariable(c); return 0; }
int ConditionWait(CONDITION_VARIABLE *c, CRITICAL_SECTION *m) { return SleepConditionVariableCS(c, m, INFINITE) ? 0 : MBEDTLS_ERR_THREADING_USAGE_ERROR; }

int Send(void *, const unsigned char *, size_t) { return MBEDTLS_ERR_SSL_WANT_WRITE; }
int Receive(void *, unsigned char *, size_t) { return MBEDTLS_ERR_SSL_WANT_READ; }

}

namespace GolubTlsProbe {

public ref class Probe sealed {
public:
    static String^ Version()
    {
        const char *text = mbedtls_version_get_string();
        return ref new String(std::wstring(text, text + strlen(text)).c_str());
    }

    // Настраивает соединение и делает первый шаг рукопожатия: так в библиотеку попадает весь код клиента TLS.
    // Должна вернуться MBEDTLS_ERR_SSL_WANT_WRITE.
    static int FirstStep(const Array<unsigned char>^ roots)
    {
        mbedtls_threading_set_alt(MutexInit, MutexFree, MutexLock, MutexUnlock,
                                  ConditionInit, ConditionFree, ConditionSignal, ConditionBroadcast, ConditionWait);
        int result = psa_crypto_init();
        if (result != PSA_SUCCESS) {
            return result;
        }
        static const char *protocols[] = { "http/1.1", nullptr };
        mbedtls_ssl_context ssl;
        mbedtls_ssl_config config;
        mbedtls_x509_crt chain;
        mbedtls_ssl_init(&ssl);
        mbedtls_ssl_config_init(&config);
        mbedtls_x509_crt_init(&chain);
        result = mbedtls_x509_crt_parse(&chain, roots->Data, roots->Length);
        if (result >= 0) {
            result = mbedtls_ssl_config_defaults(&config, MBEDTLS_SSL_IS_CLIENT, MBEDTLS_SSL_TRANSPORT_STREAM, MBEDTLS_SSL_PRESET_DEFAULT);
        }
        if (result == 0) {
            mbedtls_ssl_conf_authmode(&config, MBEDTLS_SSL_VERIFY_REQUIRED);
            mbedtls_ssl_conf_ca_chain(&config, &chain, nullptr);
            result = mbedtls_ssl_conf_alpn_protocols(&config, protocols);
        }
        if (result == 0) {
            result = mbedtls_ssl_setup(&ssl, &config);
        }
        if (result == 0) {
            result = mbedtls_ssl_set_hostname(&ssl, "example.com");
        }
        if (result == 0) {
            mbedtls_ssl_set_bio(&ssl, nullptr, Send, Receive, nullptr);
            result = mbedtls_ssl_handshake(&ssl);
        }
        mbedtls_ssl_free(&ssl);
        mbedtls_ssl_config_free(&config);
        mbedtls_x509_crt_free(&chain);
        return result;
    }
};

}
