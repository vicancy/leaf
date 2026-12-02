namespace Leaf.Core;

public static class TitleBarRegions
{
    public readonly record struct Bounds(double X,double Y,double Width,double Height);
    public readonly record struct Pixels(int X,int Y,int Width,int Height);

    // Non-client input uses physical pixels; XAML layout uses device-independent pixels.
    // Clip to the title row so overflow menus cannot reserve invisible caption hit regions.
    public static Pixels? InteractiveRegion(Bounds control,Bounds titleBar,double scale)
    {
        double left=Math.Max(control.X,titleBar.X),top=Math.Max(control.Y,titleBar.Y);
        double right=Math.Min(control.X+control.Width,titleBar.X+titleBar.Width);
        double bottom=Math.Min(control.Y+control.Height,titleBar.Y+titleBar.Height);
        if(right<=left||bottom<=top)return null;
        int x=(int)Math.Floor(left*scale),y=(int)Math.Floor(top*scale);
        return new(x,y,(int)Math.Ceiling(right*scale)-x,(int)Math.Ceiling(bottom*scale)-y);
    }
}
