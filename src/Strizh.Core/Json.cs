using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Strizh
{
    /// <summary>
    /// Прочитанный JSON. Чего в нём нет, то читается как пустое значение, а не как ошибка: YouTube часто меняет устройство
    /// ответов, и из-за одного пропавшего поля не должен пропадать весь список.
    /// </summary>
    public sealed class Json
    {
        private const int MaxDepth = 128;

        private static readonly Json Missing = new Json(null);
        private static readonly Json[] NoItems = new Json[0];

        // Dictionary, List, string, bool или null. Числа хранятся текстом: у части полей YouTube то число, то строка.
        private readonly object _value;

        private Json(object value)
        {
            _value = value;
        }

        /// <summary>Поле объекта.</summary>
        public Json this[string name]
        {
            get
            {
                var map = _value as Dictionary<string, Json>;
                Json value;
                return map != null && map.TryGetValue(name, out value) ? value : Missing;
            }
        }

        /// <summary>Элемент массива.</summary>
        public Json this[int index]
        {
            get
            {
                var items = Items;
                return index >= 0 && index < items.Count ? items[index] : Missing;
            }
        }

        public IReadOnlyList<Json> Items
        {
            get { return (IReadOnlyList<Json>)(_value as List<Json>) ?? NoItems; }
        }

        public bool Exists
        {
            get { return _value != null; }
        }

        /// <summary>Строка или число как текст; null, если здесь не они.</summary>
        public string Text
        {
            get { return _value as string; }
        }

        public bool IsTrue
        {
            get { return _value is bool && (bool)_value; }
        }

        public long Number
        {
            get
            {
                double number;
                return double.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && Math.Abs(number) < long.MaxValue ? (long)number : 0;
            }
        }

        #region Чтение

        /// <exception cref="FormatException">Это не JSON.</exception>
        public static Json Parse(string text)
        {
            var position = 0;
            var result = Read(text, ref position, 0);
            SkipSpaces(text, ref position);
            if (position != text.Length)
                throw Wrong(position);
            return result;
        }

        private static Json Read(string text, ref int position, int depth)
        {
            if (depth > MaxDepth)
                throw Wrong(position);
            SkipSpaces(text, ref position);
            switch (Peek(text, position))
            {
                case '{':
                    return new Json(ReadMap(text, ref position, depth));
                case '[':
                    return new Json(ReadList(text, ref position, depth));
                case '"':
                    return new Json(ReadString(text, ref position));
                case 't':
                    Expect(text, ref position, "true");
                    return new Json(true);
                case 'f':
                    Expect(text, ref position, "false");
                    return new Json(false);
                case 'n':
                    Expect(text, ref position, "null");
                    return Missing;
                default:
                    return new Json(ReadNumber(text, ref position));
            }
        }

        private static Dictionary<string, Json> ReadMap(string text, ref int position, int depth)
        {
            var map = new Dictionary<string, Json>();
            position++;
            SkipSpaces(text, ref position);
            if (Peek(text, position) == '}')
            {
                position++;
                return map;
            }
            while (true)
            {
                SkipSpaces(text, ref position);
                if (Peek(text, position) != '"')
                    throw Wrong(position);
                var name = ReadString(text, ref position);
                SkipSpaces(text, ref position);
                Expect(text, ref position, ":");
                map[name] = Read(text, ref position, depth + 1);
                if (IsLast(text, ref position, '}'))
                    return map;
            }
        }

        private static List<Json> ReadList(string text, ref int position, int depth)
        {
            var list = new List<Json>();
            position++;
            SkipSpaces(text, ref position);
            if (Peek(text, position) == ']')
            {
                position++;
                return list;
            }
            while (true)
            {
                list.Add(Read(text, ref position, depth + 1));
                if (IsLast(text, ref position, ']'))
                    return list;
            }
        }

        private static bool IsLast(string text, ref int position, char end)
        {
            SkipSpaces(text, ref position);
            var next = Peek(text, position);
            if (next != ',' && next != end)
                throw Wrong(position);
            position++;
            return next == end;
        }

        private static string ReadString(string text, ref int position)
        {
            var start = ++position;
            while (Peek(text, position) != '"' && text[position] != '\\')
                position++;
            if (text[position] == '"')
                return text.Substring(start, position++ - start); // почти все строки такие, без особых знаков

            var result = new StringBuilder(text, start, position - start, 2 * (position - start) + 16);
            while (true)
            {
                var letter = Peek(text, position++);
                if (letter == '"')
                    return result.ToString();
                if (letter != '\\')
                {
                    result.Append(letter);
                    continue;
                }
                letter = Peek(text, position++);
                switch (letter)
                {
                    case 'n':
                        result.Append('\n');
                        break;
                    case 't':
                        result.Append('\t');
                        break;
                    case 'r':
                        result.Append('\r');
                        break;
                    case 'b':
                        result.Append('\b');
                        break;
                    case 'f':
                        result.Append('\f');
                        break;
                    case 'u':
                        ushort code;
                        if (position + 4 > text.Length || !ushort.TryParse(text.Substring(position, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out code))
                            throw Wrong(position);
                        result.Append((char)code);
                        position += 4;
                        break;
                    case '"':
                    case '\\':
                    case '/':
                        result.Append(letter);
                        break;
                    default:
                        throw Wrong(position);
                }
            }
        }

        private static string ReadNumber(string text, ref int position)
        {
            var start = position;
            while (position < text.Length && "+-.eE0123456789".IndexOf(text[position]) >= 0)
                position++;
            var number = text.Substring(start, position - start);
            double value;
            if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                throw Wrong(start);
            return number;
        }

        private static void SkipSpaces(string text, ref int position)
        {
            while (position < text.Length && (text[position] == ' ' || text[position] == '\n' || text[position] == '\r' || text[position] == '\t'))
                position++;
        }

        private static char Peek(string text, int position)
        {
            if (position >= text.Length)
                throw Wrong(position);
            return text[position];
        }

        private static void Expect(string text, ref int position, string word)
        {
            if (string.CompareOrdinal(text, position, word, 0, word.Length) != 0)
                throw Wrong(position);
            position += word.Length;
        }

        private static FormatException Wrong(int position)
        {
            return new FormatException("Это не JSON: ошибка в знаке " + position);
        }

        #endregion

        #region Запись

        /// <summary>Объект из пар «имя, значение». Поля со значением null пропускаются.</summary>
        public static Dictionary<string, object> Map(params object[] pairs)
        {
            var map = new Dictionary<string, object>();
            for (var i = 0; i < pairs.Length; i += 2)
                if (pairs[i + 1] != null)
                    map[(string)pairs[i]] = pairs[i + 1];
            return map;
        }

        public static string Write(object value)
        {
            var result = new StringBuilder();
            Write(result, value);
            return result.ToString();
        }

        private static void Write(StringBuilder to, object value)
        {
            var map = value as Dictionary<string, object>;
            var text = value as string;
            if (map != null)
            {
                var separator = "{";
                foreach (var pair in map)
                {
                    to.Append(separator);
                    WriteString(to, pair.Key);
                    to.Append(':');
                    Write(to, pair.Value);
                    separator = ",";
                }
                to.Append(map.Count == 0 ? "{}" : "}");
            }
            else if (text != null)
                WriteString(to, text);
            else if (value is bool)
                to.Append((bool)value ? "true" : "false");
            else
                to.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        private static void WriteString(StringBuilder to, string text)
        {
            to.Append('"');
            foreach (var letter in text)
                if (letter == '"' || letter == '\\')
                    to.Append('\\').Append(letter);
                else if (letter < ' ')
                    to.Append("\\u").Append(((int)letter).ToString("x4"));
                else
                    to.Append(letter);
            to.Append('"');
        }

        #endregion
    }
}
