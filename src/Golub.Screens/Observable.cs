using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Golub.Screens
{
    /// <summary>То, что показывает разметка: она сама обновляется, когда свойство меняется.</summary>
    public abstract class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (Equals(field, value))
                return;
            field = value;
            Raise(name);
        }

        protected void Raise(string name)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
