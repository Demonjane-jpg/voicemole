using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Voicemole.App;

// Original scalable Y2K artwork: chrome, holographic discs, stars, and a pixel mascot.
public sealed class RetroArtwork : FrameworkElement
{
    public static readonly DependencyProperty IsDarkProperty = DependencyProperty.Register(nameof(IsDark), typeof(bool), typeof(RetroArtwork), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public bool IsDark { get => (bool)GetValue(IsDarkProperty); set => SetValue(IsDarkProperty, value); }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        dc.PushTransform(new ScaleTransform(ActualWidth / 1200, ActualHeight / 170));
        Color C(string color) => (Color)ColorConverter.ConvertFromString(color);
        Brush B(string color) => new SolidColorBrush(C(color));
        void Rect(double x, double y, double w, double h, string color) => dc.DrawRectangle(B(color), null, new Rect(x,y,w,h));
        LinearGradientBrush Gradient(params string[] colors)
        {
            var brush = new LinearGradientBrush { StartPoint = new Point(0,0), EndPoint = new Point(1,1) };
            for (int n=0;n<colors.Length;n++) brush.GradientStops.Add(new GradientStop(C(colors[n]), n/(double)(colors.Length-1)));
            return brush;
        }
        var chrome=Gradient("#FDF9FF","#71617F","#FDF7FF","#342438","#F7B9E0","#B2C6E7","#FFFFFF");
        string accent=IsDark?"#FC7AC6":"#9C679E";
        var gridPen = new Pen(B(IsDark?"#25F673C6":"#267866A4"),.6);
        dc.DrawRectangle(Gradient(IsDark?new[]{"#08060C","#1E1021","#08060D"}:new[]{"#BED0F5","#EDC9EE","#FBE0F1"}),null,new Rect(0,0,1200,170));
        for(int x=0;x<1200;x+=40)dc.DrawLine(gridPen,new Point(x,0),new Point(x,170));
        for(int y=10;y<170;y+=30)dc.DrawLine(gridPen,new Point(0,y),new Point(1200,y));
        if (!IsDark)
        {
            foreach(var cloud in new[]{new Point(16,35),new Point(340,26),new Point(790,32),new Point(1110,20)})
            { Rect(cloud.X,cloud.Y,58,8,"#CFFFFFFF");Rect(cloud.X+12,cloud.Y-7,30,8,"#CFFFFFFF");Rect(cloud.X+20,cloud.Y-13,14,7,"#CFFFFFFF"); }
        }
        for(int n=0;n<38;n++)
        {
            int x=n*34-12,h=17+(n*23)%33,y=170-h;
            Rect(x,y,28,h,IsDark?"#231326":"#B5A3D6");Rect(x+2,y+2,24,h-2,IsDark?"#120D1B":"#D5BFE8");
            if(n%3==0)Rect(x+12,y-11,2,11,IsDark?"#58304E":"#A78DC5");
            for(int r=0;r<h/10-1;r++)for(int c=0;c<3;c++)Rect(x+5+c*7,y+6+r*10,3,3,IsDark?"#8F406E":"#FFE3F3");
        }
        // Disc and a tilted orbital ring: the reflective bands are native gradients.
        dc.PushTransform(new RotateTransform(-23,158,87));
        dc.DrawEllipse(null,new Pen(chrome,2),new Point(158,87),110,31);
        dc.DrawEllipse(chrome,new Pen(B(IsDark?"#E997D2":"#FDF8FF"),1.2),new Point(158,87),65,48);
        dc.DrawEllipse(Gradient("#ECD4FF","#85CBF1","#FDC0E5","#C5ADF4","#C4F3E3","#F5B7DD"),new Pen(chrome,2),new Point(158,87),59,43);
        dc.DrawEllipse(null,new Pen(B("#8FFFFFFF"),.7),new Point(158,87),52,38);
        dc.DrawEllipse(chrome,null,new Point(158,87),18,13);
        dc.DrawEllipse(B(IsDark?"#150A1A":"#D1BDDD"),new Pen(B("#EEECFF"),1),new Point(158,87),10,7);
        dc.Pop();
        // Small polished heart charm.
        dc.PushTransform(new TranslateTransform(289,71));dc.PushTransform(new RotateTransform(-13));dc.PushTransform(new ScaleTransform(.68,.68));
        var heart=Geometry.Parse("M 0,22 C -22,-8 -60,10 -42,39 L 0,77 L 42,39 C 60,10 22,-8 0,22 Z");
        dc.DrawGeometry(null,new Pen(B(IsDark?"#943169":"#DDA6D2"),6),heart);
        dc.DrawGeometry(chrome,new Pen(B("#FBE7F8"),1.5),heart);
        dc.DrawGeometry(null,new Pen(B(IsDark?"#FF6AC2":"#9B68AC"),1),Geometry.Parse("M 0,28 C -20,2 -48,15 -32,35 L 0,65 L 32,35 C 48,15 20,2 0,28"));
        dc.Pop();dc.Pop();dc.Pop();
        // Wireframe globe and an orbital halo.
        var wire=new Pen(B(accent),.8);
        dc.DrawEllipse(null,new Pen(chrome,1.3),new Point(1033,76),72,57);
        dc.DrawEllipse(null,wire,new Point(1033,76),58,57);
        dc.DrawEllipse(null,wire,new Point(1033,76),21,57);dc.DrawEllipse(null,wire,new Point(1033,76),42,57);
        dc.DrawEllipse(null,wire,new Point(1033,76),58,16);dc.DrawEllipse(null,wire,new Point(1033,76),51,35);
        dc.DrawLine(wire,new Point(975,76),new Point(1091,76));
        void Star(double x,double y,double size)
        {
            dc.PushTransform(new TranslateTransform(x,y));dc.PushTransform(new ScaleTransform(size/20,size/20));
            var star=Geometry.Parse("M 0,-20 L 3,-3 L 20,0 L 3,3 L 0,20 L -3,3 L -20,0 L -3,-3 Z");
            dc.DrawGeometry(null,new Pen(B(IsDark?"#42FF72C7":"#42FFFFFF"),5),star);
            dc.DrawGeometry(chrome,new Pen(B(IsDark?"#FFB9E5":"#FFF9FF"),.7),star);
            dc.DrawLine(new Pen(B("#FFFFFF"),.6),new Point(-12,0),new Point(12,0));
            dc.DrawLine(new Pen(B("#FFFFFF"),.6),new Point(0,-12),new Point(0,12));dc.Pop();dc.Pop();
        }
        foreach(var star in new[]{new Point(68,28),new Point(235,40),new Point(322,26),new Point(899,40),new Point(1067,34),new Point(1147,65)})Star(star.X,star.Y,star.X==1067?22:12);
        // Tiny mascot keeps the original Voicemole identity alongside the chrome motifs.
        string[] mole={"    aaa    aaa    ","   abbba  abbba   ","   abbbaaaabbba   ","  accccccccccca  "," accccccccccccca "," accddcccccddcca ","acccddcccccddccca","acccccceeecccccca","acccffceeeccffcca"," accccgggggcccc a","  accchhhhhccca  ","   ahhhhhhhhha   ","  aihhhhhhhh ia  "," aiiihhhhhiiiii a"," aiiiiiiiiiiiiia ","  aiiiiiiiiiiia  ","   ajjaaaajja    "};
        var colors=new Dictionary<char,string>{{'a',IsDark?"#805175":"#71548B"},{'b',"#F4AECD"},{'c',IsDark?"#C1A3CC":"#D8B9DD"},{'d',"#554260"},{'e',"#DF87B5"},{'f',"#F6ADCA"},{'g',"#B97CAA"},{'h',"#FFF0F7"},{'i',IsDark?"#4F355F":"#BBA5E5"},{'j',"#F9D1E5"}};
        int origin=1120,pixel=4,top=94;
        for(int y=0;y<mole.Length;y++)for(int x=0;x<mole[y].Length;x++)if(colors.TryGetValue(mole[y][x],out var color))Rect(origin+x*pixel,top+y*pixel,pixel,pixel,color);
        Rect(origin-3,top+13,5,23,accent);Rect(origin+68,top+13,5,23,accent);Rect(origin+2,top,66,4,accent);
        var label=new FormattedText("LOCAL SIGNAL / EVERY DETAIL",CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface("Consolas"),8,B(IsDark?"#D8A9CD":"#755D90"),1);
        dc.DrawText(label,new Point(19,154));
        dc.DrawLine(new Pen(B(accent),1),new Point(0,169),new Point(1200,169));dc.Pop();
    }
}
