using System;
using System.Threading.Tasks;

namespace Golub.Screens
{
    public enum SettingKind
    {
        /// <summary>Заголовок над группой настроек.</summary>
        Header,

        /// <summary>Пояснение мелким шрифтом.</summary>
        Note,

        /// <summary>Строка, на которую нажимают.</summary>
        Action,

        /// <summary>Включено или выключено.</summary>
        Toggle,
    }

    /// <summary>Строка в настройках.</summary>
    public sealed class SettingItem : Observable
    {
        private string _value;
        private bool _isOn;
        private Func<Task> _action;

        internal SettingItem(SettingKind kind, string title, string value, bool isOn, Func<Task> action)
        {
            Kind = kind;
            Title = title;
            _value = value;
            _isOn = isOn;
            _action = action;
        }

        public SettingKind Kind { get; }
        public string Title { get; }

        /// <summary>Нынешнее значение под названием или null.</summary>
        public string Value
        {
            get { return _value; }
            private set { Set(ref _value, value); }
        }

        public bool IsOn
        {
            get { return _isOn; }
            private set { Set(ref _isOn, value); }
        }

        internal Task RunAsync()
        {
            return _action == null ? Task.FromResult(true) : _action();
        }

        internal bool IsSameRow(SettingItem other)
        {
            return Kind == other.Kind && Title == other.Title;
        }

        internal void Update(SettingItem fresh)
        {
            Value = fresh.Value;
            IsOn = fresh.IsOn;
            _action = fresh._action;
        }
    }
}
