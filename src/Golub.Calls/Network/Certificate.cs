using System;
using System.Linq;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Operators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;

namespace Golub.Calls
{
    /// <summary>
    /// Сертификат на один звонок. Доверия к нему самому нет: собеседник сверяет его отпечаток, который получил по зашифрованному
    /// служебному каналу.
    /// </summary>
    internal sealed class Certificate
    {
        private Certificate(AsymmetricKeyParameter key, X509CertificateStructure content)
        {
            Key = key;
            Content = content;
            Fingerprint = FingerprintOf(content);
        }

        public AsymmetricKeyParameter Key { get; }
        public X509CertificateStructure Content { get; }
        public string Fingerprint { get; }

        public static Certificate Create(SecureRandom random)
        {
            var keys = new ECKeyPairGenerator("ECDSA");
            keys.Init(new KeyGenerationParameters(random, 256));
            var pair = keys.GenerateKeyPair();
            var name = new X509Name("CN=WebRTC");
            var builder = new X509V3CertificateGenerator();
            builder.SetSerialNumber(new BigInteger(63, random).Add(BigInteger.One));
            builder.SetIssuerDN(name);
            builder.SetSubjectDN(name);
            builder.SetNotBefore(DateTime.UtcNow.AddDays(-1)); // часы телефонов расходятся
            builder.SetNotAfter(DateTime.UtcNow.AddDays(30));
            builder.SetPublicKey(pair.Public);
            var certificate = builder.Generate(new Asn1SignatureFactory("SHA256WITHECDSA", pair.Private, random));
            return new Certificate(pair.Private, certificate.CertificateStructure);
        }

        public static string FingerprintOf(X509CertificateStructure certificate)
        {
            var data = certificate.GetDerEncoded();
            var digest = new Sha256Digest();
            digest.BlockUpdate(data, 0, data.Length);
            var hash = new byte[32];
            digest.DoFinal(hash, 0);
            return string.Join(":", hash.Select(b => b.ToString("X2")));
        }
    }
}
