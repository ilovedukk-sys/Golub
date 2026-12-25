/* Чего не хватает языку C в Visual C++ 2013 — единственном компиляторе для Windows Phone 8.1. Этот файл подключается ко всем
 * исходникам Mbed TLS ключом /FI, поэтому сами они остаются нетронутыми. */
#ifndef GOLUB_TLS_MSVC2013_H
#define GOLUB_TLS_MSVC2013_H

#if defined(_MSC_VER) && _MSC_VER < 1900 && !defined(__cplusplus)

#include <stdarg.h>
#include <stdio.h>

/* Слова inline здесь нет, есть __inline. */
#define inline __inline

/* snprintf здесь нет вовсе, а vsnprintf не ставит в конце ноль, если строка не поместилась. */
int golub_snprintf(char *text, size_t size, const char *format, ...);
int golub_vsnprintf(char *text, size_t size, const char *format, va_list arguments);
#define snprintf golub_snprintf
#define vsnprintf golub_vsnprintf

#endif

/* inet_pton в телефоне недоступна, у Mbed TLS есть своя. Имя этой настройки такое, потому что авторам она нужна для тестов. */
#if defined(WINAPI_FAMILY) && WINAPI_FAMILY == WINAPI_FAMILY_PHONE_APP
#define MBEDTLS_TEST_SW_INET_PTON
#endif

#endif
