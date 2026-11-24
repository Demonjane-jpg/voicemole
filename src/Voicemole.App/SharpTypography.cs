using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Voicemole.App;

// Lay out glyphs at their final size instead of stretching a small font through the skin Viewbox.
// The inverse layout transform cancels only the enclosing skin scale; art and hit targets retain it.
public static class SharpTypography
{
    public static readonly DependencyProperty EnabledProperty=DependencyProperty.RegisterAttached("Enabled",typeof(bool),typeof(SharpTypography),new PropertyMetadata(false,EnabledChanged));
    public static void SetEnabled(DependencyObject element,bool value)=>element.SetValue(EnabledProperty,value);
    public static bool GetEnabled(DependencyObject element)=>(bool)element.GetValue(EnabledProperty);
    private static readonly ConditionalWeakTable<FrameworkElement,State> States=new();
    private static void EnabledChanged(DependencyObject d,DependencyPropertyChangedEventArgs e)
    {
        if(d is not FrameworkElement element)return;
        if((bool)e.NewValue){element.Loaded+=Loaded;element.Unloaded+=Unloaded;if(element.IsLoaded)Attach(element);}
        else{element.Loaded-=Loaded;element.Unloaded-=Unloaded;Detach(element);}
    }
    private static void Loaded(object sender,RoutedEventArgs e)=>Attach((FrameworkElement)sender);
    private static void Unloaded(object sender,RoutedEventArgs e)=>Detach((FrameworkElement)sender);
    private static void Attach(FrameworkElement element){if(!States.TryGetValue(element,out _))States.Add(element,new State(element));}
    private static void Detach(FrameworkElement element){if(States.TryGetValue(element,out var state)){state.Dispose();States.Remove(element);}}
    private sealed class State : IDisposable
    {
        private readonly FrameworkElement element,target;
        private readonly DependencyProperty fontProperty;
        private readonly DependencyPropertyDescriptor descriptor;
        private readonly Transform originalTransform;
        private readonly Thickness originalPadding;
        private readonly double originalLineHeight;
        private double baseFont,lastScale=double.NaN,lastFont=double.NaN;
        private bool applying;
        public State(FrameworkElement element)
        {
            this.element=element;
            fontProperty=element is TextBlock?TextBlock.FontSizeProperty:Control.FontSizeProperty;
            baseFont=(double)element.GetValue(fontProperty);
            if(element is TextBox box){box.ApplyTemplate();target=box.Template.FindName("PART_ContentHost",box) as FrameworkElement??box;}else target=element;
            originalTransform=target.LayoutTransform;
            originalPadding=target is ScrollViewer scroll?scroll.Padding:new Thickness();
            originalLineHeight=element is TextBlock text?text.LineHeight:double.NaN;
            descriptor=DependencyPropertyDescriptor.FromProperty(fontProperty,element.GetType());
            descriptor.AddValueChanged(element,FontChanged);element.LayoutUpdated+=LayoutUpdated;Apply();
        }
        private void FontChanged(object? sender,EventArgs e){if(applying)return;baseFont=(double)element.GetValue(fontProperty);lastScale=double.NaN;Apply();}
        private void LayoutUpdated(object? sender,EventArgs e)=>Apply();
        private double SkinScale()
        {
            DependencyObject? parent=element;
            while(parent!=null)
            {
                if(parent is Canvas{Name:"DesignCanvas"} canvas)
                {
                    DependencyObject? ancestor=VisualTreeHelper.GetParent(canvas);
                    while(ancestor!=null)
                    {
                        if(ancestor is FrameworkElement{Name:"RootLayout"} root)
                        {
                            var transform=canvas.TransformToAncestor(root);var a=transform.Transform(new Point());var b=transform.Transform(new Point(1,0));
                            return Math.Clamp((b-a).Length,.25,4);
                        }
                        ancestor=VisualTreeHelper.GetParent(ancestor);
                    }
                }
                parent=VisualTreeHelper.GetParent(parent);
            }
            return 1;
        }
        private void Apply()
        {
            double scale=SkinScale();double font=Math.Max(element is TextBox?11:10,baseFont*scale);
            if(Math.Abs(lastScale-scale)<.0001&&Math.Abs(lastFont-font)<.0001)return;
            lastScale=scale;lastFont=font;applying=true;
            try
            {
                element.SetCurrentValue(fontProperty,font);
                target.LayoutTransform=Math.Abs(scale-1)<.0001?originalTransform:new ScaleTransform(1/scale,1/scale);
                if(element is TextBlock text&&double.IsFinite(originalLineHeight))text.SetCurrentValue(TextBlock.LineHeightProperty,originalLineHeight*scale);
                if(target is ScrollViewer scroll)scroll.Padding=new Thickness(originalPadding.Left*scale,originalPadding.Top*scale,originalPadding.Right*scale,originalPadding.Bottom*scale);
            }
            finally{applying=false;}
        }
        public void Dispose()
        {
            element.LayoutUpdated-=LayoutUpdated;descriptor.RemoveValueChanged(element,FontChanged);applying=true;
            element.SetCurrentValue(fontProperty,baseFont);target.LayoutTransform=originalTransform;
            if(element is TextBlock text&&double.IsFinite(originalLineHeight))text.SetCurrentValue(TextBlock.LineHeightProperty,originalLineHeight);
            if(target is ScrollViewer scroll)scroll.Padding=originalPadding;
        }
    }
}
