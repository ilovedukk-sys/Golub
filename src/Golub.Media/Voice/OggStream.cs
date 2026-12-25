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
}
