using System.Globalization;
using System.Windows.Data;

namespace BambuProcessControl.Desktop;

public sealed class PaneHeightConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var height = value is double number && double.IsFinite(number) ? number : 940;
        var maximum = double.Parse(parameter.ToString()!, CultureInfo.InvariantCulture);
        return Math.Clamp(height - 680, 70, maximum);
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
