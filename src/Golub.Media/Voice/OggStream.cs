using System;
using System.Collections.Generic;
using System.IO;

namespace Golub.Media
{
    /// <summary>Читает пакеты из файла Ogg: RFC 3533. Поток в файле должен быть один, как в голосовых сообщениях.</summary>
    internal sealed class OggReader
    {
        private const int HeaderSize = 27;

        private readonly Stream _stream;
        private readonly Queue<byte[]> _packets = new Queue<byte[]>();
        private MemoryStream _unfinished = new MemoryStream();

        public OggReader(Stream stream)
        {
            _stream = stream;
        }

        /// <returns>null в конце файла. Обрыв посередине — тоже конец: послушать можно и то, что есть.</returns>
        public byte[] ReadPacket()
        {
            while (_packets.Count == 0)
                if (!ReadPage())
                    return null;
            return _packets.Dequeue();
        }

        public void Restart()
        {
            _stream.Position = 0;
            _packets.Clear();
            _unfinished = new MemoryStream();
        }

        private bool ReadPage()
        {
            var header = new byte[HeaderSize];
            if (!Fill(header, header.Length) || header[0] != 'O' || header[1] != 'g' || header[2] != 'g' || header[3] != 'S')
                return false;
            var lengths = new byte[header[26]];
            if (!Fill(lengths, lengths.Length))
                return false;
            foreach (var length in lengths)
            {
                var part = new byte[length];
                if (!Fill(part, length))
                    return false;
                _unfinished.Write(part, 0, length);
                if (length == 255)
                    continue; // пакет продолжается
                _packets.Enqueue(_unfinished.ToArray());
                _unfinished = new MemoryStream();
            }
            return true;
        }

        private bool Fill(byte[] target, int count)
        {
            for (var read = 0; read < count;)
            {
                var got = _stream.Read(target, read, count - read);
                if (got == 0)
                    return false;
                read += got;
            }
            return true;
        }
    }

    /// <summary>Складывает пакеты в страницы Ogg.</summary>
    internal sealed class OggWriter
    {
        private const int HeaderSize = 27;
        private const int MaxParts = 255;

        private static readonly uint[] Checks = CreateChecks();

        private readonly MemoryStream _output = new MemoryStream();
        private readonly List<byte> _lengths = new List<byte>();
        private readonly MemoryStream _content = new MemoryStream();
        private readonly int _serial;
        private int _number;

        /// <param name="serial">Номер потока; годится любое число.</param>
        public OggWriter(int serial)
        {
            _serial = serial;
        }

        /// <summary>Есть ли на странице место для пакета такой длины.</summary>
        public bool HasRoom(int length)
        {
            return _lengths.Count + length / 255 + 1 <= MaxParts;
        }

        public void Add(byte[] packet, int length)
        {
            for (var left = length; left >= 255; left -= 255)
                _lengths.Add(255);
            _lengths.Add((byte)(length % 255));
            _content.Write(packet, 0, length);
        }

        /// <param name="position">Сколько отсчётов звучит к концу страницы.</param>
        public void EndPage(long position, bool isLast)
        {
            var page = new byte[HeaderSize + _lengths.Count + (int)_content.Length];
            new[] { (byte)'O', (byte)'g', (byte)'g', (byte)'S' }.CopyTo(page, 0);
            page[5] = (byte)((_number == 0 ? 2 : 0) | (isLast ? 4 : 0));
            BitConverter.GetBytes(position).CopyTo(page, 6);
            BitConverter.GetBytes(_serial).CopyTo(page, 14);
            BitConverter.GetBytes(_number++).CopyTo(page, 18);
            page[26] = (byte)_lengths.Count;
            _lengths.CopyTo(page, HeaderSize);
            _content.ToArray().CopyTo(page, HeaderSize + _lengths.Count);
            BitConverter.GetBytes(CheckOf(page)).CopyTo(page, 22);
            _output.Write(page, 0, page.Length);
            _lengths.Clear();
            _content.SetLength(0);
        }

        public byte[] ToArray()
        {
            return _output.ToArray();
        }

        internal static uint CheckOf(byte[] page)
        {
            var check = 0u;
            foreach (var value in page)
                check = check << 8 ^ Checks[check >> 24 ^ value];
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
