namespace Golub.TL
{
    /// <summary>Любой конструктор или метод TL.</summary>
    public abstract class TLObject
    {
        /// <summary>Идентификатор конструктора (CRC32 его определения).</summary>
        public abstract uint Constructor { get; }

        /// <summary>Записывает объект вместе с идентификатором конструктора.</summary>
        public virtual void Write(TLWriter w)
        {
            w.WriteUInt32(Constructor);
            WriteBody(w);
        }

        /// <summary>Записывает только поля, без идентификатора конструктора.</summary>
        public abstract void WriteBody(TLWriter w);

        public byte[] ToBytes()
        {
            var w = new TLWriter();
            Write(w);
            return w.ToArray();
        }
    }

    /// <summary>Вызов метода API. Тип ответа известен заранее, поэтому метод сам его и читает.</summary>
    public abstract class TLMethod<TResult> : TLObject
    {
        public abstract TResult ReadResult(TLReader r);
    }

    /// <summary>
    /// Объект, который приложение не поддерживает. Его байты сохранены целиком,
    /// поэтому при повторной записи (например, в кэш) ничего не теряется.
    /// </summary>
    public interface ITLOpaque
    {
        uint Constructor { get; }

        /// <summary>Объект целиком, включая идентификатор конструктора.</summary>
        byte[] Raw { get; }
    }

    /// <summary>Значение типа, для которого классы не создаются совсем.</summary>
    public sealed class TLOpaque : TLObject, ITLOpaque
    {
        public TLOpaque(byte[] raw)
        {
            if (raw == null || raw.Length < 4 || raw.Length % 4 != 0)
                throw new TLException("Неверная длина объекта TL");
            Raw = raw;
        }

        public byte[] Raw { get; }

        public override uint Constructor
        {
            get { return (uint)(Raw[0] | Raw[1] << 8 | Raw[2] << 16 | Raw[3] << 24); }
        }

        public override void Write(TLWriter w)
        {
            w.WriteRaw(Raw, 0, Raw.Length);
        }

        public override void WriteBody(TLWriter w)
        {
            w.WriteRaw(Raw, 4, Raw.Length - 4);
        }
    }
}
