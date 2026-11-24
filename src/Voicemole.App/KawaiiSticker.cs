using System.Windows;
using System.Windows.Media;

namespace Voicemole.App;

// Original pixel companions, drawn locally. Decorative and never intercept input.
public sealed class KawaiiSticker : FrameworkElement
{
    public static readonly DependencyProperty AnimalProperty = DependencyProperty.Register(nameof(Animal), typeof(string), typeof(KawaiiSticker), new FrameworkPropertyMetadata("Cat", FrameworkPropertyMetadataOptions.AffectsRender));
    public string Animal { get => (string)GetValue(AnimalProperty); set => SetValue(AnimalProperty, value); }
    public KawaiiSticker() { IsHitTestVisible = false; }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        string[] sprite = Animal == "Bunny" ?
        ["   oo     oo   ","  oww o  oww o ","  owpo   opwo  ","  owpo   opwo  ","  owwwo owwwo  ","   owwwwwwwo   ","  owwwwwwwwwo  "," owwddwwwddwwo "," owwddwwwddwwo "," owpwwpnwwpwwo ","  owwwnnnwwwo  ","   osssssso    ","  osststtsso   ","  osssssssso   ","   oo   oo     "] :
        [" oo         oo "," opoo     oopo "," opwwoooowwpo "," owwwwwwwwwwo ","owwddwwwddwwwo","owwddwwwddwwwo","owpw wnw wpwwo"," owwwnnnwwwwo ","  ooossssooo  ","   oststso    ","  osssssss o  "," ossssssssowo ","  osssssssooo ","   ooo ooo    "];
        double unit = Math.Min(ActualWidth / 15, ActualHeight / 15);
        var palette = new Dictionary<char,string> { ['o']="#4D2868", ['w']="#FFF1FB", ['p']="#FF81C6", ['d']="#302043", ['n']="#D743A1", ['s']="#A285EC", ['t']="#72F0E2" };
        dc.PushTransform(new TranslateTransform((ActualWidth-unit*15)/2,(ActualHeight-unit*15)/2));
        for (int y=0;y<sprite.Length;y++) for (int x=0;x<sprite[y].Length;x++)
            if (palette.TryGetValue(sprite[y][x],out var color)) dc.DrawRectangle(new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),null,new Rect(x*unit,y*unit,unit,unit));
        dc.Pop();
    }
}
