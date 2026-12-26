namespace BotPlus.RT;

internal static class SystemLabelLayout
{
    // Clip the projected centreline before scoring it, even when both ends are off screen.
    internal static (double X,double Y,double Length)? Anchor(double x,double y,double x2,double y2,double width,double height)
    {
        double dx=x2-x, dy=y2-y, low=0, high=1;
        bool Clip(double start,double step,double limit)
        {
            if (Math.Abs(step)<1e-10) return start>=0 && start<=limit;
            double a=-start/step,b=(limit-start)/step;
            low=Math.Max(low,Math.Min(a,b)); high=Math.Min(high,Math.Max(a,b));
            return low<=high;
        }
        if (!Clip(x,dx,width) || !Clip(y,dy,height)) return null;
        double t=(low+high)*.5;
        return (x+t*dx,y+t*dy,(high-low)*Math.Sqrt(dx*dx+dy*dy));
    }

    internal static (double X,double Y) Place(double x,double y,double w,double h,double width,double height,
        List<(double X,double Y,double W,double H)> taken)
    {
        double left=Math.Clamp(x+34,0,Math.Max(0,width-w));
        double top=Math.Clamp(y-42,0,Math.Max(0,height-h));
        for (int i=0;i<height/(h+4)+2;i++)
        foreach (var dy in new[]{-1,1})
        foreach (var xx in new[]{x+34,x-w-34,left})
        {
            double yy=top+i*dy*(h+4);
            if (xx<0 || xx+w>width || yy<0 || yy+h>height) continue;
            if (taken.Any(b=>xx<b.X+b.W+3 && xx+w+3>b.X && yy<b.Y+b.H+3 && yy+h+3>b.Y)) continue;
            taken.Add((xx,yy,w,h));
            return (xx,yy);
        }
        return (left,top);
    }
}
