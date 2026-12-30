using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace W11DI.Gui
{
    /// <summary>true = Visible, false = Collapsed; ConverterParameter "not" turns it round.</summary>
    public sealed class BoolToVisibility : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool b = value is bool && (bool)value;
            if ("not".Equals(parameter)) b = !b;
            return b ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
