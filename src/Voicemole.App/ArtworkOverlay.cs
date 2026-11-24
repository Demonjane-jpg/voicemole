using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace Voicemole.App;

// Positions native, unscaled controls over a continuous original artwork region.
// Only the title/voice header uses this; the working pages remain normal fluid layout.
public sealed class ArtworkOverlay : Panel
{
    public Rect SourceRegion { get; set; } = new(0,0,1672,112);
    private Rect Target(UIElement child,Size size)
    {
        var p=ReferenceSkin.GetRegion(child).Split(',').Select(v=>double.Parse(v,CultureInfo.InvariantCulture)).ToArray();
        return new Rect((p[0]-SourceRegion.X)*size.Width/SourceRegion.Width,(p[1]-SourceRegion.Y)*size.Height/SourceRegion.Height,p[2]*size.Width/SourceRegion.Width,p[3]*size.Height/SourceRegion.Height);
    }
    protected override Size MeasureOverride(Size availableSize)
    {
        var size=new Size(double.IsFinite(availableSize.Width)?availableSize.Width:SourceRegion.Width,double.IsFinite(availableSize.Height)?availableSize.Height:SourceRegion.Height);
        foreach(UIElement child in InternalChildren)child.Measure(Target(child,size).Size);
        return size;
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach(UIElement child in InternalChildren)child.Arrange(Target(child,finalSize));
        return finalSize;
    }
}
