using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Voicemole.App;

// Native bitmap viewports retain the supplied chrome/art without changing the source PNGs.
// Editable interiors are cleared from an empty material sample, then real WPF content is drawn above.
public sealed class ReferenceSurface : FrameworkElement
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(BitmapSource), typeof(ReferenceSurface), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty RegionProperty = DependencyProperty.Register(nameof(Region), typeof(string), typeof(ReferenceSurface), new FrameworkPropertyMetadata("0,0,1672,941", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ClearInteriorProperty = DependencyProperty.Register(nameof(ClearInterior), typeof(bool), typeof(ReferenceSurface), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MaterialRegionProperty = DependencyProperty.Register(nameof(MaterialRegion), typeof(string), typeof(ReferenceSurface), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty TextRegionProperty = DependencyProperty.Register(nameof(TextRegion), typeof(string), typeof(ReferenceSurface), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty TextSampleProperty = DependencyProperty.Register(nameof(TextSample), typeof(double), typeof(ReferenceSurface), new FrameworkPropertyMetadata(-1d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ClearLabelsProperty = DependencyProperty.Register(nameof(ClearLabels), typeof(bool), typeof(ReferenceSurface), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public BitmapSource? Source { get => (BitmapSource?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public string Region { get => (string)GetValue(RegionProperty); set => SetValue(RegionProperty, value); }
    public bool ClearInterior { get => (bool)GetValue(ClearInteriorProperty); set => SetValue(ClearInteriorProperty, value); }
    public string? MaterialRegion { get => (string?)GetValue(MaterialRegionProperty); set => SetValue(MaterialRegionProperty, value); }
    public string? TextRegion { get => (string?)GetValue(TextRegionProperty); set => SetValue(TextRegionProperty,value); }
    public double TextSample { get => (double)GetValue(TextSampleProperty); set => SetValue(TextSampleProperty,value); }
    public bool ClearLabels { get => (bool)GetValue(ClearLabelsProperty); set => SetValue(ClearLabelsProperty,value); }
    internal static readonly Int32Rect[] LabelRegions = [new(982,44,151,18),new(1208,40,138,21),new(344,175,259,19),new(341,198,498,50),new(344,255,515,21),new(344,278,515,20),new(1464,176,144,98),new(340,334,138,17),new(813,366,148,23),new(340,493,132,19),new(603,569,311,19),new(603,685,262,19),new(83,760,153,37),new(131,848,124,35)];
    public ReferenceSurface() { IsHitTestVisible = false; RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality); }
    protected override void OnRender(DrawingContext dc)
    {
        // Text-free artwork supplies the real texture: captions never need painted backings.
        if (Source is not { } source || ActualWidth <= 0 || ActualHeight <= 0) return;
        var p = Region.Split(',').Select(n => int.Parse(n, CultureInfo.InvariantCulture)).ToArray();
        if (p.Length != 4 || p[0] < 0 || p[1] < 0 || p[2] <= 0 || p[3] <= 0 || p[0]+p[2] > source.PixelWidth || p[1]+p[3] > source.PixelHeight) return;
        var patch = new CroppedBitmap(source, new Int32Rect(p[0],p[1],p[2],p[3])); patch.Freeze();
        dc.DrawImage(patch, new Rect(0,0,ActualWidth,ActualHeight));
    }
}

public static class ReferenceSkin
{
    public static readonly DependencyProperty RegionProperty = DependencyProperty.RegisterAttached("Region",typeof(string),typeof(ReferenceSkin),new PropertyMetadata("0,0,1,1"));
    public static void SetRegion(DependencyObject element,string value) => element.SetValue(RegionProperty,value);
    public static string GetRegion(DependencyObject element) => (string)element.GetValue(RegionProperty);
    public static readonly DependencyProperty CaptionProperty=DependencyProperty.RegisterAttached("Caption",typeof(string),typeof(ReferenceSkin),new PropertyMetadata(null));
    public static void SetCaption(DependencyObject e,string value)=>e.SetValue(CaptionProperty,value);
    public static string? GetCaption(DependencyObject e)=>(string?)e.GetValue(CaptionProperty);
    public static readonly DependencyProperty TextRegionProperty=DependencyProperty.RegisterAttached("TextRegion",typeof(string),typeof(ReferenceSkin),new PropertyMetadata(null));
    public static void SetTextRegion(DependencyObject e,string value)=>e.SetValue(TextRegionProperty,value);
    public static string? GetTextRegion(DependencyObject e)=>(string?)e.GetValue(TextRegionProperty);
    public static readonly DependencyProperty TextSampleProperty=DependencyProperty.RegisterAttached("TextSample",typeof(double),typeof(ReferenceSkin),new PropertyMetadata(-1d));
    public static void SetTextSample(DependencyObject e,double value)=>e.SetValue(TextSampleProperty,value);
    public static double GetTextSample(DependencyObject e)=>(double)e.GetValue(TextSampleProperty);
    public static readonly DependencyProperty CaptionSizeProperty=DependencyProperty.RegisterAttached("CaptionSize",typeof(double),typeof(ReferenceSkin),new PropertyMetadata(13d));
    public static void SetCaptionSize(DependencyObject e,double value)=>e.SetValue(CaptionSizeProperty,value);
    public static double GetCaptionSize(DependencyObject e)=>(double)e.GetValue(CaptionSizeProperty);
}
