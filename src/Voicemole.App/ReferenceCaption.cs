using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Voicemole.App;

// Real glyphs stay independent of the raster chrome skin and rerender at display DPI.
public sealed class ReferenceCaption : Border
{
    private readonly TextBlock text=new(){FontFamily=new FontFamily("Segoe UI"),Margin=new Thickness(0),VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis};
    public static readonly DependencyProperty LabelProperty=DependencyProperty.Register(nameof(Label),typeof(string),typeof(ReferenceCaption),new PropertyMetadata(null,Changed));
    public static readonly DependencyProperty RegionProperty=DependencyProperty.Register(nameof(Region),typeof(string),typeof(ReferenceCaption),new PropertyMetadata(null,Changed));
    public static readonly DependencyProperty CaptionSizeProperty=DependencyProperty.Register(nameof(CaptionSize),typeof(double),typeof(ReferenceCaption),new PropertyMetadata(13d,Changed));
    public string? Label {get=>(string?)GetValue(LabelProperty);set=>SetValue(LabelProperty,value);}
    public string? Region {get=>(string?)GetValue(RegionProperty);set=>SetValue(RegionProperty,value);}
    public double CaptionSize {get=>(double)GetValue(CaptionSizeProperty);set=>SetValue(CaptionSizeProperty,value);}
    public ReferenceCaption()
    {
        IsHitTestVisible=false;UseLayoutRounding=true;SnapsToDevicePixels=true;HorizontalAlignment=HorizontalAlignment.Left;VerticalAlignment=VerticalAlignment.Top;
        TextOptions.SetTextFormattingMode(text,TextFormattingMode.Display);TextOptions.SetTextRenderingMode(text,TextRenderingMode.Auto);
        text.SetResourceReference(TextBlock.ForegroundProperty,"InkBrush");Child=text;
    }
    private static void Changed(DependencyObject d,DependencyPropertyChangedEventArgs e)=>((ReferenceCaption)d).Update();
    private void Update()
    {
        text.Text=Label??"";text.FontSize=CaptionSize;text.TextAlignment=text.Text.Contains('\n')?TextAlignment.Center:TextAlignment.Left;
        if(Region is not { } region)return;
        var p=region.Split(',').Select(n=>double.Parse(n,CultureInfo.InvariantCulture)).ToArray();
        if(p.Length!=4)return;
        Margin=new Thickness(p[0],p[1],0,0);Width=p[2];Height=p[3];
    }
    internal TextBlock NativeText=>text;
}
