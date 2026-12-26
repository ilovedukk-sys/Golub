using System;
using System.Collections.Generic;

namespace Strizh.Media
{
    /// <summary>
    /// Разбирает MP4, нарезанный на куски: так YouTube хранит видео и звук. В начале файла — описание дорожки и оглавление,
    /// дальше куски по нескольку секунд. Повреждённый файл даёт FormatException.
    /// </summary>
    public static class Mp4
    {
        private const uint Moov = 0x6D6F6F76, Trak = 0x7472616B, Mdia = 0x6D646961, Minf = 0x6D696E66, Stbl = 0x7374626C;
        private const uint Tkhd = 0x746B6864, Mdhd = 0x6D646864, Stsd = 0x73747364, Edts = 0x65647473, Elst = 0x656C7374;
        private const uint Mvex = 0x6D766578, Trex = 0x74726578, Sidx = 0x73696478, Avc1 = 0x61766331, Avcc = 0x61766343;
        private const uint Mp4a = 0x6D703461, Esds = 0x65736473;
        private const uint Moof = 0x6D6F6F66, Traf = 0x74726166, Tfhd = 0x74666864, Tfdt = 0x74666474, Trun = 0x7472756E;

        private const uint NotKeyFrame = 0x10000;

        /// <summary>Читает начало файла: всё до первого куска.</summary>
        public static Track ReadHeader(byte[] data, out Segment[] segments)
        {
            var track = new Track { LengthSize = 4 };
            segments = null;
            foreach (var box in Boxes(data, 0, data.Length))
                if (box.Type == Moov)
                    ReadMoov(data, box, track);
                else if (box.Type == Sidx)
                    segments = ReadIndex(data, box);
            if (track.Timescale == 0 || (track.IsVideo ? track.Start : track.AudioConfig) == null)
                throw new FormatException("В начале файла нет описания дорожки H.264 или AAC");
            if (segments == null || segments.Length == 0)
                throw new FormatException("В начале файла нет оглавления");
            return track;
        }

        #region Начало файла

        private static void ReadMoov(byte[] data, Box moov, Track track)
        {
            foreach (var box in Boxes(data, moov.Start, moov.End))
                if (box.Type == Trak)
                    ReadTrak(data, box, track);
                else if (box.Type == Mvex)
                    foreach (var inner in Boxes(data, box.Start, box.End))
                        if (inner.Type == Trex)
                        {
                            Need(inner, 24);
                            track.DefaultDuration = U32(data, inner.Start + 12);
                            track.DefaultSize = U32(data, inner.Start + 16);
                            track.DefaultFlags = U32(data, inner.Start + 20);
                        }
        }

        private static void ReadTrak(byte[] data, Box parent, Track track)
        {
            foreach (var box in Boxes(data, parent.Start, parent.End))
                switch (box.Type)
                {
                    case Mdia:
                    case Minf:
                    case Stbl:
                    case Edts:
                        ReadTrak(data, box, track);
                        break;
                    case Tkhd:
                        Need(box, 24);
                        track.Id = U32(data, box.Start + (data[box.Start] == 1 ? 20 : 12));
                        break;
                    case Mdhd:
                        Need(box, 24);
                        track.Timescale = U32(data, box.Start + (data[box.Start] == 1 ? 20 : 12));
                        break;
                    case Elst:
                        ReadEdits(data, box, track);
                        break;
                    case Stsd:
                        foreach (var entry in Boxes(data, box.Start + 8, box.End))
                            if (entry.Type == Avc1)
                                ReadVideo(data, entry, track);
                            else if (entry.Type == Mp4a)
                                ReadAudio(data, entry, track);
                        break;
                }
        }

        private static void ReadEdits(byte[] data, Box box, Track track)
        {
            Need(box, 8);
            var isLong = data[box.Start] == 1;
            var size = isLong ? 20 : 12;
            var count = U32(data, box.Start + 4);
            for (var i = 0; i < count && box.Start + 8 + (i + 1) * size <= box.End; i++)
            {
                var at = box.Start + 8 + i * size;
                var time = isLong ? (long)U64(data, at + 8) : (int)U32(data, at + 4);
                if (time < 0)
                    continue; // пустое место перед началом
                track.Shift = time;
                return;
            }
        }

        private static void ReadVideo(byte[] data, Box entry, Track track)
        {
            Need(entry, 78);
            track.IsVideo = true;
            track.Width = U16(data, entry.Start + 24);
            track.Height = U16(data, entry.Start + 26);
            foreach (var box in Boxes(data, entry.Start + 78, entry.End))
                if (box.Type == Avcc)
                {
                    Need(box, 7);
                    track.Profile = data[box.Start + 1];
                    track.LengthSize = (data[box.Start + 4] & 3) + 1;
                    var start = new List<byte>();
                    var position = box.Start + 5;
                    for (var kind = 0; kind < 2; kind++) // сначала SPS, потом PPS
                    {
                        if (position >= box.End)
                            throw Damaged();
                        var count = data[position++] & (kind == 0 ? 31 : 255);
                        for (var i = 0; i < count; i++)
                        {
                            if (position + 2 > box.End)
                                throw Damaged();
                            var size = U16(data, position);
                            position += 2;
                            if (position + size > box.End)
                                throw Damaged();
                            start.AddRange(new byte[] { 0, 0, 0, 1 });
                            for (var j = 0; j < size; j++)
                                start.Add(data[position + j]);
                            position += size;
                        }
                    }
                    track.Start = start.ToArray();
                }
        }

        private static void ReadAudio(byte[] data, Box entry, Track track)
        {
            Need(entry, 28);
            track.Channels = U16(data, entry.Start + 16);
            track.SampleRate = U16(data, entry.Start + 24);
            foreach (var box in Boxes(data, entry.Start + 28, entry.End))
                if (box.Type == Esds)
                {
                    // Описания вложены друг в друга: 3 — поток, 4 — кодек, 5 — его настройки. У каждого вид и длина.
                    var position = box.Start + 4;
                    while (position < box.End)
                    {
                        var kind = data[position++];
                        var size = 0;
                        byte part;
                        do
                        {
                            if (position >= box.End)
                                throw Damaged();
                            part = data[position++];
                            size = size << 7 | part & 127;
                        }
                        while (part > 127);
                        if (kind == 3)
                            position += 3;
                        else if (kind == 4)
                            position += 13;
                        else if (kind == 5)
                        {
                            if (size < 2 || position + size > box.End)
                                throw Damaged();
                            track.AudioConfig = new byte[size];
                            Buffer.BlockCopy(data, position, track.AudioConfig, 0, size);
                            return;
                        }
                        else
                            position += size;
                    }
                }
        }

        private static Segment[] ReadIndex(byte[] data, Box box)
        {
            Need(box, 24);
            var isLong = data[box.Start] == 1;
            var scale = new Track { Timescale = U32(data, box.Start + 8) };
            if (scale.Timescale == 0)
                throw Damaged();
            var position = box.Start + 12;
            var time = isLong ? (long)U64(data, position) : U32(data, position);
            var offset = box.End + (isLong ? (long)U64(data, position + 8) : U32(data, position + 4));
            position += isLong ? 16 : 8;
            if (position + 4 > box.End)
                throw Damaged();
            var segments = new Segment[U16(data, position + 2)];
            position += 4;
            if (position + segments.Length * 12 > box.End)
                throw Damaged();
            for (var i = 0; i < segments.Length; i++, position += 12)
            {
                var size = U32(data, position);
                if (size > int.MaxValue)
                    throw new FormatException("Оглавление ссылается на другое оглавление"); // так бывает, но не у YouTube
                var duration = U32(data, position + 4);
                segments[i] = new Segment { Offset = offset, Size = (int)size, Start = scale.TimeOf(time) };
                offset += size;
                time += duration;
                segments[i].Duration = scale.TimeOf(time) - segments[i].Start;
            }
            return segments;
        }

        #endregion

        /// <summary>Достаёт кадры из куска. Данные куска при этом меняются: длины частей кадра заменяются метками начала.</summary>
        public static List<MediaPacket> ReadSegment(Track track, byte[] data)
        {
            var packets = new List<MediaPacket>();
            foreach (var box in Boxes(data, 0, data.Length))
                if (box.Type == Moof)
                    foreach (var inner in Boxes(data, box.Start, box.End))
                        if (inner.Type == Traf)
                            ReadTraf(track, data, box.Start - 8, inner, packets);
            return packets;
        }

        #region Куски

        private static void ReadTraf(Track track, byte[] data, int moof, Box traf, List<MediaPacket> packets)
        {
            var start = (long)moof;
            var duration = track.DefaultDuration;
            var size = track.DefaultSize;
            var flags = track.DefaultFlags;
            var time = 0L;
            var next = 0L; // где начинаются данные следующего набора, если он сам этого не говорит
            foreach (var box in Boxes(data, traf.Start, traf.End))
            {
                if (box.Type != Tfhd && box.Type != Tfdt && box.Type != Trun)
                    continue;
                Need(box, 8);
                var options = U32(data, box.Start) & 0xFFFFFF;
                var reader = new Fields(data, box.Start + 4, box.End);
                if (box.Type == Tfhd)
                {
                    if (reader.Next() != track.Id)
                        return; // чужая дорожка
                    if ((options & 1) != 0)
                        throw new FormatException("Место данных отсчитано от начала файла, а не куска");
                    if ((options & 2) != 0)
                        reader.Next();
                    if ((options & 8) != 0)
                        duration = reader.Next();
                    if ((options & 16) != 0)
                        size = reader.Next();
                    if ((options & 32) != 0)
                        flags = reader.Next();
                }
                else if (box.Type == Tfdt)
                {
                    time = data[box.Start] == 1 ? (long)reader.Next() << 32 : 0;
                    time |= reader.Next();
                }
                else
                {
                    var count = reader.Next();
                    var offset = (options & 1) != 0 ? start + (int)reader.Next() : next;
                    var first = (options & 4) != 0 ? (uint?)reader.Next() : null;
                    for (var i = 0; i < count; i++)
                    {
                        var length = (options & 0x100) != 0 ? reader.Next() : duration;
                        var bytes = (options & 0x200) != 0 ? reader.Next() : size;
                        var kind = (options & 0x400) != 0 ? reader.Next() : i == 0 && first != null ? first.Value : flags;
                        var delay = (options & 0x800) != 0 ? (int)reader.Next() : 0;
                        if (offset < 0 || offset + bytes > data.Length)
                            throw Damaged();
                        var packet = new MediaPacket
                        {
                            Data = data,
                            Offset = (int)offset,
                            Count = (int)bytes,
                            Time = track.TimeOf(time + delay - track.Shift),
                            IsKey = (kind & NotKeyFrame) == 0,
                        };
                        packet.Duration = track.TimeOf(time + delay - track.Shift + length) - packet.Time;
                        if (track.IsVideo)
                            ToAnnexB(track, packet);
                        packets.Add(packet);
                        time += length;
                        offset += bytes;
                    }
                    next = offset;
                }
            }
        }

        /// <summary>
        /// В MP4 перед каждой частью кадра стоит её длина, а проигрывателю нужна метка начала. Обычно они одного размера, и
        /// хватает замены на месте, без копирования: на слабом телефоне это заметно.
        /// </summary>
        private static void ToAnnexB(Track track, MediaPacket packet)
        {
            var data = packet.Data;
            var end = packet.Offset + packet.Count;
            var isInPlace = track.LengthSize == 4 && !packet.IsKey;
            var parts = 0;
            for (var position = packet.Offset; position < end; parts++)
            {
                if (position + track.LengthSize > end)
                    throw Damaged();
                var size = 0L;
                for (var i = 0; i < track.LengthSize; i++)
                    size = size << 8 | data[position + i];
                if (size > end - position - track.LengthSize)
                    throw Damaged();
                if (track.LengthSize == 4)
                {
                    data[position] = data[position + 1] = data[position + 2] = 0;
                    data[position + 3] = 1;
                }
                position += track.LengthSize + (int)size;
            }
            if (isInPlace)
                return;

            var start = packet.IsKey ? track.Start.Length : 0;
            var result = new byte[start + packet.Count + parts * (4 - track.LengthSize)];
            if (packet.IsKey)
                Buffer.BlockCopy(track.Start, 0, result, 0, start);
            if (track.LengthSize == 4)
                Buffer.BlockCopy(data, packet.Offset, result, start, packet.Count);
            else
                for (int from = packet.Offset, to = start; from < end;)
                {
                    var size = 0;
                    for (var i = 0; i < track.LengthSize; i++)
                        size = size << 8 | data[from + i];
                    result[to + 3] = 1;
                    Buffer.BlockCopy(data, from + track.LengthSize, result, to + 4, size);
                    from += track.LengthSize + size;
                    to += 4 + size;
                }
            packet.Data = result;
            packet.Offset = 0;
            packet.Count = result.Length;
        }

        #endregion

        #region Чтение байтов

        private struct Box
        {
            public uint Type;
            public int Start; // содержимое, без длины и вида
            public int End;
        }

        private static IEnumerable<Box> Boxes(byte[] data, int start, int end)
        {
            while (start + 8 <= end)
            {
                long size = U32(data, start);
                var head = 8;
                if (size == 1)
                {
                    if (start + 16 > end)
                        throw Damaged();
                    size = (long)U64(data, start + 8);
                    head = 16;
                }
                else if (size == 0)
                    size = end - start;
                if (size < head || size > end - start)
                    throw Damaged();
                yield return new Box { Type = U32(data, start + 4), Start = start + head, End = start + (int)size };
                start += (int)size;
            }
        }

        private struct Fields
        {
            private readonly byte[] _data;
            private readonly int _end;
            private int _position;

            public Fields(byte[] data, int start, int end)
            {
                _data = data;
                _position = start;
                _end = end;
            }

            public uint Next()
            {
                if (_position + 4 > _end)
                    throw Damaged();
                _position += 4;
                return U32(_data, _position - 4);
            }
        }

        private static void Need(Box box, int size)
        {
            if (box.End - box.Start < size)
                throw Damaged();
        }

        private static FormatException Damaged()
        {
            return new FormatException("Файл MP4 повреждён");
        }

        private static int U16(byte[] data, int at)
        {
            return data[at] << 8 | data[at + 1];
        }

        private static uint U32(byte[] data, int at)
        {
            return (uint)(data[at] << 24 | data[at + 1] << 16 | data[at + 2] << 8 | data[at + 3]);
        }

        private static ulong U64(byte[] data, int at)
        {
            return (ulong)U32(data, at) << 32 | U32(data, at + 4);
        }

        #endregion
    }
}
