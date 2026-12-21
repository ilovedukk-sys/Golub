using System;

namespace Golub.TL
{
    /// <summary>Данные не соответствуют схеме TL или объект заполнен не полностью.</summary>
    public class TLException : Exception
    {
        public TLException(string message) : base(message)
        {
        }
    }
}
