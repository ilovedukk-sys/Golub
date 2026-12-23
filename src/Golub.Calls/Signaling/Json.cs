using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Golub.Calls
{
    /// <summary>
    /// Читает и пишет JSON: своего разбора в netstandard1.2 нет. Объект — Dictionary, массив — List, остальное — string, double,
    /// bool и null.
    /// </summary>
    internal static class Json
    {
        private const int MaxDepth = 32;

        #region Запись

        public static string Write(object value)
        {
            var result = new StringBuilder();
            Write(result, value);
            return result.ToString();
        }

        private static void Write(StringBuilder to, object value)
        {
            var text = value as string;
            var map = value as Dictionary<string, object>;
            var list = value as IEnumerable<object>;
            if (value == null)
                to.Append("null");
            else if (text != null)
                WriteString(to, text);
            else if (value is bool)
                to.Append((bool)value ? "true" : "false");
            else if (map != null)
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
            else if (list != null)
            {
                to.Append('[');
                var isFirst = true;
                foreach (var item in list)
                {
                    if (!isFirst)
                        to.Append(',');
                    isFirst = false;
                    Write(to, item);
                }
                to.Append(']');
            }
            else
                to.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        private static void WriteString(StringBuilder to, string text)
        {
            to.Append('"');
            foreach (var c in text)
                if (c == '"' || c == '\\')
                    to.Append('\\').Append(c);
                else if (c < ' ')
                    to.Append("\\u").Append(((int)c).ToString("x4"));
                else
                    to.Append(c);
            to.Append('"');
        }

        #endregion

        #region Чтение

        /// <exception cref="FormatException">Это не JSON.</exception>
        public static object Read(string text)
        {
            var at = 0;
            var value = ReadValue(text, ref at, 0);
            Skip(text, ref at);
            if (at != text.Length)
                throw Wrong(at);
            return value;
        }

        private static object ReadValue(string text, ref int at, int depth)
        {
            if (depth > MaxDepth)
                throw Wrong(at);
            Skip(text, ref at);
            switch (Peek(text, at))
            {
                case '{':
                    return ReadMap(text, ref at, depth);
                case '[':
                    return ReadList(text, ref at, depth);
                case '"':
                    return ReadString(text, ref at);
                case 't':
                    return Expect(text, ref at, "true", true);
                case 'f':
                    return Expect(text, ref at, "false", false);
                case 'n':
                    return Expect(text, ref at, "null", null);
                default:
                    return ReadNumber(text, ref at);
            }
        }

        private static Dictionary<string, object> ReadMap(string text, ref int at, int depth)
        {
            var result = new Dictionary<string, object>();
            at++;
            Skip(text, ref at);
            if (Peek(text, at) == '}')
            {
                at++;
                return result;
            }
            while (true)
            {
                Skip(text, ref at);
                if (Peek(text, at) != '"')
                    throw Wrong(at);
                var key = ReadString(text, ref at);
                Skip(text, ref at);
                if (Peek(text, at++) != ':')
                    throw Wrong(at);
                result[key] = ReadValue(text, ref at, depth + 1);
                Skip(text, ref at);
                var next = Peek(text, at++);
                if (next == '}')
                    return result;
                if (next != ',')
                    throw Wrong(at);
            }
        }

        private static List<object> ReadList(string text, ref int at, int depth)
        {
            var result = new List<object>();
            at++;
            Skip(text, ref at);
            if (Peek(text, at) == ']')
            {
                at++;
                return result;
            }
            while (true)
            {
                result.Add(ReadValue(text, ref at, depth + 1));
                Skip(text, ref at);
                var next = Peek(text, at++);
                if (next == ']')
                    return result;
                if (next != ',')
                    throw Wrong(at);
            }
        }

        private static string ReadString(string text, ref int at)
        {
            var result = new StringBuilder();
            for (at++; ; at++)
            {
                var c = Peek(text, at);
                if (c == '"')
                {
                    at++;
                    return result.ToString();
                }
                if (c != '\\')
                {
                    result.Append(c);
                    continue;
                }
                c = Peek(text, ++at);
                var known = "bfnrt".IndexOf(c);
                if (c == 'u')
                {
                    int code;
                    if (at + 4 >= text.Length || !int.TryParse(text.Substring(at + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out code))
                        throw Wrong(at);
                    result.Append((char)code);
                    at += 4;
                }
                else if (known >= 0)
                    result.Append("\b\f\n\r\t"[known]);
                else if (c == '"' || c == '\\' || c == '/')
                    result.Append(c);
                else
                    throw Wrong(at);
            }
        }

        private static double ReadNumber(string text, ref int at)
        {
            var start = at;
            while (at < text.Length && "+-0123456789.eE".IndexOf(text[at]) >= 0)
                at++;
            double value;
            if (!double.TryParse(text.Substring(start, at - start), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                throw Wrong(start);
            return value;
        }

        private static object Expect(string text, ref int at, string word, object value)
        {
            if (string.CompareOrdinal(text, at, word, 0, word.Length) != 0)
                throw Wrong(at);
            at += word.Length;
            return value;
        }

        private static char Peek(string text, int at)
        {
            if (at >= text.Length)
                throw Wrong(at);
            return text[at];
        }

        private static void Skip(string text, ref int at)
        {
            while (at < text.Length && " \t\r\n".IndexOf(text[at]) >= 0)
                at++;
        }

        private static FormatException Wrong(int at)
        {
            return new FormatException("Ошибка в JSON, знак " + at);
        }

        #endregion
    }
}
