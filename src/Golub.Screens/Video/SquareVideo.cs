using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Golub.Screens
{
    /// <summary>
    /// Делает из записи камеры квадратное видео для кружка, не перекодируя его. Заголовок H.264 умеет говорить, какую часть кадра
    /// показывать; этот же приём прячет лишние строки у видео 1080p. Меняются только заголовки, поэтому это мгновенно и не портит
    /// картинку, а своей обрезки видео в Windows Phone 8.1 нет.
    /// </summary>
    public sealed class SquareVideo
    {
        private static readonly string[] Containers = { "moov", "trak", "mdia", "minf", "stbl" };

        // Описание видео в MP4: столько байт от начала записи до вложенных в неё частей и до ширины с высотой.
        private const int EntryHeader = 86;
        private const int EntryWidth = 32;

        private readonly byte[] _file;
        private readonly int _rotation;
        private bool _isDone;

        private SquareVideo(byte[] file, int rotation)
        {
            _file = file;
            _rotation = rotation;
        }

        /// <summary>Готовый файл MP4.</summary>
        public byte[] Content { get; private set; }

        /// <summary>Сторона квадрата в точках.</summary>
        public int Side { get; private set; }

        public double Seconds { get; private set; }

        /// <param name="file">Запись камеры: MP4 с видео H.264.</param>
        /// <param name="rotation">
        /// На сколько градусов по часовой стрелке повернуть картинку при показе: 0, 90, 180 или 270. Телефон держат вертикально, а камера
        /// снимает боком.
        /// </param>
        /// <exception cref="FormatException">Файл устроен иначе или повреждён.</exception>
        public static SquareVideo Create(byte[] file, int rotation = 0)
        {
            if (rotation != 0 && rotation != 90 && rotation != 180 && rotation != 270)
                throw new ArgumentOutOfRangeException(nameof(rotation));
            var video = new SquareVideo((byte[])file.Clone(), rotation);
            try
            {
                video.Rewrite();
            }
            catch (Exception e) when (e is IndexOutOfRangeException || e is ArgumentException || e is OverflowException || e is InvalidOperationException)
            {
                throw new FormatException("Видео повреждено", e);
            }
            return video;
        }

        #region Файл MP4

        private sealed class Box
        {
            public string Type;
            public int Start;
            public int Header;
            public int End;

            public int Content
            {
                get { return Start + Header; }
            }
        }

        private void Rewrite()
        {
            var boxes = Read(0, _file.Length);
            if (boxes.Any(box => box.Type == "moof"))
                throw new FormatException("Видео записано по частям, такое не поддерживается");
            var moov = boxes.Single(box => box.Type == "moov");
            var header = Read(moov.Content, moov.End).First(box => box.Type == "mvhd");
            var isLong = _file[header.Content] == 1;
            Seconds = (double)(isLong ? (long)ReadInt64(header.Content + 24) : ReadInt32(header.Content + 16)) / ReadInt32(header.Content + (isLong ? 20 : 12));

            // Заголовки могут вырасти на несколько байт. Если видео лежит после них, адреса его частей сдвинутся на столько же.
            var growth = Rebuild(moov, 0, false).Length - (moov.End - moov.Start);
            if (!_isDone)
                throw new FormatException("В файле нет видео H.264");
            var fresh = Rebuild(moov, growth, false);
            Content = _file.Take(moov.Start).Concat(fresh).Concat(_file.Skip(moov.End)).ToArray();
        }

        private List<Box> Read(int start, int end)
        {
            var boxes = new List<Box>();
            while (start + 8 <= end)
            {
                long size = (uint)ReadInt32(start);
                var header = 8;
                if (size == 1)
                {
                    size = ReadInt64(start + 8);
                    header = 16;
                }
                else if (size == 0)
                    size = end - start; // до конца файла
                if (size < header || size > end - start)
                    throw new FormatException("Видео повреждено");
                boxes.Add(new Box { Type = new string(new[] { (char)_file[start + 4], (char)_file[start + 5], (char)_file[start + 6], (char)_file[start + 7] }), Start = start, Header = header, End = start + (int)size });
                start += (int)size;
            }
            return boxes;
        }

        /// <summary>Собирает часть файла заново.</summary>
        /// <param name="shift">На сколько сдвинулись данные, которые лежат после moov.</param>
        /// <param name="isVideo">Часть относится к дорожке с видео.</param>
        private byte[] Rebuild(Box box, int shift, bool isVideo)
        {
            if (box.Type == "trak")
                isVideo = IsVideo(box);
            if (Containers.Contains(box.Type))
            {
                if (box.Type == "stbl" && isVideo && !_isDone)
                    HideInnerHeaders(box);
                return Wrap(box.Type, Read(box.Content, box.End).SelectMany(child => Rebuild(child, shift, isVideo)));
            }
            var bytes = Slice(box.Start, box.End);
            if (box.Type == "stsd" && isVideo)
                return Wrap("stsd", Slice(box.Content, box.Content + 8).Concat(Read(box.Content + 8, box.End).SelectMany(RebuildEntry)));
            if (box.Type == "tkhd" && isVideo)
            {
                // Последние восемь байт — ширина и высота на экране, числа с фиксированной точкой.
                Write32(bytes, bytes.Length - 8, Side << 16);
                Write32(bytes, bytes.Length - 4, Side << 16);
                // Перед ними — матрица поворота: a, b, u, c, d, v, x, y, w. Сдвиг возвращает повёрнутый квадрат на место.
                var matrix = bytes.Length - 44;
                var turn = (TurnOf(matrix + box.Start) + _rotation) % 360;
                var cos = turn == 0 ? 1 : turn == 180 ? -1 : 0;
                var sin = turn == 90 ? 1 : turn == 270 ? -1 : 0;
                Write32(bytes, matrix, cos << 16);
                Write32(bytes, matrix + 4, sin << 16);
                Write32(bytes, matrix + 12, -sin << 16);
                Write32(bytes, matrix + 16, cos << 16);
                Write32(bytes, matrix + 24, turn == 90 || turn == 180 ? Side << 16 : 0);
                Write32(bytes, matrix + 28, turn == 180 || turn == 270 ? Side << 16 : 0);
            }
            else if (box.Type == "stco" || box.Type == "co64")
            {
                var isLong = box.Type == "co64";
                var count = ReadInt32(box.Content + 4);
                for (var i = 0; i < count; i++)
                {
                    var place = box.Header + 8 + i * (isLong ? 8 : 4);
                    var offset = isLong ? ReadInt64(box.Start + place) : (uint)ReadInt32(box.Start + place);
                    if (offset <= box.Start)
                        continue; // данные лежат до заголовков и никуда не сдвинулись
                    offset += shift;
                    if (isLong)
                        Write32(bytes, place, (int)(offset >> 32));
                    Write32(bytes, place + (isLong ? 4 : 0), (int)offset);
                }
            }
            return bytes;
        }

        /// <summary>Как повёрнуто само видео, в градусах по часовой стрелке.</summary>
        private int TurnOf(int matrix)
        {
            var cos = ReadInt32(matrix);
            var sin = ReadInt32(matrix + 4);
            return sin > 0 ? 90 : sin < 0 ? 270 : cos < 0 ? 180 : 0;
        }

        private bool IsVideo(Box track)
        {
            var media = Read(track.Content, track.End).First(box => box.Type == "mdia");
            var handler = Read(media.Content, media.End).First(box => box.Type == "hdlr");
            return ReadInt32(handler.Content + 8) == 0x76696465; // «vide»
        }

        private byte[] RebuildEntry(Box entry)
        {
            if (entry.Type != "avc1" && entry.Type != "avc3")
                return Slice(entry.Start, entry.End);
            var children = Read(entry.Start + EntryHeader, entry.End).SelectMany(box => box.Type == "avcC" ? RebuildHeaders(box) : Slice(box.Start, box.End)).ToArray();
            var fields = Slice(entry.Content, entry.Start + EntryHeader);
            Write16(fields, EntryWidth - entry.Header, Side);
            Write16(fields, EntryWidth - entry.Header + 2, Side);
            return Wrap(entry.Type, fields.Concat(children));
        }

        // avcC: пять байт о кодеке, заголовки видео (SPS) с длинами, потом заголовки кадров (PPS) и остальное.
        private byte[] RebuildHeaders(Box box)
        {
            var result = Slice(box.Content, box.Content + 6).ToList();
            var place = box.Content + 6;
            for (var i = _file[box.Content + 5] & 0x1F; i > 0; i--)
            {
                var length = ReadInt16(place);
                var header = H264Header.Crop(Slice(place + 2, place + 2 + length));
                Side = header.Side;
                _isDone = true;
                result.Add((byte)(header.Content.Length >> 8));
                result.Add((byte)header.Content.Length);
                result.AddRange(header.Content);
                place += 2 + length;
            }
            result.AddRange(Slice(place, box.End));
            return Wrap("avcC", result);
        }

        /// <summary>
        /// Камера может повторять заголовок видео и внутри самой записи, и там он прежний. Такие копии превращаются в заполнитель той же
        /// длины, который проигрыватели пропускают: остаётся исправленный.
        /// </summary>
        private void HideInnerHeaders(Box table)
        {
            var boxes = Read(table.Content, table.End);
            var entry = Read(boxes.First(box => box.Type == "stsd").Content + 8, boxes.First(box => box.Type == "stsd").End)[0];
            if (entry.Type != "avc1" && entry.Type != "avc3")
                return;
            var lengthSize = (_file[Read(entry.Start + EntryHeader, entry.End).First(box => box.Type == "avcC").Content + 4] & 3) + 1;
            var sizes = boxes.First(box => box.Type == "stsz").Content;
            var chunks = boxes.First(box => box.Type == "stco" || box.Type == "co64");
            var groups = boxes.First(box => box.Type == "stsc").Content;
            var commonSize = ReadInt32(sizes + 4);
            var sample = 0;
            var group = 0;
            for (var chunk = 0; chunk < ReadInt32(chunks.Content + 4); chunk++)
            {
                if (group + 1 < ReadInt32(groups + 4) && ReadInt32(groups + 8 + (group + 1) * 12) <= chunk + 1)
                    group++;
                var place = chunks.Type == "co64" ? ReadInt64(chunks.Content + 8 + chunk * 8) : (uint)ReadInt32(chunks.Content + 8 + chunk * 4);
                for (var i = ReadInt32(groups + 8 + group * 12 + 4); i > 0 && sample < ReadInt32(sizes + 8); i--)
                {
                    var size = commonSize != 0 ? commonSize : ReadInt32(sizes + 12 + sample * 4);
                    HideInnerHeaders((int)place, (int)place + size, lengthSize);
                    place += size;
                    sample++;
                }
            }
        }

        private void HideInnerHeaders(int start, int end, int lengthSize)
        {
            while (start + lengthSize < end)
            {
                var length = 0;
                for (var i = 0; i < lengthSize; i++)
                    length = length << 8 | _file[start + i];
                start += lengthSize;
                if (length <= 0 || length > end - start)
                    throw new FormatException("Видео повреждено");
                if ((_file[start] & 0x1F) == H264Header.Kind)
                {
                    _file[start] = H264Header.Filler;
                    for (var i = 1; i < length; i++)
                        _file[start + i] = 0xFF;
                    _file[start + length - 1] = 0x80;
                }
                start += length;
            }
        }

        #endregion

        #region Байты

        private static byte[] Wrap(string type, IEnumerable<byte> content)
        {
            var bytes = new byte[8].Concat(content).ToArray();
            Write32(bytes, 0, bytes.Length);
            for (var i = 0; i < 4; i++)
                bytes[4 + i] = (byte)type[i];
            return bytes;
        }

        private byte[] Slice(int start, int end)
        {
            var bytes = new byte[end - start];
            Array.Copy(_file, start, bytes, 0, bytes.Length);
            return bytes;
        }

        private int ReadInt16(int place)
        {
            return _file[place] << 8 | _file[place + 1];
        }

        private int ReadInt32(int place)
        {
            return _file[place] << 24 | _file[place + 1] << 16 | _file[place + 2] << 8 | _file[place + 3];
        }

        private long ReadInt64(int place)
        {
            return (long)ReadInt32(place) << 32 | (uint)ReadInt32(place + 4);
        }

        private static void Write16(byte[] bytes, int place, int value)
        {
            bytes[place] = (byte)(value >> 8);
            bytes[place + 1] = (byte)value;
        }

        private static void Write32(byte[] bytes, int place, int value)
        {
            Write16(bytes, place, value >> 16);
            Write16(bytes, place + 2, value);
        }

        #endregion
    }
}
