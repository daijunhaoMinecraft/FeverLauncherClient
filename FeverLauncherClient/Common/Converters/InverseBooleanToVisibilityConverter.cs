using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace FeverLauncherClient.Common.Converters
{
    /// <summary>
    /// Collapses an element when the bound value is <c>true</c>.
    /// </summary>
    public sealed class InverseBooleanToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool flag = value is bool && (bool)value;
            return flag ? Visibility.Collapsed : Visibility.Visible;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is Visibility && (Visibility)value != Visibility.Visible;
        }
    }
}
