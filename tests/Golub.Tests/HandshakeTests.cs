using System.Numerics;
using System.Security.Cryptography;
using Golub.MTProto;
using Golub.TL;
using Golub.TL.Proto;
using Golub.TL.Proto.Methods;

namespace Golub.Tests;

/// <summary>Официальный пример создания ключа: https://core.telegram.org/mtproto/samples-auth_key</summary>
public class HandshakeTests
{
    static readonly byte[][] Messages =
        [.. Repository.Fixture("handshake.txt").Where(l => l.Length > 0 && l[0] != '#').Select(Convert.FromHexString)];

    static readonly byte[] Nonce = Convert.FromHexString("51A1143FC7A3666BE4BE54D6890A02DC");
    static readonly byte[] ServerNonce = Convert.FromHexString("63248F6748214EAB8A2F4CC876E11974");

    internal static ServerDHInnerData ServerInner => ServerDHInnerData.Read(new TLReader(Messages[7]));

    [Fact]
    public async Task Key_is_created_as_in_the_sample()
    {
        // Случайные значения берутся из примера в том же порядке, в котором их запрашивает клиент.
        var newNonce = Whole(Messages[6], PQInnerDataDc.Read).NewNonce;
        byte[] b = Messages[9], padding = Messages[10], authKey = Messages[11];
        var dataPadding = new byte[192 - Messages[6].Length];
        // Верхний байт результата RSA_PAD случаен, поэтому часть временных ключей не подошла бы; этот подходит.
        var crypto = new TestCrypto(Nonce, newNonce, dataPadding, TempKey(dataPadding), b, padding);

        var requests = new List<byte[]>();
        var creator = new AuthKeyCreator(request =>
        {
            requests.Add(request);
            return Task.FromResult<byte[]>([.. Messages[requests.Count * 2 - 1]]);
        }, RsaKey.ForServers(isTest: false, crypto), crypto);
        await creator.CreateAsync(2);

        Assert.Equal(3, requests.Count);
        Assert.Equal(Messages[0], requests[0]);
        // encrypted_data здесь не сравнить: временный ключ в примере не раскрыт.
        Assert.Equal(Messages[2][..^256], requests[1][..^256]);
        Assert.Equal(Messages[4], requests[2]);
        Assert.Equal(authKey, creator.Key.Data);
        Assert.Equal(ServerInner.ServerTime, creator.ServerTime);
        Assert.Equal(Reference.Xor(newNonce.AsSpan(0, 8), ServerNonce.AsSpan(0, 8)), BitConverter.GetBytes(creator.Salt));

        static byte[] TempKey(byte[] dataPadding)
        {
            byte[] data = [.. Messages[6], .. dataPadding];
            for (var i = 0; ; i++)
            {
                var key = BitConverter.GetBytes(i).Concat(new byte[28]).ToArray();
                byte[] plain = [.. data.Reverse(), .. SHA256.HashData([.. key, .. data])];
                if (Reference.Xor(key, SHA256.HashData(Reference.Ige(plain, key, new byte[32], encrypt: true)))[0] < 0x80)
                    return key;
            }
        }
    }

    [Fact]
    public void Client_requests_are_written_byte_for_byte()
    {
        Assert.Equal(Messages[0], new ReqPqMulti { Nonce = Nonce }.ToBytes());

        var request = Body(Messages[2], ReqDHParams.TLId, ReqDHParams.ReadBody);
        Assert.Equal(1786331737u, BigEndian(request.P));
        Assert.Equal(1880278339u, BigEndian(request.Q));
        Assert.Equal(256, request.EncryptedData.Length);
        Assert.Equal(Messages[2], request.ToBytes());

        var final = Body(Messages[4], SetClientDHParams.TLId, SetClientDHParams.ReadBody);
        Assert.Equal(ServerNonce, final.ServerNonce);
        Assert.Equal(Messages[4], final.ToBytes());
    }

    [Fact]
    public void Server_answers_are_read()
    {
        var pq = Assert.IsType<ResPQ>(Whole(Messages[1], ProtoSchema.Read));
        Assert.Equal(Nonce, pq.Nonce);
        Assert.Equal(ServerNonce, pq.ServerNonce);
        Assert.Equal(3358800871349344843, BigEndian(pq.Pq));
        Assert.NotEmpty(pq.ServerPublicKeyFingerprints);

        var parameters = Whole(Messages[3], r => new ReqDHParams().ReadResult(r));
        Assert.Equal(592, parameters.EncryptedAnswer.Length);

        var answer = Assert.IsType<DhGenOk>(Whole(Messages[5], r => new SetClientDHParams().ReadResult(r)));
        Assert.Equal(16, answer.NewNonceHash1.Length);
        Assert.Equal(Messages[5], answer.ToBytes());
    }

    [Fact]
    public void Encrypted_parts_are_read()
    {
        var inner = Whole(Messages[6], PQInnerDataDc.Read);
        Assert.Equal(BigEndian(inner.Pq), BigEndian(inner.P) * BigEndian(inner.Q));
        Assert.Equal(32, inner.NewNonce.Length);
        Assert.Equal(Messages[6], inner.ToBytes());

        // В примере после объекта идёт заполнение до размера блока AES.
        var server = ServerDHInnerData.Read(new TLReader(Messages[7]));
        Assert.Equal(3, server.G);
        Assert.Equal(256, server.DhPrime.Length);
        Assert.Equal(256, server.GA.Length);

        var client = Whole(Messages[8], ClientDHInnerData.Read);
        Assert.Equal(0, client.RetryId);
        Assert.Equal(Messages[8], client.ToBytes());
    }

    static T Whole<T>(byte[] data, Func<TLReader, T> read)
    {
        var r = new TLReader(data);
        var result = read(r);
        Assert.Equal(0, r.Remaining);
        return result;
    }

    static T Body<T>(byte[] data, uint id, Func<TLReader, T> read) => Whole(data, r =>
    {
        Assert.Equal(id, r.ReadUInt32());
        return read(r);
    });

    static BigInteger BigEndian(byte[] value) => new(value, isUnsigned: true, isBigEndian: true);
}
