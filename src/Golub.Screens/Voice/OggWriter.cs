using System;
using System.Collections.Generic;
using System.IO;

namespace Golub.Screens
{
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
