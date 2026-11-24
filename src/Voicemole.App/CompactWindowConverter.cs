using System.Globalization;
using System.Windows.Data;

namespace Voicemole.App;

public sealed class CompactWindowConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is double height && height < 860;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
