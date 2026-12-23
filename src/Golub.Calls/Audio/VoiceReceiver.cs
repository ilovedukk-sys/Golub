using System;
using System.Collections.Generic;
using System.Linq;
using Concentus.Structs;

namespace Golub.Calls
{
    /// <summary>
    /// Собирает голос собеседника. Пакеты приходят неровно, не по порядку, а некоторые теряются, поэтому звук играет с небольшим
    /// запасом. Чем хуже связь, тем запас больше.
    /// </summary>
    internal sealed class VoiceReceiver
    {
        /// <summary>Частота готового звука. На меньшей Concentus портит речь.</summary>
        public const int Rate = 48000;

        private const int MaxFrame = Rate / 1000 * 120;
        private const int MaxPackets = 200;
        private const double MinDelay = 60;
        private const double MaxDelay = 500;

        // Столько миллисекунд пропавший звук можно правдоподобно продолжать.
        private const int MaxInvented = 120;

        private readonly OpusDecoder _decoder = OpusDecoder.Create(Rate, 1);
        private readonly SortedDictionary<long, byte[]> _packets = new SortedDictionary<long, byte[]>();
        private readonly short[] _frame = new short[MaxFrame];
        private int _ready; // сколько отсчётов раскодировано
        private int _played;
        private int _frameSize = Rate / 50;
        private long _next = -1;
        private long _newest = -1;
        private bool _isWaiting = true;
        private int _invented;
        private double _jitter;
        private double _lastTransit = double.NaN;
        private uint _lastTime;
        private double _clock;
        private int _calm;

        /// <summary>С каким запасом сейчас играет звук, мс.</summary>
        public double Delay
        {
            get { return Math.Max(MinDelay, Math.Min(MaxDelay, _jitter * 3 + _frameSize * 1000.0 / Rate)); }
        }

        public int Lost { get; private set; }
        public int Received { get; private set; }

        /// <param name="sequence">Номер пакета, 16 бит.</param>
        /// <param name="time">Отметка времени из пакета, 48 000 в секунду.</param>
        /// <param name="now">Когда пришёл, мс.</param>
        public void Put(int sequence, uint time, byte[] opus, double now)
        {
            Received++;
            Measure(time, now);
            var index = Extend(sequence);
            if (index < _next || opus.Length == 0)
                return; // опоздал: на его месте уже что-то сыграно
            _newest = Math.Max(_newest, index);
            _packets[index] = opus;
            if (_packets.Count <= MaxPackets)
                return;
            // Звук никто не забирает: например, динамик ещё не включился.
            _packets.Remove(_packets.Keys.First());
            _next = _packets.Keys.First();
        }

        // Номер переполняется каждые 65536 пакетов.
        private long Extend(int sequence)
        {
            if (_newest < 0)
                return 0x10000 + sequence;
            var difference = (short)(sequence - (int)(_newest & 0xFFFF));
            return _newest + difference;
        }

        // Насколько неровно приходят пакеты (RFC 3550).
        private void Measure(uint time, double now)
        {
            if (double.IsNaN(_lastTransit))
            {
                _lastTransit = now;
            }
            else
            {
                _clock += (int)(time - _lastTime) / 48.0;
                var transit = now - _clock;
                var change = Math.Abs(transit - _lastTransit);
                if (change < 5000)
                    _jitter += (change - _jitter) / (change > _jitter ? 8 : 64); // хуже становится сразу, а лучше — не спеша
                _lastTransit = transit;
            }
            _lastTime = time;
        }

        /// <summary>Наполняет буфер звуком для динамика; если звука нет — тишиной.</summary>
        public void Play(short[] buffer, int count)
        {
            for (var at = 0; at < count;)
            {
                if (_played == _ready && !Next())
                {
                    Array.Clear(buffer, at, count - at);
                    return;
                }
                var part = Math.Min(count - at, _ready - _played);
                Array.Copy(_frame, _played, buffer, at, part);
                _played += part;
                at += part;
            }
        }

        private double Buffered
        {
            get { return _packets.Count == 0 ? 0 : (_newest - Math.Max(_next, _packets.Keys.First()) + 1) * _frameSize * 1000.0 / Rate; }
        }

        /// <returns>false — играть нечего.</returns>
        private bool Next()
        {
            if (_isWaiting)
            {
                if (_packets.Count == 0 || Buffered < Delay)
                    return false;
                _isWaiting = false;
                _next = _packets.Keys.First();
            }
            DropExtra();
            byte[] packet;
            if (_packets.TryGetValue(_next, out packet))
            {
                _packets.Remove(_next);
                _next++;
                _invented = 0;
                if (Decode(packet, false))
                    return true;
            }
            else if (_packets.Count > 0)
            {
                // Пакет потерян, но в следующем есть его сжатая копия.
                Lost++;
                _packets.TryGetValue(_next + 1, out packet);
                _next++;
                _invented = 0;
                if (Decode(packet, true))
                    return true;
            }
            else if (_invented < MaxInvented)
            {
                _invented += _frameSize * 1000 / Rate;
                if (Decode(null, false))
                    return true;
            }
            _isWaiting = true;
            _invented = 0;
            return false;
        }

        // После заминки пакеты приходят разом, и звук навсегда отстал бы. Лишнее пропускаем, но не сразу.
        private void DropExtra()
        {
            if (Buffered < Delay + 120)
            {
                _calm = 0;
                return;
            }
            if (++_calm < 25)
                return;
            _calm = 0;
            _next = Math.Max(_next, _packets.Keys.First());
            _packets.Remove(_next);
            _next++;
        }

        private bool Decode(byte[] packet, bool isCopy)
        {
            _played = 0;
            try
            {
                _ready = packet == null ? _decoder.Decode(null, 0, 0, _frame, 0, _frameSize, false)
                    : _decoder.Decode(packet, 0, packet.Length, _frame, 0, isCopy ? _frameSize : MaxFrame, isCopy);
            }
            catch (Exception)
            {
                _ready = 0; // испорченный пакет — не повод обрывать разговор
            }
            if (packet != null && !isCopy && _ready > 0)
                _frameSize = _ready;
            return _ready > 0;
        }
    }
}
