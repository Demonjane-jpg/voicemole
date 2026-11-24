using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Voicemole.App;

// Resize the original skin's chrome in nine pieces. Artwork never sizes or hit-tests controls.
public sealed class ReferenceFrame : FrameworkElement
{
    public static readonly DependencyProperty SourceProperty=DependencyProperty.Register(nameof(Source),typeof(BitmapSource),typeof(ReferenceFrame),new FrameworkPropertyMetadata(null,FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty RegionProperty=DependencyProperty.Register(nameof(Region),typeof(string),typeof(ReferenceFrame),new FrameworkPropertyMetadata("310,474,1324,350",FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty InsetsProperty=DependencyProperty.Register(nameof(Insets),typeof(Thickness),typeof(ReferenceFrame),new FrameworkPropertyMetadata(new Thickness(22),FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MaterialRegionProperty=DependencyProperty.Register(nameof(MaterialRegion),typeof(string),typeof(ReferenceFrame),new FrameworkPropertyMetadata(null,FrameworkPropertyMetadataOptions.AffectsRender));
    public BitmapSource? Source { get=>(BitmapSource?)GetValue(SourceProperty);set=>SetValue(SourceProperty,value); }
    public string Region { get=>(string)GetValue(RegionProperty);set=>SetValue(RegionProperty,value); }
    public Thickness Insets { get=>(Thickness)GetValue(InsetsProperty);set=>SetValue(InsetsProperty,value); }
    public string? MaterialRegion { get=>(string?)GetValue(MaterialRegionProperty);set=>SetValue(MaterialRegionProperty,value); }
    private BitmapSource? cachedSource;
    private string? cachedKey;
    private BitmapSource?[,]? pieces;
    private BitmapSource? material;
    public ReferenceFrame() { IsHitTestVisible=false;SnapsToDevicePixels=true;RenderOptions.SetBitmapScalingMode(this,BitmapScalingMode.HighQuality); }
    private static Int32Rect Rectangle(string value)
    {
        int[] p=value.Split(',').Select(v=>int.Parse(v,CultureInfo.InvariantCulture)).ToArray();
        if(p.Length!=4)throw new ArgumentException("A skin region needs x,y,width,height.");return new Int32Rect(p[0],p[1],p[2],p[3]);
    }
    protected override void OnRender(DrawingContext dc)
    {
        if(Source is not {} source||ActualWidth<=0||ActualHeight<=0)return;
        string key=$"{Region}|{Insets}|{MaterialRegion}";
        if(cachedSource!=source||cachedKey!=key)
        {
            var region=Rectangle(Region);int l=(int)Insets.Left,t=(int)Insets.Top,r=(int)Insets.Right,b=(int)Insets.Bottom;
            int[] xs=[region.X,region.X+l,region.X+region.Width-r,region.X+region.Width];
            int[] ys=[region.Y,region.Y+t,region.Y+region.Height-b,region.Y+region.Height];
            pieces=new BitmapSource?[3,3];
            for(int row=0;row<3;row++)for(int col=0;col<3;col++)
                if(row!=1||col!=1) { var crop=new CroppedBitmap(source,new Int32Rect(xs[col],ys[row],xs[col+1]-xs[col],ys[row+1]-ys[row]));crop.Freeze();pieces[row,col]=crop; }
            material=MaterialRegion is string sample?new CroppedBitmap(source,Rectangle(sample)):null;material?.Freeze();
            cachedSource=source;cachedKey=key;
        }
        double left=Math.Min(Insets.Left,ActualWidth/2),right=Math.Min(Insets.Right,ActualWidth/2),top=Math.Min(Insets.Top,ActualHeight/2),bottom=Math.Min(Insets.Bottom,ActualHeight/2);
        double[] x=[0,left,ActualWidth-right,ActualWidth],y=[0,top,ActualHeight-bottom,ActualHeight];
        if(material!=null)dc.DrawImage(material,new Rect(left,top,Math.Max(0,ActualWidth-left-right),Math.Max(0,ActualHeight-top-bottom)));
        for(int row=0;row<3;row++)for(int col=0;col<3;col++)
            if(pieces![row,col] is {} piece)dc.DrawImage(piece,new Rect(x[col],y[row],Math.Max(0,x[col+1]-x[col]),Math.Max(0,y[row+1]-y[row])));
    }
}
