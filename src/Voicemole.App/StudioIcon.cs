using System.Windows;
using System.Windows.Media;
namespace Voicemole.App;
public sealed class StudioIcon : FrameworkElement
{
    public static readonly DependencyProperty KindProperty=DependencyProperty.Register(nameof(Kind),typeof(string),typeof(StudioIcon),new FrameworkPropertyMetadata("Star",FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty BrushProperty=DependencyProperty.Register(nameof(Brush),typeof(Brush),typeof(StudioIcon),new FrameworkPropertyMetadata(null,FrameworkPropertyMetadataOptions.AffectsRender));
    public string Kind { get=>(string)GetValue(KindProperty);set=>SetValue(KindProperty,value); }
    public Brush? Brush { get=>(Brush?)GetValue(BrushProperty);set=>SetValue(BrushProperty,value); }
    public StudioIcon(){Width=25;Height=25;IsHitTestVisible=false;}
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);dc.PushTransform(new ScaleTransform(ActualWidth/24,ActualHeight/24));
        var brush=Brush??(Brush)FindResource("InkBrush");var pen=new Pen(brush,1.8){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round};
        switch(Kind)
        {
            case "Home":dc.DrawGeometry(null,pen,Geometry.Parse("M 3,11 L 12,3 L 21,11 L 21,21 L 15,21 L 15,14 L 9,14 L 9,21 L 3,21 Z"));break;
            case "Gallery":dc.DrawRoundedRectangle(null,pen,new Rect(3,4,18,16),2,2);dc.DrawEllipse(null,pen,new Point(8,9),1.5,1.5);dc.DrawGeometry(null,pen,Geometry.Parse("M 4,18 L 10,12 L 14,16 L 17,13 L 20,17"));break;
            case "Training":foreach(var (x,y1,y2) in new[]{(4d,9d,15d),(8d,4d,20d),(12d,7d,17d),(16d,2d,22d),(20d,9d,15d)})dc.DrawLine(pen,new Point(x,y1),new Point(x,y2));break;
            case "Research":dc.DrawEllipse(null,pen,new Point(10,10),7,7);dc.DrawLine(pen,new Point(15,15),new Point(22,22));break;
            case "Settings":dc.DrawEllipse(null,pen,new Point(12,12),7,7);dc.DrawEllipse(null,pen,new Point(12,12),2.8,2.8);for(int n=0;n<8;n++){double a=n*Math.PI/4;dc.DrawLine(new Pen(brush,2.5),new Point(12+7*Math.Cos(a),12+7*Math.Sin(a)),new Point(12+10*Math.Cos(a),12+10*Math.Sin(a)));}break;
            default:dc.DrawGeometry(brush,null,Geometry.Parse("M 12,1 Q 13,10 23,12 Q 13,14 12,23 Q 10,14 1,12 Q 10,10 12,1 Z"));break;
        }
        dc.Pop();
    }
}
