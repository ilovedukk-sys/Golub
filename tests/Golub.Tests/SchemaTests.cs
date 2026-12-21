using Golub.TLGen;

namespace Golub.Tests;

public class SchemaTests
{
    [Theory]
    [InlineData("resPQ#05162463 nonce:int128 server_nonce:int128 pq:string server_public_key_fingerprints:Vector<long> = ResPQ;", 0x05162463u)]
    [InlineData("future_salts#ae500895 req_msg_id:long now:int salts:vector<future_salt> = FutureSalts;", 0xae500895u)]
    [InlineData("invokeWithLayer#da9b0d0d {X:Type} layer:int query:!X = X;", 0xda9b0d0du)]
    [InlineData("replyKeyboardHide#a03e5b85 flags:# selective:flags.2?true = ReplyMarkup;", 0xa03e5b85u)]
    [InlineData("upload.saveFilePart#b304a621 file_id:long file_part:int bytes:bytes = Bool;", 0xb304a621u)]
    public void Id_is_crc32_of_definition(string line, uint expected) => Assert.Equal(expected, Schema.ComputeId(line));

    [Fact]
    public void Lines_with_wrong_id_are_rejected()
    {
        var schema = Schema.Parse("peerUser#59511722 user_id:long = Peer;\npeerFake#59511723 user_id:long = Peer;");
        Assert.Equal(["peerUser"], schema.Constructors.Keys);
        Assert.Equal(["peerFake"], schema.Rejected);
    }

    [Theory]
    [InlineData("x a:int = X y z")]
    [InlineData("x#00000001 a: = Y;")]
    public void Malformed_lines_are_errors(string text)
    {
        // Чтобы строка дошла до разбора полей, её идентификатор должен быть верным.
        text = text.Replace("00000001", Schema.ComputeId(text).ToString("x8"));
        Assert.Throws<SchemaException>(() => Schema.Parse(text));
    }

    [Fact]
    public void Only_tdlib_service_lines_are_rejected_in_api_schema() =>
        Assert.All(Repository.Generator.Api.Schema.Rejected, name => Assert.True(
            name.EndsWith("Prefix") || name.EndsWith("Legacy") || name.StartsWith("test.") ||
            name is "ipPortSecret" or "accessPointRule" or "help.configSimple", name));

    [Theory]
    [InlineData("[methods]\nnoSuch.method", "Нет такого метода")]
    [InlineData("[methods]\nmessages.getDialogs", "нужен тип InputPeer")]
    [InlineData("[methods]\nauth.logOut", "Ответ auth.logOut")]
    [InlineData("[methods]\nauth.logOut\n[types]\nauth.LoggedOut: *\nPeer: *", "Тип Peer выбран, но нигде")]
    [InlineData("[methods]\nauth.logOut\n[types]\nauth.LoggedOut: peerUser", "нет конструктора peerUser")]
    public void Selection_mistakes_are_reported(string selection, string message)
    {
        var schema = Repository.Generator.Api.Schema;
        var error = Assert.Throws<SchemaException>(() => new Plan(schema, Selection.Parse(selection, schema)));
        Assert.Contains(message, error.Message);
    }
}

public class SelectionTests
{
    /// <summary>
    /// Если не прочитать pts из обновления, клиент решит, что пропустил сообщения. Исключение —
    /// обновления, которые получают только боты, и qts, которых без секретных чатов почти нет.
    /// </summary>
    [Fact]
    public void Every_user_update_with_pts_is_selected()
    {
        var plan = Repository.Generator.Api;
        var missing = plan.Schema.Types["Update"]
            .Where(c => c.Fields.Any(f => f.Name == "pts"))
            .Except(plan.Selection.Types["Update"])
            .Select(c => c.Name);
        Assert.Empty(missing);
    }

    [Fact]
    public void Generated_files_match_schema() =>
        Assert.Empty(Generator.Load(Repository.Root).Write(checkOnly: true));
}
