#pragma once

#include "golub_tls.h"

namespace Golub { namespace Tls { namespace Native {

/// <summary>Одно соединение внутри ядра: те же действия, что в golub_tls.h. Сразу из нескольких потоков обращаться нельзя.</summary>
public ref class TlsSession sealed {
public:
    /// <summary>Освобождает память. Дальше обращаться к объекту нельзя.</summary>
    virtual ~TlsSession();

    int Handshake();
    int Read(Platform::WriteOnlyArray<unsigned char>^ buffer, int count);
    int Write(const Platform::Array<unsigned char>^ buffer, int count);
    int Close();
    int Feed(const Platform::Array<unsigned char>^ data, int offset, int count);
    int Take(Platform::WriteOnlyArray<unsigned char>^ buffer);

    property int CertificateProblem { int get(); }
    property Platform::String^ Version { Platform::String^ get(); }
    property Platform::String^ CipherSuite { Platform::String^ get(); }

    /// <summary>Пустая строка, если сервер ничего не выбрал.</summary>
    property Platform::String^ ApplicationProtocol { Platform::String^ get(); }

internal:
    TlsSession(Platform::Object^ core, golub_tls_client *client, Platform::String^ host);

private:
    golub_tls_session *Session();

    Platform::Object^ _core; // держит общие настройки, пока живо соединение
    golub_tls_session *_session;
};

/// <summary>Корневые сертификаты и настройки, общие для всех соединений.</summary>
public ref class TlsCore sealed {
public:
    /// <param name="roots">Файл PEM.</param>
    /// <param name="protocols">Протоколы для ALPN через запятую.</param>
    TlsCore(const Platform::Array<unsigned char>^ roots, Platform::String^ protocols);

    /// <param name="host">Имя сервера латиницей.</param>
    TlsSession^ Connect(Platform::String^ host);

    /// <summary>Описание кода ошибки для журнала.</summary>
    static Platform::String^ Describe(int code);

private:
    ~TlsCore();

    golub_tls_client *_client;
};

}}}
