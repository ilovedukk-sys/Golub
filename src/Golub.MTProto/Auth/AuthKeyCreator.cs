using System;
using System.Numerics;
using System.Threading.Tasks;
using Golub.TL;
using Golub.TL.Proto;
using Golub.TL.Proto.Methods;

namespace Golub.MTProto
{
    /// <summary>
    /// Создаёт ключ авторизации. Все проверки обязательны: без них посредник мог бы подменить ключ.
    /// https://core.telegram.org/mtproto/auth_key
    /// </summary>
    internal sealed class AuthKeyCreator
    {
        private const int MaxAttempts = 5;

        private readonly Func<byte[], Task<byte[]>> _exchange;
        private readonly RsaKey _rsa;
        private readonly ICrypto _crypto;

        /// <param name="exchange">Отправляет незашифрованный запрос и возвращает ответ.</param>
        public AuthKeyCreator(Func<byte[], Task<byte[]>> exchange, RsaKey rsa, ICrypto crypto)
        {
            _exchange = exchange;
            _rsa = rsa;
            _crypto = crypto;
        }

        public AuthKey Key { get; private set; }
        public long Salt { get; private set; }

        /// <summary>Время сервера, секунды Unix.</summary>
        public int ServerTime { get; private set; }

        /// <param name="dc">Номер дата-центра; для тестовых серверов на 10000 больше.</param>
        public async Task CreateAsync(int dc)
        {
            var nonce = _crypto.RandomBytes(16);
            var pq = await CallAsync(new ReqPqMulti { Nonce = nonce }).ConfigureAwait(false);
            CheckNonce(nonce, pq.Nonce);
            MtpSecurityException.Check(Array.IndexOf(pq.ServerPublicKeyFingerprints, _rsa.Fingerprint) >= 0,
                "Сервер не знает открытый ключ, известный приложению");

            byte[] p, q;
            PqFactorizer.Factorize(pq.Pq, out p, out q);
            var newNonce = _crypto.RandomBytes(32);
            var parameters = await CallAsync(new ReqDHParams
            {
                Nonce = nonce,
                ServerNonce = pq.ServerNonce,
                P = p,
                Q = q,
                PublicKeyFingerprint = _rsa.Fingerprint,
                EncryptedData = _rsa.Encrypt(new PQInnerDataDc
                {
                    Pq = pq.Pq,
                    P = p,
                    Q = q,
                    Nonce = nonce,
                    ServerNonce = pq.ServerNonce,
                    NewNonce = newNonce,
                    Dc = dc,
                }.ToBytes(), _crypto),
            }).ConfigureAwait(false);
            CheckNonce(nonce, parameters.Nonce);
            CheckNonce(pq.ServerNonce, parameters.ServerNonce);

            var hash1 = _crypto.Sha1(newNonce, pq.ServerNonce);
            var hash2 = _crypto.Sha1(pq.ServerNonce, newNonce);
            var hash3 = _crypto.Sha1(newNonce, newNonce);
            var key = Bytes.Concat(hash1, Bytes.Slice(hash2, 0, 12));
            var iv = Bytes.Concat(Bytes.Slice(hash2, 12, 8), hash3, Bytes.Slice(newNonce, 0, 4));

            var server = Decrypt(parameters.EncryptedAnswer, key, iv);
            CheckNonce(nonce, server.Nonce);
            CheckNonce(pq.ServerNonce, server.ServerNonce);
            var prime = Bytes.ToBigInteger(server.DhPrime);
            var gA = Bytes.ToBigInteger(server.GA);
            DhParameters.CheckGroup(prime, server.G, _crypto);
            DhParameters.CheckPublicValue(gA, prime);

            await AgreeAsync(nonce, pq.ServerNonce, newNonce, key, iv, server.G, prime, gA).ConfigureAwait(false);
            Salt = Bytes.ToInt64(newNonce, 0) ^ Bytes.ToInt64(pq.ServerNonce, 0);
            ServerTime = server.ServerTime;
        }

        private async Task AgreeAsync(byte[] nonce, byte[] serverNonce, byte[] newNonce, byte[] key, byte[] iv,
            int g, BigInteger prime, BigInteger gA)
        {
            var retryId = 0L;
            for (var attempt = 0; attempt < MaxAttempts; attempt++)
            {
                var b = Bytes.ToBigInteger(_crypto.RandomBytes(AuthKey.Size));
                var gB = BigInteger.ModPow(g, b, prime);
                DhParameters.CheckPublicValue(gB, prime);
                var authKey = new AuthKey(Bytes.FromBigInteger(BigInteger.ModPow(gA, b, prime), AuthKey.Size), _crypto);

                var answer = await CallAsync(new SetClientDHParams
                {
                    Nonce = nonce,
                    ServerNonce = serverNonce,
                    EncryptedData = Encrypt(new ClientDHInnerData
                    {
                        Nonce = nonce,
                        ServerNonce = serverNonce,
                        RetryId = retryId,
                        GB = Bytes.FromBigInteger(gB, AuthKey.Size),
                    }.ToBytes(), key, iv),
                }).ConfigureAwait(false);

                var ok = answer as DhGenOk;
                if (ok != null)
                {
                    CheckAnswer(nonce, ok.Nonce, serverNonce, ok.ServerNonce, newNonce, 1, authKey, ok.NewNonceHash1);
                    Key = authKey;
                    return;
                }
                var retry = answer as DhGenRetry;
                if (retry == null)
                {
                    var fail = (DhGenFail)answer;
                    CheckAnswer(nonce, fail.Nonce, serverNonce, fail.ServerNonce, newNonce, 3, authKey, fail.NewNonceHash3);
                    break;
                }
                CheckAnswer(nonce, retry.Nonce, serverNonce, retry.ServerNonce, newNonce, 2, authKey, retry.NewNonceHash2);
                retryId = Bytes.ToInt64(authKey.AuxHash, 0);
            }
            throw new MtpTransportException("Сервер отказался создать ключ авторизации");
        }

        private async Task<T> CallAsync<T>(TLMethod<T> method)
        {
            return method.ReadResult(new TLReader(await _exchange(method.ToBytes()).ConfigureAwait(false)));
        }

        private ServerDHInnerData Decrypt(byte[] answer, byte[] key, byte[] iv)
        {
            const int hashSize = 20;
            MtpSecurityException.Check(answer.Length % 16 == 0 && answer.Length > hashSize, "Неверная длина параметров Диффи — Хеллмана");
            AesIge.Decrypt(answer, 0, answer.Length, key, iv);
            var r = new TLReader(answer, hashSize, answer.Length - hashSize);
            var result = ServerDHInnerData.Read(r);
            var hash = _crypto.Sha1(answer, hashSize, answer.Length - hashSize - r.Remaining);
            MtpSecurityException.Check(r.Remaining < 16 && Bytes.AreEqual(answer, 0, hash), "Не совпал хеш параметров Диффи — Хеллмана");
            return result;
        }

        private byte[] Encrypt(byte[] data, byte[] key, byte[] iv)
        {
            var hash = _crypto.Sha1(data);
            var padding = (16 - (hash.Length + data.Length) % 16) % 16;
            var result = Bytes.Concat(hash, data, _crypto.RandomBytes(padding));
            AesIge.Encrypt(result, 0, result.Length, key, iv);
            return result;
        }

        private void CheckAnswer(byte[] nonce, byte[] receivedNonce, byte[] serverNonce, byte[] receivedServerNonce,
            byte[] newNonce, byte number, AuthKey key, byte[] receivedHash)
        {
            CheckNonce(nonce, receivedNonce);
            CheckNonce(serverNonce, receivedServerNonce);
            var hash = _crypto.Sha1(newNonce, new[] { number }, key.AuxHash);
            MtpSecurityException.Check(Bytes.AreEqual(hash, 4, receivedHash), "Не совпал хеш new_nonce");
        }

        private static void CheckNonce(byte[] expected, byte[] received)
        {
            MtpSecurityException.Check(Bytes.AreEqual(expected, received), "Ответ сервера относится к другому запросу");
        }
    }
}
