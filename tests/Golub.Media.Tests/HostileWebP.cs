using System.Buffers.Binary;

namespace Golub.Media.Tests;

/// <summary>Собирает файлы WebP, какие не сделает ни один честный кодировщик: маленькие, но рассчитанные на перерасход памяти и стека.</summary>
static class HostileWebP
{
    /// <summary>Картинка из одной точки, в которой заявлено 65536 групп кодов, а самих кодов нет.</summary>
    public static byte[] ManyMissingGroups()
    {
        var bits = new BitWriter();
        StartImage(bits, 1, 1, 2);
        bits.SingleCode(255); // номер группы — это зелёный и красный: 255 и 255
        bits.SingleCode(255);
        for (var i = 0; i < 3; i++)
            bits.SingleCode(0);
        return File(("VP8L", bits.ToArray()));
    }

    /// <summary>То же, но все 65536 групп настоящие, разные и нужны картинке.</summary>
    public static byte[] ManyRealGroups()
    {
        var bits = new BitWriter();
        StartImage(bits, 1024, 1024, 2); // участки 4×4: их ровно 65536
        for (var i = 0; i < 2; i++)
            bits.EqualCode();
        for (var i = 0; i < 3; i++)
            bits.SingleCode(0);
        for (var i = 0; i < 65536; i++)
        {
            bits.WriteReversed(i & 255);
            bits.WriteReversed(i >> 8);
        }
        for (var i = 0; i < 65536 * 5; i++)
            bits.PairCode(1, 2);
        return File(("VP8L", bits.ToArray()));
    }

    /// <summary>Исправный файл в несколько байт с одноцветной картинкой любого размера.</summary>
    public static byte[] Blank(int width, int height)
    {
        var bits = new BitWriter();
        bits.Write(0x2F, 8);
        bits.Write(width - 1, 14);
        bits.Write(height - 1, 14);
        bits.Write(0, 1 + 3 + 1 + 1 + 1); // прозрачность, версия; ни преобразований, ни кэша, ни карты
        for (var i = 0; i < 5; i++)
            bits.SingleCode(i == 0 ? 100 : 0);
        return File(("VP8L", bits.ToArray()));
    }

    /// <summary>Кадры анимации, вложенные друг в друга.</summary>
    public static byte[] NestedFrames(int depth)
    {
        var body = new byte[depth * 24];
        for (var at = 0; at < body.Length; at += 24)
        {
            "ANMF"u8.CopyTo(body.AsSpan(at));
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(at + 4), body.Length - at - 8);
        }
        return File(body);
    }

    public static byte[] File(params (string Name, byte[] Content)[] parts)
    {
        var body = new MemoryStream();
        var w = new BinaryWriter(body);
        foreach (var (name, content) in parts)
        {
            w.Write(System.Text.Encoding.ASCII.GetBytes(name));
            w.Write(content.Length);
            w.Write(content);
            if (content.Length % 2 == 1)
                w.Write((byte)0);
        }
        return File(body.ToArray());
    }

    static byte[] File(byte[] body)
    {
        var file = new MemoryStream();
        var w = new BinaryWriter(file);
        w.Write("RIFF"u8);
        w.Write(body.Length + 4);
        w.Write("WEBP"u8);
        w.Write(body);
        return file.ToArray();
    }

    // Заголовок VP8L без преобразований и начало карты групп.
    static void StartImage(BitWriter bits, int width, int height, int blockBits)
    {
        bits.Write(0x2F, 8);
        bits.Write(width - 1, 14);
        bits.Write(height - 1, 14);
        bits.Write(0, 1 + 3); // прозрачность и версия
        bits.Write(0, 1); // преобразований нет
        bits.Write(0, 1); // кэша цветов нет
        bits.Write(1, 1); // карта есть
        bits.Write(blockBits - 2, 3);
        bits.Write(0, 1); // у карты кэша тоже нет
    }

    sealed class BitWriter
    {
        readonly List<byte> _bytes = [];
        int _count;

        public void Write(int value, int bits)
        {
            for (var i = 0; i < bits; i++, _count++)
            {
                if (_count % 8 == 0)
                    _bytes.Add(0);
                _bytes[^1] |= (byte)((value >> i & 1) << _count % 8);
            }
        }

        /// <summary>Код из восьми бит, старшим вперёд.</summary>
        public void WriteReversed(int value)
        {
            for (var i = 7; i >= 0; i--)
                Write(value >> i, 1);
        }

        /// <summary>Код с единственным символом: сам символ потом не занимает ни бита.</summary>
        public void SingleCode(int symbol)
        {
            Write(1, 1);
            Write(0, 1);
            Write(1, 1);
            Write(symbol, 8);
        }

        public void PairCode(int first, int second)
        {
            Write(1, 1);
            Write(1, 1);
            Write(1, 1);
            Write(first, 8);
            Write(second, 8);
        }

        /// <summary>Код, в котором у первых 256 символов по восемь бит.</summary>
        public void EqualCode()
        {
            Write(0, 1);
            Write(12 - 4, 4);
            for (var i = 0; i < 12; i++)
                Write(i == 11 ? 1 : 0, 3); // двенадцатой записана длина 8
            Write(1, 1);
            Write(3, 3);
            Write(256 - 2, 8);
        }

        public byte[] ToArray() => [.. _bytes];
    }
}
