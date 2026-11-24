using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Input;
using NAudio.Wave;

namespace Voicemole.App;

public sealed class PreviewWaveform : FrameworkElement
{
    private float[] peaks = [];
    private int generation;
    public double DurationSeconds { get; private set; }
    public static readonly DependencyProperty PositionProperty = DependencyProperty.Register(nameof(Position),typeof(double),typeof(PreviewWaveform),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    public double Position { get => (double)GetValue(PositionProperty); set => SetValue(PositionProperty,value); }
    public event Action<double>? SeekRequested;
    public PreviewWaveform() { Focusable=true;IsHitTestVisible=true;Cursor=Cursors.Hand;AutomationProperties.SetName(this,"Audio waveform and seek control"); }
    private void Seek(Point point)
    {
        if(DurationSeconds<=0||ActualWidth<=0)return;
        double position=Math.Clamp(point.X/ActualWidth,0,1);Position=position;SeekRequested?.Invoke(position*DurationSeconds);
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    { Focus();CaptureMouse();Seek(e.GetPosition(this));e.Handled=true; }
    protected override void OnMouseMove(MouseEventArgs e)
    { if(e.LeftButton==MouseButtonState.Pressed&&IsMouseCaptured)Seek(e.GetPosition(this)); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    { if(IsMouseCaptured)ReleaseMouseCapture();e.Handled=true; }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if(DurationSeconds<=0){base.OnKeyDown(e);return;}
        double delta=e.Key switch { Key.Left=>-5,Key.Right=>5,Key.PageDown=>-15,Key.PageUp=>15,_=>0 };
        if(delta!=0){double seconds=Math.Clamp(Position*DurationSeconds+delta,0,DurationSeconds);Position=seconds/DurationSeconds;SeekRequested?.Invoke(seconds);e.Handled=true;return;}
        base.OnKeyDown(e);
    }
    public async Task LoadAsync(string path)
    {
        int version = ++generation;
        var result = await Task.Run(() =>
        {
            using var reader = new AudioFileReader(path);
            long total = reader.Length / sizeof(float);
            var values = new float[256]; var buffer = new float[8192];
            for(int index=0;index<values.Length;index++)
            {
                long remaining = (index+1)*total/values.Length-index*total/values.Length;
                while(remaining>0)
                {
                    int count = reader.Read(buffer,0,(int)Math.Min(remaining,buffer.Length)); if(count==0)break;
                    for(int n=0;n<count;n++) if(float.IsFinite(buffer[n])) values[index]=Math.Max(values[index],Math.Abs(buffer[n]));
                    remaining-=count;
                }
            }
            return (values, reader.TotalTime.TotalSeconds);
        });
        if(version!=generation)return;
        peaks=result.values; DurationSeconds=result.TotalSeconds; Position=0; InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if(ActualWidth<1 || ActualHeight<1)return;
        var accent = (Brush)FindResource("AccentBrush"); var quiet=(Brush)FindResource("LineBrush");
        double center=ActualHeight/2;
        dc.DrawLine(new Pen(quiet,1),new Point(0,center),new Point(ActualWidth,center));
        if(peaks.Length==0)return;
        float maximum=Math.Max(.001f,peaks.Max());
        double step=ActualWidth/peaks.Length;
        for(int n=0;n<peaks.Length;n++)
        {
            double height=Math.Max(1,peaks[n]/maximum*(center-3));
            dc.DrawLine(new Pen(n/(double)peaks.Length<=Position?accent:quiet,Math.Max(1,step*.5)),new Point(n*step,center-height),new Point(n*step,center+height));
        }
        double cursor=Math.Clamp(Position,0,1)*ActualWidth;dc.DrawLine(new Pen(accent,1.5),new Point(cursor,1),new Point(cursor,ActualHeight-1));
    }
}
