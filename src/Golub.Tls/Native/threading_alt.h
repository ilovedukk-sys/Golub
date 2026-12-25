/* Блокировки Windows для Mbed TLS. */
#ifndef GOLUB_TLS_THREADING_ALT_H
#define GOLUB_TLS_THREADING_ALT_H

/* Без этого windows.h подключил бы старые сокеты, и они столкнулись бы с новыми из winsock2.h. */
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>

typedef CRITICAL_SECTION mbedtls_platform_mutex_t;
typedef CONDITION_VARIABLE mbedtls_platform_condition_variable_t;

#endif
