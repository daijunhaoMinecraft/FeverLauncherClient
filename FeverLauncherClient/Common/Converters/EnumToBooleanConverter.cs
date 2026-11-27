using System;
using System.Globalization;
using System.Windows.Data;

namespace FeverLauncherClient.Common.Converters
{
    /// <summary>
    /// Binds a radio button to one value of an enum.
    /// </summary>
    public sealed class EnumToBooleanConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null || parameter == null)
            {
                return false;
            }

            return string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (!(value is bool) || !(bool)value || parameter == null)
            {
                return Binding.DoNothing;
            }

            Type enumType = Nullable.GetUnderlyingType(targetType) ?? targetType;
            if (enumType == null || !enumType.IsEnum)
            {
                return Binding.DoNothing;
            }

            try
            {
                return Enum.Parse(enumType, parameter.ToString(), true);
            }
            catch
            {
                return Binding.DoNothing;
            }
        }
    }
}
