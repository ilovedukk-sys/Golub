using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto.Tls;
using Org.BouncyCastle.Security;

namespace Golub.Calls
{
    /// <summary>
    /// Договаривается с собеседником о ключах для звука (DTLS-SRTP, RFC 5764). По самому соединению DTLS ничего не передаётся:
    /// собеседник пытается открыть по нему канал для состояния видео, но без ответа обходится.
    /// </summary>
    internal sealed class DtlsChannel : IDisposable
    {
        private const string KeyLabel = "EXTRACTOR-dtls_srtp";
        private const int KeysSize = 2 * (Srtp.KeySize + Srtp.SaltSize);

        private readonly Pipe _pipe;
        private readonly Certificate _certificate;
        private readonly string _fingerprint;
        private readonly SecureRandom _random;
        private bool _isClosed;

        /// <param name="fingerprint">Отпечаток сертификата собеседника.</param>
        public DtlsChannel(Action<byte[]> send, Certificate certificate, string fingerprint, SecureRandom random)
        {
            _pipe = new Pipe(send);
            _certificate = certificate;
            _fingerprint = fingerprint;
            _random = random;
        }

        public Srtp Outgoing { get; private set; }
        public Srtp Incoming { get; private set; }

        /// <summary>Ключи готовы.</summary>
        public event Action Ready;

        /// <summary>Договориться не удалось.</summary>
        public event Action<Exception> Failed;

        /// <summary>Пришёл пакет DTLS.</summary>
        public void Receive(byte[] packet)
        {
            _pipe.Put(packet);
        }

        /// <param name="isClient">Начинаем мы.</param>
        public void Start(bool isClient)
        {
            Task.Factory.StartNew(() => Run(isClient), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        private void Run(bool isClient)
        {
            try
            {
                DtlsTransport transport;
                byte[] keys;
                if (isClient)
                {
                    var client = new Client(this);
                    transport = new DtlsClientProtocol(_random).Connect(client, _pipe);
                    keys = client.Keys;
                }
                else
                {
                    var server = new Server(this);
                    transport = new DtlsServerProtocol(_random).Accept(server, _pipe);
                    keys = server.Keys;
                }
                // Сначала оба ключа, потом обе соли; у каждого первым идёт клиент.
                var first = new Srtp(Bits.Slice(keys, 0, Srtp.KeySize), Bits.Slice(keys, 2 * Srtp.KeySize, Srtp.SaltSize));
                var second = new Srtp(Bits.Slice(keys, Srtp.KeySize, Srtp.KeySize), Bits.Slice(keys, 2 * Srtp.KeySize + Srtp.SaltSize, Srtp.SaltSize));
                Outgoing = isClient ? first : second;
                Incoming = isClient ? second : first;
                _pipe.Complete();
                Ready?.Invoke();
                // Последний пакет мог потеряться: тогда собеседник повторит свой, и ответить нужно ещё раз.
                var buffer = new byte[transport.GetReceiveLimit()];
                while (!_isClosed)
                    transport.Receive(buffer, 0, buffer.Length, 1000);
            }
            catch (Exception e)
            {
                if (!_isClosed && Outgoing == null)
                    Failed?.Invoke(e);
            }
        }

        public void Dispose()
        {
            _isClosed = true;
            _pipe.Close();
        }

        private void Verify(Org.BouncyCastle.Crypto.Tls.Certificate chain)
        {
            var certificate = chain == null || chain.IsEmpty ? null : chain.GetCertificateAt(0);
            if (certificate == null || !string.Equals(Certificate.FingerprintOf(certificate), _fingerprint, StringComparison.OrdinalIgnoreCase))
                throw new TlsFatalAlert(AlertDescription.bad_certificate);
        }

        private DefaultTlsSignerCredentials Sign(TlsContext context)
        {
            var chain = new Org.BouncyCastle.Crypto.Tls.Certificate(new[] { _certificate.Content });
            return new DefaultTlsSignerCredentials(context, chain, _certificate.Key, new SignatureAndHashAlgorithm(HashAlgorithm.sha256, SignatureAlgorithm.ecdsa));
        }

        private static UseSrtpData OurProfiles
        {
            get { return new UseSrtpData(new[] { SrtpProtectionProfile.SRTP_AES128_CM_HMAC_SHA1_80 }, new byte[0]); }
        }

        private static readonly int[] Suites = { CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256, CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_CBC_SHA };

        private static void RequireSrtp(UseSrtpData data)
        {
            if (data == null || !data.ProtectionProfiles.Contains(SrtpProtectionProfile.SRTP_AES128_CM_HMAC_SHA1_80))
                throw new TlsFatalAlert(AlertDescription.handshake_failure);
        }

        #region Стороны

        private sealed class Client : DefaultTlsClient
        {
            private readonly DtlsChannel _channel;

            public Client(DtlsChannel channel)
            {
                _channel = channel;
            }

            public byte[] Keys { get; private set; }

            public override ProtocolVersion ClientVersion
            {
                get { return ProtocolVersion.DTLSv12; }
            }

            public override ProtocolVersion MinimumVersion
            {
                get { return ProtocolVersion.DTLSv12; }
            }

            public override int[] GetCipherSuites()
            {
                return Suites;
            }

            public override IDictionary GetClientExtensions()
            {
                var extensions = TlsExtensionsUtilities.EnsureExtensionsInitialised(base.GetClientExtensions());
                TlsSRTPUtils.AddUseSrtpExtension(extensions, OurProfiles);
                return extensions;
            }

            public override void ProcessServerExtensions(IDictionary serverExtensions)
            {
                base.ProcessServerExtensions(serverExtensions);
                RequireSrtp(TlsSRTPUtils.GetUseSrtpExtension(serverExtensions));
            }

            protected override TlsKeyExchange CreateECDheKeyExchange(int keyExchange)
            {
                return new KeyExchange(keyExchange, mSupportedSignatureAlgorithms, mNamedCurves, mClientECPointFormats, mServerECPointFormats);
            }

            public override TlsAuthentication GetAuthentication()
            {
                return new Authentication(_channel, mContext);
            }

            public override void NotifyHandshakeComplete()
            {
                base.NotifyHandshakeComplete();
                Keys = mContext.ExportKeyingMaterial(KeyLabel, null, KeysSize);
            }
        }

        /// <summary>
        /// Нынешний WebRTC предлагает и подписи, которых в 2017 году ещё не было (RSA-PSS), и библиотека падает уже на разборе
        /// списка. Нам нужна только ECDSA с SHA-256, поэтому незнакомое из списка убираем.
        /// </summary>
        private sealed class KeyExchange : TlsECDheKeyExchange
        {
            public KeyExchange(int keyExchange, IList algorithms, int[] curves, byte[] clientFormats, byte[] serverFormats)
                : base(keyExchange, algorithms, curves, clientFormats, serverFormats)
            {
            }

            public override void ValidateCertificateRequest(CertificateRequest request)
            {
                var algorithms = request.SupportedSignatureAlgorithms;
                for (var i = algorithms.Count - 1; i >= 0; i--)
                {
                    var hash = ((SignatureAndHashAlgorithm)algorithms[i]).Hash;
                    if (hash < HashAlgorithm.md5 || hash > HashAlgorithm.sha512)
                        algorithms.RemoveAt(i);
                }
                base.ValidateCertificateRequest(request);
            }
        }

        private sealed class Authentication : TlsAuthentication
        {
            private readonly DtlsChannel _channel;
            private readonly TlsContext _context;

            public Authentication(DtlsChannel channel, TlsContext context)
            {
                _channel = channel;
                _context = context;
            }

            public void NotifyServerCertificate(Org.BouncyCastle.Crypto.Tls.Certificate certificate)
            {
                _channel.Verify(certificate);
            }

            public TlsCredentials GetClientCredentials(CertificateRequest request)
            {
                return _channel.Sign(_context);
            }
        }

        private sealed class Server : DefaultTlsServer
        {
            private readonly DtlsChannel _channel;

            public Server(DtlsChannel channel)
            {
                _channel = channel;
            }

            public byte[] Keys { get; private set; }

            protected override ProtocolVersion MaximumVersion
            {
                get { return ProtocolVersion.DTLSv12; }
            }

            protected override ProtocolVersion MinimumVersion
            {
                get { return ProtocolVersion.DTLSv12; }
            }

            protected override int[] GetCipherSuites()
            {
                return Suites;
            }

            public override void ProcessClientExtensions(IDictionary clientExtensions)
            {
                base.ProcessClientExtensions(clientExtensions);
                RequireSrtp(TlsSRTPUtils.GetUseSrtpExtension(clientExtensions));
            }

            public override IDictionary GetServerExtensions()
            {
                var extensions = TlsExtensionsUtilities.EnsureExtensionsInitialised(base.GetServerExtensions());
                TlsSRTPUtils.AddUseSrtpExtension(extensions, OurProfiles);
                return extensions;
            }

            protected override TlsSignerCredentials GetECDsaSignerCredentials()
            {
                return _channel.Sign(mContext);
            }

            public override CertificateRequest GetCertificateRequest()
            {
                var algorithms = new ArrayList2 { new SignatureAndHashAlgorithm(HashAlgorithm.sha256, SignatureAlgorithm.ecdsa) };
                return new CertificateRequest(new[] { ClientCertificateType.ecdsa_sign }, algorithms, null);
            }

            public override void NotifyClientCertificate(Org.BouncyCastle.Crypto.Tls.Certificate clientCertificate)
            {
                _channel.Verify(clientCertificate);
            }

            public override void NotifyHandshakeComplete()
            {
                base.NotifyHandshakeComplete();
                Keys = mContext.ExportKeyingMaterial(KeyLabel, null, KeysSize);
            }
        }

        // Библиотеке нужен список без типа, а готового в netstandard1.2 нет.
        private sealed class ArrayList2 : List<object>
        {
        }

        #endregion

        /// <summary>
        /// Очередь пакетов: библиотека забирает их сама, в своём потоке. Заодно спасает её от плохой связи. Сообщения, которые
        /// идут подряд, складываются в один пакет: если бы команда «дальше всё зашифровано» обогнала соседа, его бы уже никогда
        /// не приняли. Каждый пакет отправляется несколько раз (повторы протокол распознаёт), а ждать ответа по 1, 2, 4, 8 секунд,
        /// как она привыкла, ей не дают.
        /// </summary>
        private sealed class Pipe : DatagramTransport
        {
            private const int MaxPacket = 1500;
            private const int MaxSent = 1200; // чтобы пакет не дробили по дороге
            private const int MaxWait = 300;

            // Через сколько миллисекунд повторить.
            private static readonly int[] Repeats = { 40, 100, 200 };

            private readonly Queue<byte[]> _packets = new Queue<byte[]>();
            private readonly MemoryStream _batch = new MemoryStream();
            private readonly Stopwatch _sinceSent = Stopwatch.StartNew();
            private readonly Action<byte[]> _send;
            private bool _isReady;
            private bool _isClosed;

            public Pipe(Action<byte[]> send)
            {
                _send = send;
            }

            /// <summary>Ключи готовы: торопить библиотеку больше незачем.</summary>
            public void Complete()
            {
                Flush();
                _isReady = true;
            }

            public void Put(byte[] packet)
            {
                lock (_packets)
                {
                    _packets.Enqueue(packet);
                    Monitor.Pulse(_packets);
                }
            }

            public int GetReceiveLimit()
            {
                return MaxPacket;
            }

            public int GetSendLimit()
            {
                return MaxSent;
            }

            public int Receive(byte[] buffer, int from, int length, int wait)
            {
                Flush(); // теперь библиотека ждёт ответа: всё, что она хотела сказать, сказано
                lock (_packets)
                {
                    if (!_isReady && _sinceSent.ElapsedMilliseconds > MaxWait)
                    {
                        // Собеседник повторяет своё, значит, наш ответ до него не дошёл. Сама она это не замечает: раз что-то
                        // приходит, она считает, что всё идёт как надо. «Ничего не пришло» заставит её повторить.
                        _sinceSent.Restart();
                        return -1;
                    }
                    if (_packets.Count == 0 && !_isClosed)
                        Monitor.Wait(_packets, Math.Max(1, _isReady ? wait : Math.Min(wait, MaxWait)));
                    if (_isClosed)
                        throw new OperationCanceledException();
                    if (_packets.Count == 0)
                        return -1;
                    var packet = _packets.Dequeue();
                    var count = Math.Min(length, packet.Length);
                    Array.Copy(packet, 0, buffer, from, count);
                    return count;
                }
            }

            public void Send(byte[] buffer, int from, int length)
            {
                if (_batch.Length + length > MaxSent)
                    Flush();
                _batch.Write(buffer, from, length);
            }

            private async void Flush()
            {
                if (_batch.Length == 0)
                    return;
                var packet = _batch.ToArray();
                _batch.SetLength(0);
                _sinceSent.Restart();
                _send(packet);
                foreach (var pause in Repeats)
                {
                    await Task.Delay(pause).ConfigureAwait(false);
                    if (_isClosed)
                        return;
                    _send(packet);
                }
            }

            public void Close()
            {
                lock (_packets)
                {
                    _isClosed = true;
                    Monitor.PulseAll(_packets);
                }
            }
        }
    }
}
