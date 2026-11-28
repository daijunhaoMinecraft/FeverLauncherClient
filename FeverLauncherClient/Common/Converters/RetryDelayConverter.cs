using System;
using System.Globalization;
using System.Windows.Data;

namespace FeverLauncherClient.Common.Converters
{
    /// <summary>
    /// Renders a retry backoff in milliseconds as readable text ("不等待",
    /// "500 毫秒", "2 秒"), so the settings combo box does not show raw numbers.
    /// </summary>
    public sealed class RetryDelayConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (!(value is int))
            {
                return value == null ? string.Empty : value.ToString();
            }

            int milliseconds = (int)value;
            if (milliseconds <= 0)
            {
                return "不等待";
            }

            if (milliseconds < 1000)
            {
                return milliseconds.ToString(CultureInfo.InvariantCulture) + " 毫秒";
            }

            double seconds = milliseconds / 1000.0;
            return seconds.ToString(seconds % 1 == 0 ? "0" : "0.#", CultureInfo.InvariantCulture) + " 秒";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
