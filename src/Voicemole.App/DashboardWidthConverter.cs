using System.Globalization;
using System.Windows.Data;
namespace Voicemole.App;
public sealed class DashboardWidthConverter : IValueConverter
{
    public string Kind { get; set; } = "Legend";
    public object Convert(object value,Type targetType,object parameter,CultureInfo culture)
    {
        double width=value is double number?number:1680;
        return Kind=="Legend" ? width<1380?0d:180d : width<1380?240d:380d;
    }
    public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>throw new NotSupportedException();
}
