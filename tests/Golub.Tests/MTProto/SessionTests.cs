using System.Security.Cryptography;
using Golub.MTProto;
using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Api.Methods;
using Golub.TL.Proto;
using Golub.TL.Proto.Methods;

namespace Golub.Tests;

/// <summary>Работа сессии при сбоях связи, часов и самого сервера.</summary>
public class SessionTests : ClientFixture
{
    [Fact]
    public async Task Parallel_calls_get_their_own_answers()
    {
        var client = NewClient();
        await Task.WhenAll(Enumerable.Range(1, 3000).Select(n => Call(client, n)));
        AssertExecutedOnce(Enumerable.Range(1, 3000));
        Assert.Empty(Errors);
        await Until(() => Server.UnacknowledgedCount == 0);
    }

    [Fact]
    public async Task Calls_made_before_the_connection_share_packets()
    {
        var connected = new TaskCompletionSource();
        Server.Reachable = connected.Task;
        var client = NewClient();
        var calls = Enumerable.Range(1, 3000).Select(n => Call(client, n)).ToList();
        connected.SetResult();
        await Task.WhenAll(calls);
        AssertExecutedOnce(Enumerable.Range(1, 3000));
        // В пакет помещается не больше тысячи сообщений, а место занимают и служебные.
        Assert.InRange(Server.Calls.Select(c => c.Packet).Distinct().Count(), 3, 5);
        Assert.Empty(Errors);
        await Until(() => Server.UnacknowledgedCount == 0);
    }

    [Fact]
    public async Task Large_requests_are_split_into_packets()
    {
        Server.OnCall = call =>
        {
            var part = UploadSaveFilePart.ReadBody(call.Body);
            Assert.All(part.Bytes, b => Assert.Equal((byte)part.FilePart, b));
            return new TLOpaque(BitConverter.GetBytes(0x997275b5)); // boolTrue
        };
        var client = NewClient();
        var answers = await Task.WhenAll(Enumerable.Range(1, 8).Select(n => client.CallAsync(
            new UploadSaveFilePart { FilePart = n, Bytes = [.. Enumerable.Repeat((byte)n, 300_000)] }, TestContext.Current.CancellationToken)));
        Assert.All(answers, Assert.True);
        Assert.Equal(Enumerable.Range(1, 8).Count(), Server.Calls.Count);
    }

    /// <summary>Медленная связь: пакет приходит и уходит понемногу.</summary>
    sealed class SlowSockets(ISocketFactory inner) : ISocketFactory
    {
        public async Task<ISocket> ConnectAsync(string host, int port) => new SlowSocket(await inner.ConnectAsync(host, port));

        sealed class SlowSocket(ISocket inner) : ISocket
        {
            public async Task<int> ReadAsync(byte[] buffer, int offset, int count)
            {
                await Task.Delay(1);
                return await inner.ReadAsync(buffer, offset, Math.Min(count, 1000));
            }

            public async Task WriteAsync(byte[] buffer, int offset, int count)
            {
                await Task.Delay(count / 500);
                await inner.WriteAsync(buffer, offset, count);
            }

            public void Dispose() => inner.Dispose();
        }
    }

    [Fact]
    public async Task Slow_transfer_is_not_taken_for_silence()
    {
        Timings.SilenceTimeout = TimeSpan.FromMilliseconds(200);
        Sockets = new SlowSockets(Server);
        var content = new byte[500_000];
        Random.Shared.NextBytes(content);
        Server.OnCall = call => call.Method == UploadGetFile.TLId
            ? new UploadFile { Type = new TL.Api.StorageFilePartial(), Bytes = content }
            : new TLOpaque(BitConverter.GetBytes(0x997275b5)); // boolTrue
        var client = NewClient();
        var location = new InputDocumentFileLocation { FileReference = [], ThumbSize = "" };
        var time = System.Diagnostics.Stopwatch.StartNew();
        var file = (UploadFile)await client.CallAsync(new UploadGetFile { Location = location, Limit = 500_000 }, TestContext.Current.CancellationToken);
        Assert.Equal(content, file.Bytes);
        Assert.True(await client.CallAsync(new UploadSaveFilePart { Bytes = content }, TestContext.Current.CancellationToken));
        Assert.True(time.Elapsed > 4 * Timings.SilenceTimeout, $"Тест слишком быстрый: {time.Elapsed}");
        Assert.Empty(Errors);
        Assert.Equal(1, Server.ConnectionCount);
    }

    [Fact]
    public async Task Compressed_answers_are_unpacked()
    {
        Server.GzipAnswers = true;
        await Call(NewClient(), 1);
    }

    [Fact]
    public async Task Connection_is_initialized_once_per_session()
    {
        var client = NewClient();
        await Call(client, 1);
        await Call(client, 2);
        await Call(client, 3);
        var init = Assert.Single(Server.Calls, c => c.Init != null).Init;
        Assert.Equal(new(ApiSchema.Layer, 42, "Lumia 930", "Windows Phone 8.1", "0.1", "ru", "", "ru"), init);
    }

    [Fact]
    public async Task Rpc_error_reaches_the_caller()
    {
        Server.OnCall = _ => new RpcError { ErrorCode = 400, ErrorMessage = "PHONE_CODE_INVALID" };
        var client = NewClient();
        var error = await Assert.ThrowsAsync<RpcException>(() => Call(client, 1));
        Assert.Equal((400, "PHONE_CODE_INVALID", "PHONE_CODE_INVALID", 0), (error.Code, error.Error, error.Type, error.Parameter));
        Server.GzipAnswers = true;
        await Assert.ThrowsAsync<RpcException>(() => Call(client, 1));
    }

    [Fact]
    public async Task Unreadable_answer_fails_only_its_own_call()
    {
        Server.OnCall = call => call.Method == HelpGetConfig.TLId ? new Pong() : FakeServer.Echo(call);
        var client = NewClient();
        await Assert.ThrowsAsync<TLException>(() => client.CallAsync(new HelpGetConfig(), TestContext.Current.CancellationToken));
        Server.OnCall = _ => new GzipPacked { PackedData = [1, 2, 3] };
        await Assert.ThrowsAsync<TLException>(() => Call(client, 1));
        Server.OnCall = _ => new GzipPacked { PackedData = GzipPacked.Read(new TLReader(FakeServer.Gzip(new byte[20_000_000]))).PackedData };
        await Assert.ThrowsAsync<TLException>(() => Call(client, 1));
        Server.OnCall = FakeServer.Echo;
        await Call(client, 2);
        Assert.Empty(Errors);
    }

    [Fact]
    public async Task New_salt_is_used_and_saved()
    {
        var client = NewClient();
        await Call(client, 1);
        Server.Salt = 777;
        await Task.WhenAll(Call(client, 2), Call(client, 3));
        AssertExecutedOnce(1, 2, 3);
        await Until(() => Store.States[2].Salt == 777);
        Assert.Empty(Errors);
    }

    [Fact]
    public async Task Call_fails_if_the_server_rejects_it_every_time()
    {
        var client = NewClient();
        await Call(client, 1);
        Server.OnSend = packet =>
        {
            Server.Salt++; // клиент узнаёт соль, которая уже устарела
            return packet;
        };
        Server.Salt++;
        await Assert.ThrowsAsync<MtpTransportException>(() => Call(client, 2));
        AssertExecutedOnce(1);
    }

    [Theory]
    [InlineData(-3600)]
    [InlineData(3600)]
    [InlineData(-400 * 86400)]
    public async Task Wrong_phone_clock_is_corrected(int seconds)
    {
        PhoneClockError = TimeSpan.FromSeconds(seconds);
        await Call(NewClient(), 1);
        Assert.InRange(Store.States[2].TimeOffset, -seconds - 5, -seconds + 5);

        // Часы перевели, пока приложение не работало, и сохранённая поправка больше не верна.
        PhoneClockError = TimeSpan.Zero;
        var client = NewClient();
        await Task.WhenAll(Call(client, 2), Call(client, 3));
        // И ещё раз — уже во время работы.
        PhoneClockError = TimeSpan.FromSeconds(-seconds);
        await Task.WhenAll(Call(client, 4), Call(client, 5));
        AssertExecutedOnce(1, 2, 3, 4, 5);
    }

    [Theory]
    [InlineData(18)]
    [InlineData(19)]
    [InlineData(20)]
    [InlineData(35)]
    [InlineData(64)]
    public async Task Rejected_message_is_sent_again(int code)
    {
        var client = NewClient();
        await Call(client, 1);
        Server.RejectWith = code;
        await Task.WhenAll(Call(client, 2), Call(client, 3));
        AssertExecutedOnce(1, 2, 3);
        Assert.Equal(1, Server.SessionCount);
    }

    [Fact]
    public async Task One_message_of_a_container_can_be_rejected_repeatedly()
    {
        var isReady = false;
        Server.OnCall = call =>
        {
            var echo = (MessagesAffectedMessages)FakeServer.Echo(call);
            return echo.Pts == 2 || isReady ? echo : null; // на первый запрос ответа пока нет
        };
        Server.RejectLastCalls = 3;
        var client = NewClient();
        var first = Call(client, 1);
        await Call(client, 2); // оба ушли в одном контейнере: соединения ещё не было
        Assert.Equal(0, Server.RejectLastCalls);
        Assert.False(first.IsCompleted);

        isReady = true;
        Server.ForgetSessions();
        Server.DropConnections();
        await first;
        AssertExecutedOnce(1, 2);
    }

    [Theory]
    [InlineData(32)]
    [InlineData(33)]
    public async Task Broken_numbering_starts_a_new_session(int code)
    {
        var client = NewClient();
        await Call(client, 1);
        Server.RejectWith = code;
        await Call(client, 2);
        await Call(client, 3);
        AssertExecutedOnce(1, 2, 3);
        Assert.Equal(2, Server.SessionCount);
        Assert.Equal(1, Server.KeysCreated);
    }

    [Fact]
    public async Task Lost_request_is_sent_again()
    {
        var client = NewClient();
        await Call(client, 1);
        var losses = 3;
        Server.LosePacketWith = id => id == MessagesDeleteMessages.TLId && losses-- > 0;
        await Task.WhenAll(Call(client, 2), Call(client, 3));
        AssertExecutedOnce(1, 2, 3);
    }

    [Fact]
    public async Task Lost_answer_does_not_repeat_the_action()
    {
        var client = NewClient();
        await Call(client, 1);
        Server.HoldAnswers = true;
        var calls = Task.WhenAll(Call(client, 2), Call(client, 3));
        await Until(() => Server.Executed.Count == 3);
        Server.HoldAnswers = false;
        Server.DropConnections();
        await calls;
        AssertExecutedOnce(1, 2, 3);
    }

    [Fact]
    public async Task Nothing_is_lost_or_repeated_when_the_connection_keeps_breaking()
    {
        var client = NewClient();
        await Call(client, 1);
        using var stop = new CancellationTokenSource();
        var breaker = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                await Task.Delay(Random.Shared.Next(1, 40));
                Server.DropConnections();
            }
        }, TestContext.Current.CancellationToken);
        await Task.WhenAll(Enumerable.Range(2, 400).Select(async n =>
        {
            await Task.Delay(Random.Shared.Next(2000));
            await Call(client, n);
        }));
        stop.Cancel();
        await breaker;
        AssertExecutedOnce(Enumerable.Range(1, 401));
        Assert.True(Server.ConnectionCount > 20, $"Соединений: {Server.ConnectionCount}");
        await Until(() => Server.UnacknowledgedCount == 0);
    }

    [Fact]
    public async Task Restarted_server_gets_the_calls_again()
    {
        var client = NewClient();
        var lost = 0;
        client.UpdatesLost += () => Interlocked.Increment(ref lost);
        await Call(client, 1);
        await Until(() => lost == 1);

        Server.OnCall = _ => null; // запросы приняты, но ответов нет
        var call = Call(client, 2);
        await Until(() => Server.Calls.Count == 2);
        Server.ForgetSessions();
        Server.OnCall = FakeServer.Echo;
        Server.DropConnections();
        await call;
        AssertExecutedOnce(1, 2);
        await Until(() => lost == 2);
        Assert.Equal(1, Server.KeysCreated);
    }

    [Fact]
    public async Task Forgotten_session_is_noticed_without_a_disconnect()
    {
        Timings.SilenceTimeout = TimeSpan.FromMinutes(1); // чтобы не помог вопрос о состоянии запросов
        var client = NewClient();
        await Call(client, 1);
        Server.OnCall = _ => null;
        var call = Call(client, 2);
        await Until(() => Server.Calls.Count == 2);
        Server.ForgetSessions();
        Server.OnCall = FakeServer.Echo;
        await Call(client, 3); // сервер отвечает new_session_created
        await call;
        AssertExecutedOnce(1, 2, 3);
        Assert.Empty(Errors);
    }

    [Fact]
    public async Task Connection_not_inited_is_fixed_silently()
    {
        var client = NewClient();
        await Call(client, 1);
        Server.OnCall = call => call.Init == null ? new RpcError { ErrorCode = 400, ErrorMessage = "CONNECTION_NOT_INITED" } : FakeServer.Echo(call);
        await Call(client, 2);
        AssertExecutedOnce(1, 2);
    }

    [Fact]
    public async Task Announced_answer_is_requested()
    {
        Server.AnnounceAnswers = true;
        await Call(NewClient(), 1);
        Assert.Contains(MsgResendReq.TLId, Server.Received);
        AssertExecutedOnce(1);
        await Until(() => Server.UnacknowledgedCount == 0);
    }

    [Fact]
    public async Task Server_can_ask_about_message_state()
    {
        var client = NewClient();
        await Call(client, 1);
        Server.SendToAll(new MsgsStateReq { MsgIds = [1, 3, long.MaxValue] });
        await Until(() => Server.Received.Contains(MsgsStateInfo.TLId));
    }

    [Fact]
    public async Task Damaged_packets_are_never_accepted()
    {
        var client = NewClient();
        await Call(client, 1);
        var damages = 0;
        Server.OnSend = packet =>
        {
            if (damages < 20)
                packet[damages++ * 7 % packet.Length] ^= 0x10;
            return packet;
        };
        await Task.WhenAll(Enumerable.Range(2, 20).Select(n => Call(client, n)));
        AssertExecutedOnce(Enumerable.Range(1, 21));
        Assert.NotEmpty(Errors);
        Assert.All(Errors, e => Assert.IsType<MtpSecurityException>(e));
    }

    [Fact]
    public async Task Garbage_from_the_network_is_survived()
    {
        var client = NewClient();
        await Call(client, 1);
        var garbage = 30;
        Server.OnSend = packet => garbage-- > 0 ? RandomNumberGenerator.GetBytes(20 + garbage * 13) : packet;
        await Call(client, 2);
        AssertExecutedOnce(1, 2);
    }

    [Fact]
    public async Task Message_of_another_session_is_refused()
    {
        var client = NewClient();
        await Call(client, 1);
        var count = 0;
        Server.AnswerSessionId = id => count++ == 0 ? id + 1 : id;
        await Call(client, 2);
        Assert.IsType<MtpSecurityException>(Assert.Single(Errors));
        AssertExecutedOnce(1, 2);
    }

    [Fact]
    public async Task Even_message_number_from_the_server_is_refused()
    {
        var client = NewClient();
        await Call(client, 1);
        var count = 0;
        Server.AnswerMsgId = id => count++ == 0 ? id & ~1L : id;
        await Call(client, 2);
        Assert.IsType<MtpSecurityException>(Assert.Single(Errors));
        AssertExecutedOnce(1, 2);
    }

    [Fact]
    public async Task Updates_arrive_in_order_and_only_once()
    {
        var client = NewClient();
        var dates = new List<int>();
        client.Updates += u => dates.Add(((UpdateShort)u).Date);
        await Call(client, 1);
        var packets = new List<byte[]>();
        Server.OnSend = packet =>
        {
            packets.Add([.. packet]);
            return packet;
        };
        for (var i = 1; i <= 50; i++)
            Server.SendUpdate(new UpdateShort { Update = new UpdateContactsReset(), Date = i });
        // Посредник не может прочитать пакеты, но может повторить их.
        foreach (var packet in packets.ToArray())
            Server.Replay(packet);
        await Call(client, 2);
        await Until(() => dates.Count >= 50);
        await Call(client, 3);
        Assert.Equal(Enumerable.Range(1, 50), dates);
        Assert.Empty(Errors);
    }

    [Fact]
    public async Task Update_sent_while_offline_arrives_right_after_reconnect()
    {
        var client = NewClient();
        var received = 0;
        client.Updates += _ => Interlocked.Increment(ref received);
        await Call(client, 1);
        await Until(() => Server.UnacknowledgedCount == 0);
        Server.DropConnections();
        Server.SendUpdate(new UpdatesTooLong());
        await Until(() => received == 1); // клиент сам ничего не запрашивает
    }

    [Fact]
    public async Task Unreadable_update_is_reported_as_lost()
    {
        var client = NewClient();
        await Call(client, 1);
        var lost = 0;
        client.UpdatesLost += () => Interlocked.Increment(ref lost);
        Server.SendUpdate(new MessagesAffectedMessages());
        await Until(() => lost == 1);
        await Call(client, 2);
        Assert.Empty(Errors);
    }

    [Fact]
    public async Task Silent_connection_is_replaced()
    {
        Timings.SilenceTimeout = TimeSpan.FromMilliseconds(300);
        var client = NewClient();
        await Call(client, 1);
        Server.IsSilent = true;
        var call = Call(client, 2);
        await Until(() => Server.ConnectionCount >= 3);
        Server.IsSilent = false;
        await call;
        Assert.All(Errors, e => Assert.IsType<TimeoutException>(e));
        AssertExecutedOnce(1, 2);
    }

    [Fact]
    public async Task Idle_connection_is_kept_alive_by_pings()
    {
        Timings.PingInterval = TimeSpan.FromMilliseconds(100);
        Timings.SilenceTimeout = TimeSpan.FromMilliseconds(400);
        await Call(NewClient(), 1);
        await Until(() => Server.Received.Count(id => id == PingDelayDisconnect.TLId) >= 5);
        Assert.Empty(Errors);
        Assert.Equal(1, Server.ConnectionCount);
    }

    [Fact]
    public async Task Calls_wait_for_the_network()
    {
        Server.RefuseConnections = 5;
        var client = NewClient();
        var states = new List<bool>();
        client.ConnectionChanged += states.Add;
        await Call(client, 1);
        Assert.Equal([false, false, false, false, false, true], states);
    }

    [Fact]
    public async Task Cancelled_call_does_not_disturb_the_others()
    {
        var client = NewClient();
        Server.OnCall = _ => null;
        using var cancellation = new CancellationTokenSource();
        var call = client.CallAsync(new MessagesDeleteMessages { Id = [1] }, cancellation.Token);
        await Until(() => Server.Calls.Count == 1);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);

        // Отменённый до отправки запрос вообще не должен уйти.
        Server.OnCall = FakeServer.Echo;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.CallAsync(new MessagesDeleteMessages { Id = [2] }, new CancellationToken(true)));
        await Call(client, 3);
        AssertExecutedOnce(3);
    }

    [Fact]
    public async Task Paused_client_reconnects_at_once()
    {
        Timings.MinReconnectDelay = Timings.MaxReconnectDelay = TimeSpan.FromMinutes(1); // обычной попытки тест не дождётся
        var client = NewClient();
        await Call(client, 1);
        client.Pause();
        await Until(() => Server.ConnectionsTo(2) == 0);
        var call = Call(client, 2);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(call.IsCompleted);
        client.Reconnect();
        await call;

        // Сеть пропала, следующая попытка не скоро, но телефон сообщил, что сеть появилась.
        Server.RefuseConnections = 1;
        Server.DropConnections();
        await Until(() => Server.Locked(() => Server.RefuseConnections) == 0 || !Errors.IsEmpty);
        client.Reconnect();
        await Until(() => Server.Locked(() => Server.RefuseConnections) == 0);
        client.Reconnect();
        await Call(client, 3);

        // Живое соединение тоже меняется: старая сеть могла исчезнуть без предупреждения.
        var connections = Server.ConnectionCount;
        client.Reconnect();
        await Call(client, 4);
        await Until(() => Server.ConnectionCount == connections + 1);
        AssertExecutedOnce(1, 2, 3, 4);
    }

    [Fact]
    public async Task Paused_client_does_not_open_new_connections()
    {
        var client = NewClient();
        client.Pause();
        var call = Call(client, 1);
        var file = client.CallFileAsync(2, new MessagesDeleteMessages { Id = [2] }, TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(0, Server.ConnectionCount);
        client.Reconnect();
        await call;
        await file;
        AssertExecutedOnce(1, 2);

        // Приостановили посреди соединения: установленное сразу закрывается, и ошибкой это не считается.
        client.Pause();
        await Until(() => Server.ConnectionsTo(2) == 0 && Errors.Count == 2); // о закрытии уже установленных клиент сообщает чуть позже
        Errors.Clear();
        var reachable = new TaskCompletionSource();
        Server.Reachable = reachable.Task;
        client.Reconnect();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        client.Pause();
        reachable.SetResult();
        await Until(() => Server.ConnectionCount > 2 && Server.ConnectionsTo(2) == 0);
        Assert.Empty(Errors);

        // То же, если соединение так и не успело установиться или его начали заново: сменилась сеть или прокси.
        reachable = new TaskCompletionSource();
        Server.Reachable = reachable.Task;
        foreach (var change in new[] { client.Reconnect, client.Reconnect, client.Pause, client.Reconnect })
        {
            change();
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        Assert.Empty(Errors);
        call = Call(client, 3);
        reachable.SetResult();
        await call;
        Assert.Empty(Errors);

        client.Pause();
        client.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => Call(client, 4));
    }

    [Fact]
    public async Task Disposing_ends_waiting_calls()
    {
        var client = NewClient();
        Server.OnCall = _ => null;
        var call = Call(client, 1);
        await Until(() => Server.Calls.Count == 1);
        client.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => call);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => Call(client, 2));
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(1, Server.ConnectionCount);
    }

    [Fact]
    public async Task Single_key_error_is_not_a_logout()
    {
        var client = NewClient();
        await Call(client, 1);
        for (var i = 1; i <= 5; i++)
        {
            Server.SendTransportError(MtpTransportException.KeyNotFound);
            await Until(() => Errors.Count == i);
            await Call(client, 1 + i);
        }
        Assert.Equal(1, Server.KeysCreated);
    }

    [Fact]
    public async Task Forgotten_key_means_logout()
    {
        var client = NewClient();
        await Call(client, 1);
        var lost = new List<int>();
        client.AuthKeyLost += lost.Add;
        Server.ForgetKeys();
        await Assert.ThrowsAsync<AuthKeyLostException>(() => Call(client, 2));
        await Until(() => lost.Count == 1);
        Assert.Equal([2], lost);
        Assert.Null(Store.States[2].AuthKey);

        await Call(client, 3); // новый ключ, уже без входа в аккаунт
        Assert.Equal(2, Server.KeysCreated);
    }

    [Fact]
    public async Task Transport_flood_is_answered_with_a_pause()
    {
        Timings.MaxReconnectDelay = TimeSpan.FromSeconds(1);
        var client = NewClient();
        await Call(client, 1);
        Server.SendTransportError(MtpTransportException.Flood);
        await Until(() => Errors.Count == 1);
        var time = System.Diagnostics.Stopwatch.StartNew();
        await Call(client, 2);
        Assert.InRange(time.Elapsed.TotalSeconds, 0.8, 5);
    }
}
