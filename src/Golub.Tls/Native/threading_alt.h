/* Блокировки Windows для Mbed TLS. */
#ifndef GOLUB_TLS_THREADING_ALT_H
#define GOLUB_TLS_THREADING_ALT_H

#include <windows.h>

typedef CRITICAL_SECTION mbedtls_platform_mutex_t;
typedef CONDITION_VARIABLE mbedtls_platform_condition_variable_t;

#endif
