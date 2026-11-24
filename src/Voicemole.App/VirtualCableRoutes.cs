using System.Text.RegularExpressions;

namespace Voicemole.App;
public static class VirtualCableRoutes
{
    private static string Key(string name)=>Regex.Replace(Regex.Replace(name.ToLowerInvariant(),@"\b(input|output|playback|recording)\b",""),@"\s+"," ").Trim();
    public static AudioDevice? RecordingFor(AudioDevice render,IEnumerable<AudioDevice> recording)
    {
        if(!render.IsVirtual||!Regex.IsMatch(render.Name,@"\bcable(?:[- ][a-z])?\s+input\b",RegexOptions.IgnoreCase))return null;
        return recording.FirstOrDefault(d=>d.IsVirtual&&Regex.IsMatch(d.Name,@"\bcable(?:[- ][a-z])?\s+output\b",RegexOptions.IgnoreCase)&&Key(d.Name)==Key(render.Name));
    }
}
