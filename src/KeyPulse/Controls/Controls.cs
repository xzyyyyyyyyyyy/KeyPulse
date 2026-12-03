using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace KeyPulse
{
    /// <summary>A button drawn as a physical keycap. IsDown latches it pressed; IsActive shows the "waiting for a key" ring.</summary>
    public class Keycap : Button
    {
        public static readonly DependencyProperty IsDownProperty =
            DependencyProperty.Register(nameof(IsDown), typeof(bool), typeof(Keycap), new PropertyMetadata(false));

        public static readonly DependencyProperty IsActiveProperty =
            DependencyProperty.Register(nameof(IsActive), typeof(bool), typeof(Keycap), new PropertyMetadata(false));

        public static readonly DependencyProperty SubLegendProperty =
            DependencyProperty.Register(nameof(SubLegend), typeof(string), typeof(Keycap), new PropertyMetadata(null));

        public bool IsDown
        {
            get => (bool)GetValue(IsDownProperty);
            set => SetValue(IsDownProperty, value);
        }

        public bool IsActive
        {
            get => (bool)GetValue(IsActiveProperty);
            set => SetValue(IsActiveProperty, value);
        }

        public string SubLegend
        {
            get => (string)GetValue(SubLegendProperty);
            set => SetValue(SubLegendProperty, value);
        }
    }

    /// <summary>Numeric text box behaviour: digits only, ↑/↓ and mouse wheel to adjust, click selects all.</summary>
    public static class Num
    {
        public static readonly DependencyProperty OnProperty =
            DependencyProperty.RegisterAttached("On", typeof(bool), typeof(Num), new PropertyMetadata(false, OnChanged));
        public static readonly DependencyProperty StepProperty =
            DependencyProperty.RegisterAttached("Step", typeof(int), typeof(Num), new PropertyMetadata(1));
        public static readonly DependencyProperty MinProperty =
            DependencyProperty.RegisterAttached("Min", typeof(int), typeof(Num), new PropertyMetadata(0));
        public static readonly DependencyProperty MaxProperty =
            DependencyProperty.RegisterAttached("Max", typeof(int), typeof(Num), new PropertyMetadata(9999999));

        public static bool GetOn(DependencyObject d) => (bool)d.GetValue(OnProperty);
        public static void SetOn(DependencyObject d, bool v) => d.SetValue(OnProperty, v);
        public static int GetStep(DependencyObject d) => (int)d.GetValue(StepProperty);
        public static void SetStep(DependencyObject d, int v) => d.SetValue(StepProperty, v);
        public static int GetMin(DependencyObject d) => (int)d.GetValue(MinProperty);
        public static void SetMin(DependencyObject d, int v) => d.SetValue(MinProperty, v);
        public static int GetMax(DependencyObject d) => (int)d.GetValue(MaxProperty);
        public static void SetMax(DependencyObject d, int v) => d.SetValue(MaxProperty, v);

        static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is TextBox tb) || !(bool)e.NewValue) return;
            InputMethod.SetIsInputMethodEnabled(tb, false);
            tb.MaxLength = 7;
            tb.PreviewTextInput += (s, a) => a.Handled = !a.Text.All(char.IsDigit);
            DataObject.AddPastingHandler(tb, OnPaste);
            tb.PreviewKeyDown += OnKeyDown;
            tb.PreviewMouseWheel += OnWheel;
            tb.LostKeyboardFocus += (s, a) => Normalize(tb);
            tb.PreviewMouseLeftButtonDown += (s, a) =>
            {
                if (!tb.IsKeyboardFocusWithin)
                {
                    tb.Focus();
                    a.Handled = true;
                }
            };
            tb.GotKeyboardFocus += (s, a) => tb.SelectAll();
        }

        static void OnPaste(object sender, DataObjectPastingEventArgs e)
        {
            if (e.DataObject.GetDataPresent(typeof(string)))
            {
                var text = (string)e.DataObject.GetData(typeof(string));
                if (text != null && text.Trim().All(char.IsDigit)) return;
            }
            e.CancelCommand();
        }

        static int Clamp(TextBox tb, long v) => (int)Math.Max(GetMin(tb), Math.Min(GetMax(tb), v));

        static void Bump(TextBox tb, int direction, bool big)
        {
            long.TryParse(tb.Text, out long v);
            int step = GetStep(tb) * (big ? 10 : 1);
            v = Clamp(tb, v + direction * step);
            tb.Text = v.ToString(CultureInfo.InvariantCulture);
            tb.CaretIndex = tb.Text.Length;
        }

        static void OnKeyDown(object sender, KeyEventArgs e)
        {
            var tb = (TextBox)sender;
            bool big = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (e.Key == Key.Up) { Bump(tb, 1, big); e.Handled = true; }
            else if (e.Key == Key.Down) { Bump(tb, -1, big); e.Handled = true; }
            else if (e.Key == Key.Enter) { Normalize(tb); tb.SelectAll(); e.Handled = true; }
        }

        static void OnWheel(object sender, MouseWheelEventArgs e)
        {
            var tb = (TextBox)sender;
            if (!tb.IsKeyboardFocusWithin) return; // let the list scroll unless the field is being edited
            bool big = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            Bump(tb, e.Delta > 0 ? 1 : -1, big);
            e.Handled = true;
        }

        static void Normalize(TextBox tb)
        {
            if (!long.TryParse(tb.Text, out long v)) v = GetMin(tb);
            string s = Clamp(tb, v).ToString(CultureInfo.InvariantCulture);
            if (tb.Text != s) tb.Text = s;
        }
    }

    public sealed class BoolToVisibility : IValueConverter
    {
        public bool Invert { get; set; }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool b = value is bool v && v;
            if (Invert) b = !b;
            return b ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is Visibility v && (v == Visibility.Visible) != Invert;
    }

    /// <summary>For segmented RadioButtons bound to an int index.</summary>
    public sealed class IndexEquals : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value != null && parameter != null && value.ToString() == parameter.ToString();

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is bool b && b ? int.Parse(parameter.ToString(), CultureInfo.InvariantCulture) : Binding.DoNothing;
    }
}
