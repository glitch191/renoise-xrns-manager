using System.Globalization;
using System.Windows.Data;

namespace RenoiseXrnsManager.Views;

public sealed class InverseConverter : IValueConverter
{
    public static InverseConverter Instance { get; } = new();
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
}
