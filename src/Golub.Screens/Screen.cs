using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Golub.Screens
{
    /// <summary>
    /// Содержимое экрана без привязки к телефону: разметка только показывает его свойства. Создавать и менять экран
    /// можно лишь в потоке интерфейса; события клиента приходят из фонового и переносятся сюда через <see cref="OnUi"/>.
    /// </summary>
    public abstract class Screen : INotifyPropertyChanged, IDisposable
    {
        private readonly SynchronizationContext _ui = SynchronizationContext.Current;
        private bool _isClosed;

        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>Пользователь ушёл с экрана: события клиента больше не нужны.</summary>
        public void Dispose()
        {
            if (_isClosed)
                return;
            _isClosed = true;
            OnClosed();
        }

        protected virtual void OnClosed()
        {
        }

        protected void OnUi(Action action)
        {
            if (_ui == null)
                RunIfOpen(action);
            else
                _ui.Post(_ => RunIfOpen(action), null);
        }

        protected void Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (Equals(field, value))
                return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        private void RunIfOpen(Action action)
        {
            if (!_isClosed)
                action();
        }
    }
}
