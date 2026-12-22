using System.Threading;

namespace Golub.App
{
    /// <summary>
    /// Признак «приложение на экране» для фоновой задачи: она работает в другом процессе и мешать ему не должна.
    /// Если приложение упадёт, система закроет Mutex сама, поэтому признак не застрянет, как застряла бы запись в файле.
    /// </summary>
    internal static class AppPresence
    {
        private const string Name = "Golub.OnScreen";

        private static Mutex _mark;

        public static bool IsOnScreen
        {
            get
            {
                Mutex mark;
                if (!Mutex.TryOpenExisting(Name, out mark))
                    return false;
                mark.Dispose();
                return true;
            }
        }

        public static void Set(bool isOnScreen)
        {
            if (isOnScreen && _mark == null)
            {
                _mark = new Mutex(false, Name);
            }
            else if (!isOnScreen && _mark != null)
            {
                _mark.Dispose();
                _mark = null;
            }
        }
    }
}
