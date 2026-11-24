using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Voicemole.App;

public static class ThemeManager
{
    public static bool IsDark { get; private set; }
    public static void Apply(string? theme)
    {
        IsDark = string.Equals(theme, "Dark", StringComparison.OrdinalIgnoreCase);
        var palette = new ResourceDictionary { Source = new Uri($"Themes/{(IsDark ? "Dark" : "Light")}.xaml", UriKind.Relative) };
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        if (dictionaries.Count == 0) dictionaries.Add(palette); else dictionaries[0] = palette;
        Application.Current.Resources["ThemeIsDark"] = IsDark;
        foreach (Window window in Application.Current.Windows) ApplyWindowChrome(window);
    }
    public static void ApplyWindowChrome(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        int dark = IsDark ? 1 : 0;
        DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
    }
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
