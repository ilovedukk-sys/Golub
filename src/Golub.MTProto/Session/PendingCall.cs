using System;
using System.Threading.Tasks;
using Golub.TL;

namespace Golub.MTProto
{
    /// <summary>Сообщение, которое нужно доставить: запрос API или служебное.</summary>
    internal class OutgoingMessage
    {
        public OutgoingMessage(TLObject content)
        {
            Body = content.ToBytes();
        }

        public byte[] Body { get; }

        /// <summary>Меняется при каждой отправке; 0 — сообщение в очереди.</summary>
        public long MsgId;

        /// <summary>Идентификатор контейнера, а если сообщение отправлено отдельно — оно само.</summary>
        public long PacketId;

        /// <summary>Сколько раз сервер отверг сообщение.</summary>
        public int Rejections;

        /// <summary>Подтверждения и пинги повторять не нужно.</summary>
        public bool IsDisposable;

        /// <summary>Для msgs_state_req: о каких сообщениях был вопрос.</summary>
        public long[] StateOf;
    }

    /// <summary>Запрос API, на который ждут ответ.</summary>
    internal abstract class PendingCall : OutgoingMessage
    {
        protected PendingCall(TLObject method) : base(method)
        {
        }

        /// <summary>Запрос был отправлен вместе с initConnection.</summary>
        public bool IsInitializing;

        public abstract bool IsDone { get; }

        /// <summary>Читает ответ; возвращает false, если его не удалось разобрать.</summary>
        public abstract bool Complete(TLReader result);

        public abstract void Fail(Exception error);
    }

    internal sealed class PendingCall<T> : PendingCall
    {
        private readonly TLMethod<T> _method;
        private readonly TaskCompletionSource<T> _completion = new TaskCompletionSource<T>();

        public PendingCall(TLMethod<T> method) : base(method)
        {
            _method = method;
        }

        public Task<T> Task
        {
            get { return _completion.Task; }
        }

        public override bool IsDone
        {
            get { return _completion.Task.IsCompleted; }
        }

        public override bool Complete(TLReader result)
        {
            T value;
            try
            {
                value = _method.ReadResult(result);
            }
            catch (TLException e)
            {
                Fail(e);
                return false;
            }
            // Продолжение не должно выполняться в цикле чтения: оно задержало бы следующие сообщения.
            System.Threading.Tasks.Task.Run(() => _completion.TrySetResult(value));
            return true;
        }

        public override void Fail(Exception error)
        {
            System.Threading.Tasks.Task.Run(() => _completion.TrySetException(error));
        }

        public void Cancel()
        {
            _completion.TrySetCanceled();
        }
    }
}
