using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media;

namespace KeyPulse
{
    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }

        protected void Raise([CallerMemberName] string name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        protected void Raise(params string[] names)
        {
            foreach (var n in names) Raise(n);
        }
    }

    public sealed class RelayCommand : ICommand
    {
        readonly Action<object> execute;
        readonly Func<object, bool> canExecute;

        public RelayCommand(Action<object> execute, Func<object, bool> canExecute = null)
        {
            this.execute = execute;
            this.canExecute = canExecute;
        }

        public RelayCommand(Action execute, Func<bool> canExecute = null)
            : this(_ => execute(), canExecute == null ? (Func<object, bool>)null : _ => canExecute())
        {
        }

        public bool CanExecute(object parameter) => canExecute == null || canExecute(parameter);

        public void Execute(object parameter) => execute(parameter);

        public event EventHandler CanExecuteChanged
        {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }
    }

    public sealed class LogItem
    {
        public string Time { get; }
        public string Text { get; }
        public Brush Brush { get; }

        public LogItem(DateTime time, string text, int kind)
        {
            Time = time.ToString("HH:mm:ss.fff");
            Text = text;
            Brush = Palette.ForLog(kind);
        }
    }

    /// <summary>Brushes the view model hands to bindings (kept in sync with Theme.xaml).</summary>
    public static class Palette
    {
        public static readonly Brush Text = Make(0x17, 0x17, 0x17);
        public static readonly Brush Muted = Make(0x71, 0x71, 0x7A);
        public static readonly Brush Faint = Make(0xA1, 0xA1, 0xAA);
        public static readonly Brush Yellow = Make(0xD9, 0x77, 0x06);   // warning / paused
        public static readonly Brush Red = Make(0xDC, 0x26, 0x26);
        public static readonly Brush Mint = Make(0x16, 0xA3, 0x4A);     // running / ok
        public static readonly Brush ActionText = Make(0x3F, 0x3F, 0x46);

        static Brush Make(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        public static Brush ForLog(int kind)
        {
            switch (kind)
            {
                case 1: return ActionText;
                case 2: return Yellow;
                case 3: return Red;
                case 4: return Mint;
                default: return Muted;
            }
        }
    }
}
