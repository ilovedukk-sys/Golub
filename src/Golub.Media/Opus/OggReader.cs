using System;
using System.Collections.Generic;
using System.IO;

namespace Golub.Media
{
    /// <summary>
    /// Читает файл Ogg по страницам: RFC 3533. Из нескольких потоков берётся тот, с которого файл начинается.
    /// </summary>
    internal sealed class OggReader
    {
        // Настоящие пакеты Opus намного короче, а чужой файл не должен заставить копить пакет длиной во всё содержимое.
        private const int MaxPacket = 61440;

        private const int HeaderSize = 27;
        private const int MaxPart = 255;

        private static readonly uint[] Checks = CreateChecks();

        private readonly Stream _stream;
        private readonly long _start;
        private readonly bool _acceptsDamaged;
        private readonly byte[] _page = new byte[HeaderSize + MaxPart + MaxPart * MaxPart];
        private readonly MemoryStream _unfinished = new MemoryStream();
        private readonly List<byte[]> _packets = new List<byte[]>();
        private bool _isUnfinished;
        private bool _isTooLong;
        private int? _serial;

        /// <param name="acceptsDamaged">Испорченные места пропускать; иначе это ошибка.</param>
        public OggReader(Stream stream, bool acceptsDamaged)
        {
            _stream = stream;
            _start = stream.CanSeek ? stream.Position : 0;
            _acceptsDamaged = acceptsDamaged;
        }

        /// <summary>Пакеты, которые закончились на этой странице. Вместо слишком длинного стоит пустой.</summary>
        public IList<byte[]> Packets
        {
            get { return _packets; }
        }

        /// <summary>Сколько отсчётов звучит к концу страницы. Отрицательное — на ней не закончился ни один пакет.</summary>
        public long Position { get; private set; }

        /// <summary>Последняя страница потока.</summary>
        public bool IsLast { get; private set; }

        public void Restart()
        {
            _stream.Position = _start;
            _packets.Clear();
            _unfinished.SetLength(0);
            _isUnfinished = _isTooLong = IsLast = false;
            _serial = null;
        }

        /// <summary>Переходит к следующей странице.</summary>
        /// <returns>false в конце потока.</returns>
        public bool ReadPage()
        {
            _packets.Clear();
            if (IsLast)
                return false;
            do
            {
                if (!ReadAnyPage())
                {
                    if (_isUnfinished)
                        ReportDamage("The Ogg file ends in the middle of a packet.");
                    return false;
                }
            }
            while (_serial != null && _serial != BitConverter.ToInt32(_page, 14));

            _serial = BitConverter.ToInt32(_page, 14);
            Position = BitConverter.ToInt64(_page, 6);
            IsLast = (_page[5] & 4) != 0;
            SplitPage((_page[5] & 1) != 0);
            return true;
        }

        private void SplitPage(bool isContinued)
        {
            if (isContinued != _isUnfinished)
                ReportDamage("A page of the Ogg file is missing.");
            // Начало пакета потерялось: пропустим и остаток.
            var isLost = isContinued && !_isUnfinished;
            if (!isContinued)
                StartPacket();

            var parts = _page[26];
            var at = HeaderSize + parts;
            for (var i = 0; i < parts; i++)
            {
                int length = _page[HeaderSize + i];
                _isUnfinished = true;
                if (_unfinished.Length + length > MaxPacket)
                    _isTooLong = true;
                else if (!isLost)
                    _unfinished.Write(_page, at, length);
                at += length;
                if (length == MaxPart)
                    continue; // пакет продолжается
                if (!isLost)
                    _packets.Add(_isTooLong ? new byte[0] : _unfinished.ToArray());
                isLost = false;
                StartPacket();
            }
        }

        private void StartPacket()
        {
            _unfinished.SetLength(0);
            _isUnfinished = _isTooLong = false;
        }

        private bool ReadAnyPage()
        {
            var read = Fill(0, HeaderSize);
            if (read == 0)
                return false;
            if (_page[0] != 'O' || _page[1] != 'g' || _page[2] != 'g' || _page[3] != 'S')
            {
                ReportDamage("The Ogg file is corrupt: there is no page where it should be.");
                return false;
            }
            var parts = _page[26];
            var isWhole = read == HeaderSize && Fill(HeaderSize, parts) == parts;
            var length = 0;
            for (var i = 0; i < parts; i++)
                length += _page[HeaderSize + i];
            if (!isWhole || Fill(HeaderSize + parts, length) != length)
            {
                ReportDamage("The Ogg file is truncated.");
                return false;
            }
            if (!_acceptsDamaged && CheckOf(_page, HeaderSize + parts + length) != BitConverter.ToUInt32(_page, 22))
                ReportDamage("The Ogg file is corrupt: the checksum of a page is wrong.");
            return true;
        }

        private void ReportDamage(string message)
        {
            if (!_acceptsDamaged)
                throw new MediaFormatException(MediaError.Corrupt, message);
        }

        /// <returns>Сколько прочитано: меньше, чем нужно, только в конце файла.</returns>
        private int Fill(int at, int count)
        {
            var read = 0;
            while (read < count)
            {
                var got = _stream.Read(_page, at + read, count - read);
                if (got == 0)
                    break;
                read += got;
            }
            return read;
        }

        // Сама контрольная сумма считается так, будто на её месте нули.
        private static uint CheckOf(byte[] page, int length)
        {
            var check = 0u;
            for (var i = 0; i < length; i++)
                check = check << 8 ^ Checks[check >> 24 ^ (i >= 22 && i < 26 ? 0u : page[i])];
            return check;
        }

        private static uint[] CreateChecks()
        {
            var checks = new uint[256];
            for (var i = 0u; i < 256; i++)
            {
                var check = i << 24;
                for (var bit = 0; bit < 8; bit++)
                    check = (check & 0x80000000) != 0 ? check << 1 ^ 0x04C11DB7 : check << 1;
                checks[i] = check;
            }
            return checks;
        }
    }
}
