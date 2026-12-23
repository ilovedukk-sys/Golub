using System.Numerics;
using System.Security.Cryptography;
using Golub.Client;
using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

// Звонки: сервер и телефон собеседника. Ключ собеседник считает сам, по документации.
sealed partial class FakeTelegram
{
    const long CallId = 9001, CallHash = 77;

    long _callPeer;
    bool _isCallOutgoing; // звонит владелец аккаунта
    byte[] _promisedHash;
    BigInteger _peerSecret;
    PhoneCallProtocol _callProtocol;

    /// <summary>Что сервер узнал о звонке.</summary>
    public List<string> CallLog { get; } = [];

    public byte[] CallKey { get; private set; }

    /// <summary>Число звонящего: от него зависят картинки для сверки.</summary>
    public byte[] CallerPublic { get; private set; }

    public PhoneConnectionBase[] CallServers = [];
    public bool IsDirectCall = true;
    public bool IsCallRinging = true;

    /// <summary>Собеседник подменил своё число после обещания.</summary>
    public bool IsCallerCheating;

    /// <summary>Пакет от клиента собеседнику.</summary>
    public Action<byte[]> OnCallSignal = _ => { };

    static byte[] Open(BigInteger secret) => Bytes256(BigInteger.ModPow(3, secret, P));

    static long KeyFingerprint(byte[] key) => BitConverter.ToInt64(SHA1.HashData(key), 12);

    /// <summary>Собеседник звонит владельцу аккаунта.</summary>
    public void Call(long from, int age = 0) => _server.Locked(() =>
    {
        (_callPeer, _isCallOutgoing) = (from, false);
        _peerSecret = Number(RandomNumberGenerator.GetBytes(256));
        CallerPublic = Open(_peerSecret);
        Send(new UpdatePhoneCall
        {
            PhoneCall = new PhoneCallRequested
            {
                Id = CallId, AccessHash = CallHash, Date = (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds() - age, AdminId = from, ParticipantId = SelfId,
                GAHash = SHA256.HashData(CallerPublic), Protocol = new PhoneCallProtocol { LibraryVersions = ["9.0.0"] },
            },
        });
    });

    /// <summary>Собеседник снимает трубку.</summary>
    public void AnswerCall() => _server.Locked(() =>
    {
        _peerSecret = Number(RandomNumberGenerator.GetBytes(256));
        Send(new UpdatePhoneCall
        {
            PhoneCall = new PhoneCallAccepted { Id = CallId, AccessHash = CallHash, Date = Now, AdminId = SelfId, ParticipantId = _callPeer, GB = Open(_peerSecret), Protocol = _callProtocol },
        });
    });

    public void EndCall(PhoneCallDiscardReasonBase reason) => _server.Locked(() => Send(new UpdatePhoneCall { PhoneCall = new PhoneCallDiscarded { Id = CallId, Reason = reason } }));

    public void SignalCall(byte[] packet) => _server.Locked(() => Send(new UpdatePhoneCallSignalingData { PhoneCallId = CallId, Data = packet }));

    PhoneCallWaiting Waiting(bool isReceived) => new()
    {
        Id = CallId, AccessHash = CallHash, Date = Now, AdminId = _isCallOutgoing ? SelfId : _callPeer, ParticipantId = _isCallOutgoing ? _callPeer : SelfId,
        Protocol = _callProtocol ?? new() { LibraryVersions = [] }, ReceiveDate = isReceived ? Now : null,
    };

    PhoneCall Ready(byte[] shown) => new()
    {
        Id = CallId, AccessHash = CallHash, Date = Now, AdminId = SelfId, ParticipantId = _callPeer, GAOrB = shown, KeyFingerprint = KeyFingerprint(CallKey),
        Protocol = _callProtocol, Connections = CallServers, StartDate = Now, P2pAllowed = IsDirectCall,
    };

    TLObject Answer(PhoneCallBase call) => new PhonePhoneCall { PhoneCall = call, Users = [.. Users.Values] };

    TLObject AnswerCalls(ServerCall call)
    {
        void Check(InputPhoneCall peer) => Assert.Equal((CallId, CallHash), (peer.Id, peer.AccessHash));
        switch (call.Method)
        {
            case MessagesGetDhConfig.TLId:
                return MessagesGetDhConfig.ReadBody(call.Body).Version == 3 ? new MessagesDhConfigNotModified { Random = RandomNumberGenerator.GetBytes(256) }
                    : new MessagesDhConfig { G = 3, P = Bytes256(P), Version = 3, Random = RandomNumberGenerator.GetBytes(256) };
            case PhoneRequestCall.TLId:
                var request = PhoneRequestCall.ReadBody(call.Body);
                (_callPeer, _isCallOutgoing, _promisedHash, _callProtocol) = (IdOf(request.UserId), true, request.GAHash, request.Protocol);
                CallLog.Add("вызов " + _callPeer);
                if (IsCallRinging)
                    Send(new UpdatePhoneCall { PhoneCall = Waiting(true) });
                return Answer(Waiting(false));
            case PhoneReceivedCall.TLId:
                Check((InputPhoneCall)PhoneReceivedCall.ReadBody(call.Body).Peer);
                CallLog.Add("звонит");
                return Bool(true);
            case PhoneConfirmCall.TLId:
                var confirm = PhoneConfirmCall.ReadBody(call.Body);
                Check((InputPhoneCall)confirm.Peer);
                Assert.Equal(_promisedHash, SHA256.HashData(confirm.GA));
                CallerPublic = confirm.GA;
                CallKey = Bytes256(BigInteger.ModPow(Number(confirm.GA), _peerSecret, P));
                Assert.Equal(KeyFingerprint(CallKey), confirm.KeyFingerprint);
                CallLog.Add("ключ");
                return Answer(Ready(Open(_peerSecret)));
            case PhoneAcceptCall.TLId:
                var accept = PhoneAcceptCall.ReadBody(call.Body);
                Check((InputPhoneCall)accept.Peer);
                _callProtocol = accept.Protocol;
                CallKey = Bytes256(BigInteger.ModPow(Number(accept.GB), _peerSecret, P));
                CallLog.Add("ответ");
                Send(new UpdatePhoneCall { PhoneCall = Ready(IsCallerCheating ? Open(_peerSecret + 1) : CallerPublic) });
                return Answer(Waiting(true));
            case PhoneDiscardCall.TLId:
                var discard = PhoneDiscardCall.ReadBody(call.Body);
                Check((InputPhoneCall)discard.Peer);
                CallLog.Add("отбой " + discard.Reason.GetType().Name["PhoneCallDiscardReason".Length..] + " " + discard.Duration);
                return Container([new UpdatePhoneCall { PhoneCall = new PhoneCallDiscarded { Id = CallId, Reason = discard.Reason, Duration = discard.Duration } }]);
            case PhoneSendSignalingData.TLId:
                var signal = PhoneSendSignalingData.ReadBody(call.Body);
                Check((InputPhoneCall)signal.Peer);
                OnCallSignal(signal.Data);
                return Bool(true);
            default:
                return null;
        }
    }
}
