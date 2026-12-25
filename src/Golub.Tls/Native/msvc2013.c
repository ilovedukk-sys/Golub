/* Функции из msvc2013.h. Ведут себя так, как велит стандарт C99: строка всегда заканчивается нулём, а возвращается длина,
 * которая понадобилась бы целиком. */
#include "msvc2013.h"

#if defined(_MSC_VER) && _MSC_VER < 1900

int golub_vsnprintf(char *text, size_t size, const char *format, va_list arguments)
{
    va_list copy;
    int length;
    va_copy(copy, arguments);
    length = _vscprintf(format, copy);
    va_end(copy);
    if (size > 0) {
        if (length < 0 || _vsnprintf_s(text, size, _TRUNCATE, format, arguments) < 0) {
            text[length < 0 ? 0 : size - 1] = '\0';
        }
    }
    return length;
}

int golub_snprintf(char *text, size_t size, const char *format, ...)
{
    int length;
    va_list arguments;
    va_start(arguments, format);
    length = golub_vsnprintf(text, size, format, arguments);
    va_end(arguments);
    return length;
}

#endif
