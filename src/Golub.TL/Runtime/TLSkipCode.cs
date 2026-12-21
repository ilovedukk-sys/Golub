namespace Golub.TL
{
    /// <summary>Операции таблицы пропуска. Файл общий для TLSkipTable и генератора.</summary>
    internal static class TLSkipCode
    {
        public const byte End = 0;
        public const byte Words = 1; // + число 4-байтных слов
        public const byte Bytes = 2;
        public const byte Bool = 3;
        public const byte Flags = 4;
        public const byte Object = 5; // + номер типа, 2 байта
        public const byte Vector = 6; // + операция для элемента
        public const byte If = 7; // + номер поля флагов << 5 | бит, затем операция
    }
}
