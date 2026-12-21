using Golub.TL;
using Golub.TL.Api;
using Golub.TLGen;

namespace Golub.Tests;

public class RoundTripTests
{
    const int RandomSamples = 30;

    static readonly Plan Api = Repository.Generator.Api;
    static readonly Plan Proto = Repository.Generator.Proto;

    [Fact]
    public void Every_selected_constructor_survives_round_trip()
    {
        Check(Api, Api.Selection.Types.Values.SelectMany(c => c));
        Check(Proto, Proto.Selection.Types.Values.SelectMany(c => c));
    }

    [Fact]
    public void Every_selected_method_survives_round_trip()
    {
        Check(Api, Api.Selection.Methods.Where(m => m.Result.Kind != TLKind.QueryResult));
        Check(Proto, Proto.Selection.Methods);
    }

    [Fact]
    public void Unsupported_constructors_are_kept_intact()
    {
        var unsupported = Api.Selection.Types.Keys.Where(Api.HasOpaqueClass)
            .SelectMany(t => Api.Schema.Types[t].Except(Api.Selection.Types[t])).ToList();
        Assert.NotEmpty(unsupported);
        Check(Api, unsupported, (c, value, data) =>
        {
            Assert.Equal(c.Id, value.Constructor);
            Assert.Equal(data, Assert.IsAssignableFrom<ITLOpaque>(value).Raw);
        });
    }

    [Fact]
    public void Skip_table_covers_every_constructor()
    {
        var random = new RandomObjects(Api, 2);
        for (var type = 0; type < Api.SkipTypes.Count; type++)
        {
            foreach (var c in Api.Schema.Types[Api.SkipTypes[type]])
            {
                foreach (var optional in new[] { Optional.None, Optional.All, Optional.Random })
                {
                    var data = random.Create(c, optional);
                    var r = new TLReader(data);
                    Assert.True(data.AsSpan().SequenceEqual(r.ReadOpaque(ApiSchema.SkipTable, type)), c.Name);
                    Assert.Equal(0, r.Remaining);
                }
            }
        }
    }

    static void Check(Plan plan, IEnumerable<TLCombinator> combinators, Action<TLCombinator, TLObject, byte[]> also = null)
    {
        var random = new RandomObjects(plan, 1);
        var failures = new List<string>();
        foreach (var c in combinators)
        {
            var modes = new[] { Optional.None, Optional.All }.Concat(Enumerable.Repeat(Optional.Random, RandomSamples));
            foreach (var optional in modes)
            {
                var data = random.Create(c, optional);
                try
                {
                    var r = new TLReader(data);
                    var value = Repository.Read(plan, c, r);
                    Assert.Equal(0, r.Remaining);
                    Assert.Equal(c.Id, value.Constructor);
                    Assert.Equal(data, value.ToBytes());
                    also?.Invoke(c, value, data);
                }
                catch (Exception e) when (e is TLException or Xunit.Sdk.XunitException)
                {
                    failures.Add($"{c.Name} ({optional}): {e.Message}");
                    break;
                }
            }
        }
        Assert.True(failures.Count == 0, string.Join('\n', failures));
    }
}
