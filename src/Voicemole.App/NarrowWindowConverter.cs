using System.Globalization;
using System.Windows.Data;

namespace Voicemole.App;
public sealed class NarrowWindowConverter : IValueConverter
{
    public object Convert(object value,Type targetType,object parameter,CultureInfo culture) => value is double width && width<1380;
    public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture) => throw new NotSupportedException();
}
