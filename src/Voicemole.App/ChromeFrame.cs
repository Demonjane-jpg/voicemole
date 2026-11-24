using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Voicemole.App;

// Nine-slice rendering keeps the sculpted chrome corners intact at any panel size.
public sealed class ChromeFrame : FrameworkElement
{
    private static readonly BitmapSource[,] Pieces = CreatePieces();
    public static readonly DependencyProperty FrameWidthProperty = DependencyProperty.Register(nameof(FrameWidth), typeof(double), typeof(ChromeFrame), new FrameworkPropertyMetadata(30d, FrameworkPropertyMetadataOptions.AffectsRender));
    public double FrameWidth { get => (double)GetValue(FrameWidthProperty); set => SetValue(FrameWidthProperty, value); }
    public ChromeFrame() { IsHitTestVisible = false; SnapsToDevicePixels = true; RenderOptions.SetBitmapScalingMode(this,BitmapScalingMode.HighQuality); }
    private static BitmapSource[,] CreatePieces()
    {
        var bitmap = new BitmapImage(new Uri("pack://application:,,,/Assets/chrome-bezel-v2.png")); bitmap.Freeze();
        int top = (int)(bitmap.PixelHeight * .09), bottom = (int)(bitmap.PixelHeight * .90);
        int cutX = (int)(bitmap.PixelWidth * .25), cutY = (int)((bottom - top) * .28);
        int[] x = [0, cutX, bitmap.PixelWidth-cutX, bitmap.PixelWidth];
        int[] y = [top, top+cutY, bottom-cutY, bottom];
        var result = new BitmapSource[3,3];
        for(int row=0;row<3;row++) for(int col=0;col<3;col++)
        { var part = new CroppedBitmap(bitmap,new Int32Rect(x[col],y[row],x[col+1]-x[col],y[row+1]-y[row])); part.Freeze(); result[row,col]=part; }
        return result;
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if(ActualWidth>28 && ActualHeight>28)
        {
            var chrome = new LinearGradientBrush { StartPoint=new Point(0,0),EndPoint=new Point(.4,1) };
            foreach(var (offset,color) in new[] {(0d,"#44244F"),(.14,"#F6F0FF"),(.28,"#8153A7"),(.42,"#FFFFFF"),(.5,"#25102F"),(.64,"#C0A0EA"),(.84,"#FFFFFF"),(1d,"#56316D")}) chrome.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(color),offset));
            chrome.Freeze();
            dc.DrawRoundedRectangle(null,new Pen(chrome,6),new Rect(9,9,ActualWidth-18,ActualHeight-18),22,22);
            dc.DrawRoundedRectangle(null,new Pen(new SolidColorBrush(Color.FromArgb(190,185,131,255)),1),new Rect(13,13,ActualWidth-26,ActualHeight-26),18,18);
        }
        double cut = Math.Min(FrameWidth, Math.Min(ActualWidth, ActualHeight) / 2);
        double[] x = [0,cut,ActualWidth-cut,ActualWidth], y = [0,cut,ActualHeight-cut,ActualHeight];
        for(int row=0;row<3;row++) for(int col=0;col<3;col++)
            if(row!=1 || col!=1) dc.DrawImage(Pieces[row,col],new Rect(x[col],y[row],Math.Max(0,x[col+1]-x[col]),Math.Max(0,y[row+1]-y[row])));
    }
}
