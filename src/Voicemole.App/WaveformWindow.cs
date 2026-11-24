using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using NAudio.Wave;

namespace Voicemole.App;

public sealed class WaveformWindow : Window
{
    public WaveformWindow(string path)
    {
        Title = "Inspect waveform · " + System.IO.Path.GetFileName(path); Width = 1000; Height = 420;
        SetResourceReference(BackgroundProperty, "BackdropBrush"); SetResourceReference(ForegroundProperty, "InkBrush");
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowChrome(this);
        using var reader = new AudioFileReader(path);
        var panel = new DockPanel { Margin = new Thickness(20) };
        var label = new TextBlock { Text = $"{reader.TotalTime.TotalSeconds:F2} seconds · {reader.WaveFormat.SampleRate:N0} Hz · inspect quiet endings and breaths against the original" };
        DockPanel.SetDock(label, Dock.Top); panel.Children.Add(label);
        var canvas = new Canvas { Height = 260, Width = 940 }; canvas.SetResourceReference(Panel.BackgroundProperty, "InputBrush");
        var line = new Line { X1 = 0, X2 = 940, Y1 = 130, Y2 = 130 }; line.SetResourceReference(Shape.StrokeProperty, "LineBrush"); canvas.Children.Add(line);
        long total = reader.Length / sizeof(float);
        var samples = new float[8192];
        for (int x = 0; x < 940; x++)
        {
            long remaining = (x + 1) * total / 940 - x * total / 940;
            float maximum = 0;
            while (remaining > 0)
            {
                int count = reader.Read(samples, 0, (int)Math.Min(remaining, samples.Length));
                if (count == 0) break;
                for (int i = 0; i < count; i++) maximum = Math.Max(maximum, Math.Abs(samples[i]));
                remaining -= count;
            }
            double amplitude = Math.Min(1, maximum) * 120;
            var peakLine = new Line { X1 = x, X2 = x, Y1 = 130 - amplitude, Y2 = 130 + amplitude };
            peakLine.SetResourceReference(Shape.StrokeProperty, maximum >= .9999 ? "WarningBrush" : "AccentBrush"); canvas.Children.Add(peakLine);
        }
        panel.Children.Add(canvas); Content = panel;
    }
}
