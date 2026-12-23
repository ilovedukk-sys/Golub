using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

public class BinaryFormatTests
{
    [Theory]
    [InlineData(0, 4)]
    [InlineData(1, 4)]
    [InlineData(3, 4)]
    [InlineData(4, 8)]
    [InlineData(253, 256)]
    [InlineData(254, 260)]
    [InlineData(256, 260)]
    [InlineData(70000, 70004)]
    public void Byte_strings_are_padded_to_four_bytes(int length, int written)
    {
        var value = Enumerable.Range(0, length).Select(i => (byte)(i + 1)).ToArray();
        var w = new TLWriter();
        w.WriteBytes(value, "x");
        w.WriteInt32(-2);
        Assert.Equal(written + 4, w.Length);

        var r = new TLReader(w.ToArray());
        Assert.Equal(value, r.ReadBytes());
        Assert.Equal(-2, r.ReadInt32());
        Assert.Equal(0, r.Remaining);
    }

    [Fact]
    public void Numbers_are_little_endian()
    {
        var w = new TLWriter();
        w.WriteInt32(-2);
        w.WriteInt64(0x0102030405060708);
        w.WriteDouble(1.5);
        w.WriteString("abc", "x");
        Assert.Equal("FEFFFFFF" + "0807060504030201" + "000000000000F83F" + "03616263", Convert.ToHexString(w.ToArray()));
    }

    [Theory]
    [InlineData(long.MinValue)]
    [InlineData(-1)]
    [InlineData(0x00000000ffffffff)]
    [InlineData(long.MaxValue)]
    public void Long_keeps_sign_and_both_halves(long value)
    {
        var w = new TLWriter();
        w.WriteInt64(value);
        Assert.Equal(value, new TLReader(w.ToArray()).ReadInt64());
    }

    /// <summary>Байты собраны вручную по определениям методов.</summary>
    [Fact]
    public void Wrapped_request_is_written_in_order()
    {
        var request = new InvokeWithLayer<Config>
        {
            Layer = 236,
            Query = new InitConnection<Config>
            {
                ApiId = 1, DeviceModel = "a", SystemVersion = "b", AppVersion = "c",
                SystemLangCode = "d", LangPack = "", LangCode = "e", Query = new HelpGetConfig(),
            },
        };
        Assert.Equal(
            "0D0D9BDA" + "EC000000" + "A95ECDC1" + "00000000" + "01000000" +
            "01610000" + "01620000" + "01630000" + "01640000" + "00000000" + "01650000" + "6B18F9C4",
            Convert.ToHexString(request.ToBytes()));
    }

    [Fact]
    public void Result_type_follows_the_wrapped_method()
    {
        TLMethod<bool> request = new InvokeWithoutUpdates<bool> { Query = new AccountUpdateStatus { Offline = true } };
        Assert.True(request.ReadResult(new TLReader(Convert.FromHexString("B5757299"))));
    }

    [Fact]
    public void Missing_required_field_is_named_in_the_error()
    {
        var error = Assert.Throws<TLException>(() => new MessagesSendMessage { Peer = new InputPeerSelf() }.ToBytes());
        Assert.Contains("message", error.Message);
    }

    /// <summary>У srp_B и srp_id общий бит флага: заполнить одно без другого нельзя.</summary>
    [Fact]
    public void Fields_sharing_a_flag_must_be_set_together()
    {
        var password = new AccountPassword
        {
            SrpId = 1, CurrentAlgo = new PasswordKdfAlgoUnknown(), NewAlgo = new PasswordKdfAlgoUnknown(),
            NewSecureAlgo = new SecurePasswordKdfAlgoUnknown(), SecureRandom = [],
        };
        Assert.Contains("srp_B", Assert.Throws<TLException>(password.ToBytes).Message);
    }

    [Fact]
    public void Int128_must_have_exact_size() =>
        Assert.Throws<TLException>(() => new Golub.TL.Proto.Methods.ReqPqMulti { Nonce = new byte[15] }.ToBytes());
}
