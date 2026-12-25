// Мост между C# и ядром на C. Своей логики здесь нет: только проверка границ и перевод типов.
#include <windows.h>
#include <string>

#include "TlsCore.h"

using namespace Platform;
using namespace Windows::Security::Cryptography;

// Все случайные числа ядра — отсюда, из генератора системы.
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

namespace Golub { namespace Tls { namespace Native {

namespace {

// Все строки ядра и все имена, которые к нему попадают, — латиница.
std::string ToNarrow(String^ text)
{
    std::string result;
    for (const wchar_t *letter = text->Begin(); letter != text->End(); letter++) {
        if (*letter == 0 || *letter > 0x7E) {
            throw ref new InvalidArgumentException("Only ASCII text is supported.");
        }
        result.push_back(static_cast<char>(*letter));
    }
    return result;
}

String^ ToWide(const char *text)
{
    if (text == nullptr) {
        return "";
    }
    return ref new String(std::wstring(text, text + strlen(text)).c_str());
}

void CheckCount(unsigned int length, int offset, int count)
{
    if (offset < 0 || count < 0 || static_cast<unsigned int>(offset) > length || static_cast<unsigned int>(count) > length - offset) {
        throw ref new OutOfBoundsException();
    }
}

}

TlsCore::TlsCore(const Array<unsigned char>^ roots, String^ protocols) : _client(nullptr)
{
    int code = golub_tls_client_create(roots->Data, roots->Length, ToNarrow(protocols).c_str(), &_client);
    if (code != 0) {
        throw ref new FailureException(Describe(code));
    }
}

TlsCore::~TlsCore()
{
    golub_tls_client_free(_client);
    _client = nullptr;
}

TlsSession^ TlsCore::Connect(String^ host)
{
    return ref new TlsSession(this, _client, host);
}

String^ TlsCore::Describe(int code)
{
    char text[200];
    golub_tls_describe(code, text, sizeof(text));
    return ToWide(text);
}

TlsSession::TlsSession(Object^ core, golub_tls_client *client, String^ host) : _core(core), _session(nullptr)
{
    int code = golub_tls_session_create(client, ToNarrow(host).c_str(), &_session);
    if (code != 0) {
        throw ref new FailureException(TlsCore::Describe(code));
    }
}

TlsSession::~TlsSession()
{
    golub_tls_session_free(_session);
    _session = nullptr;
    _core = nullptr;
}

golub_tls_session *TlsSession::Session()
{
    if (_session == nullptr) {
        throw ref new ObjectDisposedException();
    }
    return _session;
}

int TlsSession::Handshake()
{
    return golub_tls_handshake(Session());
}

int TlsSession::Read(WriteOnlyArray<unsigned char>^ buffer, int count)
{
    CheckCount(buffer->Length, 0, count);
    return golub_tls_read(Session(), buffer->Data, count);
}

int TlsSession::Write(const Array<unsigned char>^ buffer, int count)
{
    CheckCount(buffer->Length, 0, count);
    return golub_tls_write(Session(), buffer->Data, count);
}

int TlsSession::Close()
{
    return golub_tls_close(Session());
}

int TlsSession::Feed(const Array<unsigned char>^ data, int offset, int count)
{
    CheckCount(data->Length, offset, count);
    return golub_tls_feed(Session(), data->Data + offset, count);
}

int TlsSession::Take(WriteOnlyArray<unsigned char>^ buffer)
{
    return golub_tls_take(Session(), buffer->Data, buffer->Length);
}

int TlsSession::CertificateProblem::get()
{
    return golub_tls_certificate_problem(Session());
}

String^ TlsSession::Version::get()
{
    return ToWide(golub_tls_version(Session()));
}

String^ TlsSession::CipherSuite::get()
{
    return ToWide(golub_tls_cipher(Session()));
}

String^ TlsSession::ApplicationProtocol::get()
{
    return ToWide(golub_tls_protocol(Session()));
}

}}}
