using System.Globalization;
using System.IO;
using System.Windows.Data;

namespace Voicemole.App;
public sealed class ReferenceFileLabel : IValueConverter
{
    public object Convert(object value,Type targetType,object parameter,CultureInfo culture)
    {
        string path=value?.ToString()??"";
        string metadata=path+".json";
        if(!File.Exists(metadata)&&Path.GetFileName(path)=="reference.wav")metadata=Path.Combine(Path.GetDirectoryName(path)??"","reference.json");
        try
        {
            if(File.Exists(metadata))
            {
                using var json=System.Text.Json.JsonDocument.Parse(File.ReadAllText(metadata));
                if(json.RootElement.TryGetProperty("title",out var title)&&title.ValueKind==System.Text.Json.JsonValueKind.String&&!string.IsNullOrWhiteSpace(title.GetString()))return title.GetString()!;
            }
        }
        catch(IOException) { }
        catch(UnauthorizedAccessException) { }
        catch(System.Text.Json.JsonException) { }
        return Path.GetFileName(path);
    }
    public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture) => throw new NotSupportedException();
}
