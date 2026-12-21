using Golub.MTProto;
using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Proto;

namespace Golub.Tests;

/// <summary>Поведение клиента выше одной сессии: переезды между дата-центрами и повторы.</summary>
public class ClientTests : ClientFixture
{
    [Theory]
    [InlineData("PHONE_MIGRATE_4")]
    [InlineData("NETWORK_MIGRATE_4")]
    [InlineData("USER_MIGRATE_4")]
    public async Task Client_moves_to_the_right_dc(string error)
    {
        Server.OnCall = call => call.Dc == 4 ? FakeServer.Echo(call) : Error(303, error);
        var client = NewClient();
        await Call(client, 1);
        Assert.Equal((4, 4), (client.MainDc, Store.MainDc));
        await Call(client, 2);
        Assert.Equal([2, 4, 4], Server.Calls.Select(c => c.Dc));

        // После перезапуска приложение сразу обращается к нужному дата-центру.
        await Call(NewClient(), 3);
        Assert.Equal(4, Server.Calls[^1].Dc);
        Assert.Equal(2, Server.KeysCreated);
    }

    [Fact]
    public async Task Endless_moving_is_stopped()
    {
        Server.OnCall = call => Error(303, "USER_MIGRATE_" + (call.Dc % 5 + 1));
        await Assert.ThrowsAsync<RpcException>(() => Call(NewClient(), 1));
        Assert.Equal(4, Server.Calls.Count);
    }

    [Theory]
    [InlineData("FILE_MIGRATE_4")]
    [InlineData("USER_MIGRATE_77")] // такого дата-центра нет
    public async Task Other_moves_are_left_to_the_caller(string error)
    {
        Server.OnCall = _ => Error(303, error);
        var client = NewClient();
        var e = await Assert.ThrowsAsync<RpcException>(() => Call(client, 1));
        Assert.Equal(error, e.Error);
        Assert.Equal(2, client.MainDc);
    }

    [Fact]
    public async Task Other_dc_can_be_called_directly()
    {
        var client = NewClient();
        await Call(client, 1);
        await client.CallAsync(5, new TL.Api.Methods.MessagesDeleteMessages { Id = [2] }, TestContext.Current.CancellationToken);
        Assert.Equal([2, 5], Server.Calls.Select(c => c.Dc));
        Assert.Equal(2, client.MainDc);
    }

    [Fact]
    public async Task Short_flood_wait_is_waited_out()
    {
        var count = 0;
        Server.OnCall = call => count++ == 0 ? Error(420, "FLOOD_WAIT_1") : FakeServer.Echo(call);
        var time = System.Diagnostics.Stopwatch.StartNew();
        await Call(NewClient(), 1);
        Assert.True(time.Elapsed.TotalSeconds >= 0.95);
    }

    [Fact]
    public async Task Long_flood_wait_is_reported()
    {
        Server.OnCall = _ => Error(420, "FLOOD_WAIT_3600");
        var error = await Assert.ThrowsAsync<RpcException>(() => Call(NewClient(), 1));
        Assert.Equal(("FLOOD_WAIT", 3600), (error.Type, error.Parameter));

        // Короткие ожидания складываются: всего клиент ждёт не больше двух секунд.
        Server.OnCall = _ => Error(420, "FLOOD_WAIT_1");
        await Assert.ThrowsAsync<RpcException>(() => Call(NewClient(), 1));
        Assert.Equal(1 + 3, Server.Calls.Count);
    }

    [Theory]
    [InlineData(500, "RPC_CALL_FAIL")]
    [InlineData(-503, "Timeout")]
    public async Task Server_failure_is_retried(int code, string text)
    {
        var failures = 3;
        Server.OnCall = call => failures-- > 0 ? Error(code, text) : FakeServer.Echo(call);
        var client = NewClient();
        await Call(client, 1);
        failures = 4;
        await Assert.ThrowsAsync<RpcException>(() => Call(client, 2));
    }

    [Fact]
    public async Task New_addresses_replace_the_built_in_ones()
    {
        var client = NewClient();
        client.UpdateAddresses(new Config
        {
            DcOptions =
            [
                new DcOption { Id = 2, IpAddress = "2001::1", Port = 443, Ipv6 = true },
                new DcOption { Id = 2, IpAddress = "149.154.171.5", Port = 443 }, // в имитации это дата-центр 5
                new DcOption { Id = 2, IpAddress = "149.154.175.50", Port = 443 },
            ],
        });
        await Call(client, 1);
        Assert.Equal(5, Assert.Single(Server.Calls).Dc);
    }

    static TLObject Error(int code, string message) => new RpcError { ErrorCode = code, ErrorMessage = message };
}
