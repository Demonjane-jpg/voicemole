using System.Windows;
using System.Windows.Media;

namespace Voicemole.App;

// A decorative wireframe and sigil, never a simulated audio meter.
public sealed class OrbitArtwork : FrameworkElement
{
    public OrbitArtwork() => IsHitTestVisible = false;
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth, h = ActualHeight;
        if (w < 1 || h < 1) return;
        var pink = new SolidColorBrush(Color.FromArgb(95, 176, 139, 250));
        var blue = new SolidColorBrush(Color.FromArgb(80, 151, 234, 250));
        var pen = new Pen(pink, .8);
        var center = new Point(w * .57, h * .51);
        double r = Math.Min(w * .36, h * .46);
        dc.DrawEllipse(null, pen, center, r, r);
        dc.DrawEllipse(null, pen, center, r * .56, r);
        dc.DrawEllipse(null, pen, center, r * .2, r);
        dc.DrawEllipse(null, pen, center, r, r * .42);
        dc.DrawEllipse(null, pen, center, r, r * .75);
        dc.DrawLine(pen, new Point(center.X - r, center.Y), new Point(center.X + r, center.Y));
        dc.PushTransform(new RotateTransform(-22, center.X, center.Y));
        dc.DrawEllipse(null, new Pen(blue, 1.4), center, r * 1.28, r * .28);
        dc.Pop();
        // Small circuit routes stop outside the sculpture's focal area.
        var circuit = new Pen(pink, 1);
        foreach (double y in new[] { .1, .88 })
        {
            var route = new StreamGeometry();
            using (var context = route.Open())
            {
                context.BeginFigure(new Point(w * .03, h * y), false, false);
                context.LineTo(new Point(w * .16, h * y), true, false);
                context.LineTo(new Point(w * .24, h * (y + (y < .5 ? .12 : -.12))), true, false);
                context.LineTo(new Point(w * .36, h * (y + (y < .5 ? .12 : -.12))), true, false);
            }
            dc.DrawGeometry(null, circuit, route);
            dc.DrawEllipse(blue, null, new Point(w * .03, h * y), 2, 2);
        }
        foreach (var (x, y, size) in new[] { (.12, .28, 11.0), (.86, .20, 15.0), (.88, .80, 8.0), (.20, .76, 6.0) })
        {
            var star = Geometry.Parse("M 0,-1 Q .12,-.12 1,0 Q .12,.12 0,1 Q -.12,.12 -1,0 Q -.12,-.12 0,-1 Z").Clone();
            star.Transform = new MatrixTransform(size, 0, 0, size, w * x, h * y);
            dc.DrawGeometry(blue, null, star);
        }
    }
}
