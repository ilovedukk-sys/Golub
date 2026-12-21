using System.Collections;
using System.Text.Json;
using Golub.TL;
using Golub.TLGen;

namespace Golub.Tests;

/// <summary>Сверка с Telethon — независимой реализацией TL. Данные создаёт tools/telethon-fixtures.py.</summary>
public class TelethonTests
{
    static readonly Plan Plan = Repository.Generator.Api;
    static readonly Dictionary<uint, TLCombinator> ById =
        Plan.Schema.Constructors.Values.Concat(Plan.Schema.Methods.Values).ToDictionary(c => c.Id);

    [Fact]
    public void Objects_written_by_telethon_are_read_correctly()
    {
        var checkedNames = new HashSet<string>();
        foreach (var line in Repository.Fixture("telethon.jsonl"))
        {
            using var json = JsonDocument.Parse(line);
            var data = Convert.FromHexString(json.RootElement.GetProperty("hex").GetString());
            var name = json.RootElement.GetProperty("name").GetString();
            var c = ById[BitConverter.ToUInt32(data)];
            Assert.Equal(name, c.Name);

            var r = new TLReader(data);
            var value = Repository.Read(Plan, c, r);
            Assert.True(r.Remaining == 0, $"{name}: осталось {r.Remaining} байт");
            Compare(json.RootElement.GetProperty("value"), value, name);
            Assert.True(data.AsSpan().SequenceEqual(value.ToBytes()), name + ": записано иначе");
            checkedNames.Add(name);
        }
        Assert.True(checkedNames.Count > 500, $"Проверено всего {checkedNames.Count}");
    }

    static void Compare(JsonElement expected, object actual, string path)
    {
        switch (actual)
        {
            case ITLOpaque:
                return; // Неподдерживаемый объект сверяется только побайтно.
            case TLObject value:
                var c = ById[value.Constructor];
                var matched = 0;
                foreach (var field in c.Fields.Where(f => f.Type.Kind != TLKind.Flags && !Plan.IsOmitted(c, f)))
                {
                    var member = value.GetType().GetField(Plan.MemberOf(c, field)).GetValue(value);
                    if (expected.TryGetProperty(field.Name, out var item))
                    {
                        Assert.True(member != null, $"{path}.{field.Name}: значение не прочитано");
                        Compare(item, member, $"{path}.{field.Name}");
                        matched++;
                    }
                    else
                    {
                        Assert.True(member is null or false, $"{path}.{field.Name}: лишнее значение {member}");
                    }
                }
                Assert.True(expected.EnumerateObject().Count() == matched, path + ": сверены не все поля");
                return;
            case string text:
                Assert.Equal(expected.GetString(), text);
                return;
            case byte[] bytes:
                Assert.Equal(expected.GetString(), "hex:" + Convert.ToHexStringLower(bytes));
                return;
            case IList list:
                Assert.Equal(expected.GetArrayLength(), list.Count);
                for (var i = 0; i < list.Count; i++)
                    Compare(expected[i], list[i], $"{path}[{i}]");
                return;
            case bool flag:
                Assert.True(expected.GetBoolean() == flag, path);
                return;
            case int number:
                Assert.True(expected.GetInt32() == number, path);
                return;
            case long number:
                Assert.True(expected.GetInt64() == number, path);
                return;
            case double number:
                Assert.True(expected.GetDouble() == number, path);
                return;
            default:
                throw new NotSupportedException(path);
        }
    }
}
