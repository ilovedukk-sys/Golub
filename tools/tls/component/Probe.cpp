// Пробный компонент WinRT: связывает ядро Golub.Tls с тем, что есть в Windows Phone 8.1. Если какой-то системной функции там
// нет, об этом скажет компоновщик. Соединяться он не умеет: это проба сборки, а не библиотека.
#include <windows.h>

#include "golub_tls.h"

using namespace Platform;
using namespace Windows::Security::Cryptography;

extern "C" int golub_tls_random(uint8_t *data, size_t length)
{
    try {
        Array<unsigned char>^ bytes;
        CryptographicBuffer::CopyToByteArray(CryptographicBuffer::GenerateRandom(static_cast<unsigned int>(length)), &bytes);
        if (bytes == nullptr || bytes->Length != length) {
            return -1;
        }
        memcpy(data, bytes->Data, length);
        SecureZeroMemory(bytes->Data, length);
        return 0;
    } catch (Exception^) {
        return -1;
    }
}

namespace GolubTlsProbe {

public ref class Probe sealed {
public:
    // Первый шаг рукопожатия: так в библиотеку попадает весь код клиента TLS. Должно вернуться GOLUB_TLS_WANT_READ.
    static int FirstStep(const Array<unsigned char>^ roots)
    {
        golub_tls_client *client;
        golub_tls_session *session;
        int result = golub_tls_client_create(roots->Data, roots->Length, "http/1.1", &client);
        if (result == 0) {
            result = golub_tls_session_create(client, "example.com", &session);
            if (result == 0) {
                result = golub_tls_handshake(session);
                golub_tls_session_free(session);
            }
            golub_tls_client_free(client);
        }
        return result;
    }
};

}
