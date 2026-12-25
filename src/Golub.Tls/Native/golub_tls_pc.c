/* Случайные числа системы для проверок на компьютере. В телефоне их даёт компонент WinRT. */
#include "golub_tls.h"

#ifdef GOLUB_TLS_PC
#ifdef _WIN32
#include <windows.h>
#include <bcrypt.h>

int golub_tls_random(uint8_t *data, size_t length)
{
    return BCryptGenRandom(NULL, data, (ULONG) length, BCRYPT_USE_SYSTEM_PREFERRED_RNG) == 0 ? 0 : -1;
}
#else
#include <sys/random.h>

int golub_tls_random(uint8_t *data, size_t length)
{
    while (length > 0) {
        ssize_t got = getrandom(data, length, 0);
        if (got <= 0) {
            return -1;
        }
        data += got;
        length -= (size_t) got;
    }
    return 0;
}
#endif
#endif
