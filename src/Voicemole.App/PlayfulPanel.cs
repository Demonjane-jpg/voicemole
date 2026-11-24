using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Voicemole.App;

// Native panel silhouettes; child controls remain normal, accessible WPF controls.
public sealed class PlayfulPanel : ContentControl
{
    public static readonly DependencyProperty ShapeProperty = DependencyProperty.Register(nameof(Shape), typeof(string), typeof(PlayfulPanel), new FrameworkPropertyMetadata("Blob", FrameworkPropertyMetadataOptions.AffectsRender));
    public string Shape { get => (string)GetValue(ShapeProperty); set => SetValue(ShapeProperty, value); }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth < 1 || ActualHeight < 1) return;
        string path = Shape switch
        {
            "Heart" => "M .5,.18 C .24,-.10 .025,.06 .025,.36 C .025,.65 .3,.8 .5,.97 C .7,.8 .975,.65 .975,.36 C .975,.06 .76,-.1 .5,.18 Z",
            "Star" => "M .5,.01 L .625,.31 L .98,.36 L .72,.59 L .79,.96 L .5,.77 L .21,.96 L .28,.59 L .02,.36 L .375,.31 Z",
            "Ticket" => "M .04,.02 L .9,.02 L .99,.18 L .99,.87 Q .99,.98 .9,.98 L .08,.98 Q .01,.98 .01,.83 L .01,.18 Q .01,.02 .04,.02 Z",
            _ => "M .10,.02 C .28,-.025 .34,.045 .52,.02 C .73,-.025 .95,.025 .98,.2 C 1.01,.4 .965,.55 .99,.74 C 1.02,.95 .89,1.01 .7,.98 C .52,.95 .36,1.02 .15,.98 C -.01,.95 -.02,.72 .02,.52 C .055,.35 -.025,.12 .10,.02 Z"
        };
        var geometry = Geometry.Parse(path).Clone();
        geometry.Transform = new ScaleTransform(ActualWidth - 4, ActualHeight - 4);
        dc.PushTransform(new TranslateTransform(2,2));
        dc.DrawGeometry(Background, new Pen(BorderBrush, 2), geometry);
        dc.Pop();
    }
}
