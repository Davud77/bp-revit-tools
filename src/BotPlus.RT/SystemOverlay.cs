using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Autodesk.Revit.UI;
using BotPlus.Eom;
using View = Autodesk.Revit.DB.View;
using XYZ = Autodesk.Revit.DB.XYZ;
using Line = System.Windows.Shapes.Line;

namespace BotPlus.RT;

internal sealed class SystemOverlay : Window
{
    readonly Canvas canvas = new() { ClipToBounds=true };
    readonly SystemFilterWindow dialog;
    readonly SystemFilterIndex index;
    readonly SystemGhostGeometry silhouettes=new();
    internal XYZ[]? SectionCorners { get; set; }
    object? previous;
    readonly nint handle;

    [DllImport("user32.dll")]
    internal static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int width,int height,uint flags);

    internal SystemOverlay(nint owner,SystemFilterWindow dialog,SystemFilterIndex index)
    {
        this.dialog=dialog; this.index=index;
        WindowStyle=WindowStyle.None; ResizeMode=ResizeMode.NoResize; AllowsTransparency=true;
        Background=Brushes.Transparent; ShowActivated=false; ShowInTaskbar=false;
        Content=canvas;
        var helper=new WindowInteropHelper(this) { Owner=owner };
        handle=helper.EnsureHandle();
        HwndSource.FromHwnd(handle).AddHook(Hook);
    }

    nint Hook(nint hwnd,int message,nint w,nint l,ref bool handled)
    {
        if (message==0x21) { handled=true; return 3; } // MA_NOACTIVATE
        if (message==0x84)
        {
            var point=PointFromScreen(new Point((short)(long)l,(short)((long)l>>16)));
            if (canvas.InputHitTest(point)==null) { handled=true; return -1; }
        }
        return 0;
    }

    internal void Update(View view,UIView ui,SystemFilterModel applied,Autodesk.Revit.DB.Viewport? port,View placed)
    {
        var hover=dialog.Hover;
        bool reveal=dialog.Revealing;
        if (!dialog.CanLabel || (!reveal && !dialog.Labels && hover.Length==0 && SectionCorners==null))
        {
            Hide(); previous=null; return;
        }
        var bounds=ui.GetWindowRectangle();
        int w=bounds.Right-bounds.Left,h=bounds.Bottom-bounds.Top;
        if (w<80 || h<60) { Hide(); previous=null; return; }
        var zoom=ui.GetZoomCorners();
        var right=view.RightDirection; var up=view.UpDirection;
        static (double,double,double) Vector(XYZ p) => (p.X,p.Y,p.Z);
        var signature=(bounds.Left,bounds.Top,w,h,Vector(zoom[0]),Vector(zoom[1]),Vector(right),Vector(up),applied,hover,dialog.Labels,reveal,SectionCorners);
        Autodesk.Revit.DB.Transform? projection=null;
        if (port!=null)
        {
            try
            {
                if (port.HasViewportTransforms())
                {
                    var regions=placed.GetModelToProjectionTransforms();
                    if (regions.Count==1)
                        projection=port.GetProjectionToSheetTransform().Multiply(regions[0].GetModelToProjectionTransform());
                }
            }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
            if (projection==null)
            {
                Hide(); previous=null;
                dialog.DisableLabels("Для этого экрана выноски доступны только в самом виде");
                return;
            }
        }
        var placement=projection==null ? default :
            (Vector(projection.Origin),Vector(projection.BasisX),Vector(projection.BasisY),Vector(projection.BasisZ));
        var layout=(signature,placement,dialog.Left,dialog.Top,dialog.ActualWidth,dialog.ActualHeight);
        if (IsVisible && layout.Equals(previous)) return;
        var delta=zoom[1]-zoom[0];
        double dx=delta.DotProduct(right),dy=delta.DotProduct(up);
        if (Math.Abs(dx)<1e-8 || Math.Abs(dy)<1e-8) return;
        if (!IsVisible) Show();
        SetWindowPos(handle,new WindowInteropHelper(dialog).Handle,bounds.Left,bounds.Top,w,h,0x10);
        var dpi=VisualTreeHelper.GetDpi(this);
        double width=w/dpi.DpiScaleX,height=h/dpi.DpiScaleY;
        Point Screen(XYZ p)
        {
            XYZ d=(projection?.OfPoint(p) ?? p)-zoom[0];
            return new(d.DotProduct(right)*width/dx,height*(1-d.DotProduct(up)/dy));
        }
        var clip=new Rect(0,0,width,height);
        if (port!=null)
        {
            using var box=port.GetBoxOutline();
            Point SheetPoint(XYZ p) => new((p-zoom[0]).DotProduct(right)*width/dx,
                height*(1-(p-zoom[0]).DotProduct(up)/dy));
            clip.Intersect(new Rect(SheetPoint(box.MinimumPoint),SheetPoint(box.MaximumPoint)));
        }
        canvas.Children.Clear();
        if (clip.IsEmpty) { previous=layout; return; }
        if (SectionCorners is { Length:8 } corners)
        {
            var points=corners.Select(Screen).ToArray();
            var outline=new StreamGeometry();
            using (var ctx=outline.Open())
            for (int i=0;i<8;i++)
            for (int bit=1;bit<=4;bit*=2)
            {
                if ((i & bit)!=0) continue;
                ctx.BeginFigure(points[i],false,false);
                ctx.LineTo(points[i|bit],true,false);
            }
            canvas.Children.Add(new System.Windows.Shapes.Path {
                Data=outline,Clip=new RectangleGeometry(clip),Stroke=Brushes.DeepSkyBlue,StrokeThickness=1.6,
                StrokeDashArray=new DoubleCollection {5,3},IsHitTestVisible=false });
        }
        var anchors=new Dictionary<string,(SystemKey Key,Point Point,double Score)>();
        var hot=hover.ToHashSet();
        var highlights=new StreamGeometry();
        var ghosts=new Dictionary<(bool Restore,int Width),StreamGeometry>();
        var paths=new Dictionary<(bool Restore,int Width),StreamGeometryContext>();
        double scale=(Screen(placed.RightDirection)-Screen(XYZ.Zero)).Length;
        using (var ctx=highlights.Open())
        foreach (var m in applied.Members)
        {
            bool visible=applied.Visible(m);
            bool ghost=m.Hidden || !visible;
            if ((ghost && !reveal) || !index.Geometry.TryGetValue(m.Id,out var segment)) continue;
            Point a=Screen(segment.A),b=Screen(segment.B);
            if (SystemLabelLayout.Anchor(a.X-clip.Left,a.Y-clip.Top,b.X-clip.Left,b.Y-clip.Top,clip.Width,clip.Height) is not { } anchor) continue;
            var point=new Point(anchor.X+clip.Left,anchor.Y+clip.Top);
            if (ghost)
            {
                var triangles=silhouettes.Read(placed.Document,m.Id);
                var bucket=(visible,triangles.Length>0 ? 0 : (int)Math.Clamp(Math.Round(segment.Width*scale),4,180));
                if (!paths.TryGetValue(bucket,out var path))
                {
                    ghosts[bucket]=new StreamGeometry { FillRule=FillRule.Nonzero };
                    paths[bucket]=path=ghosts[bucket].Open();
                }
                if (triangles.Length==0)
                {
                    var end=(a-b).Length<1 ? a+new Vector(1,0) : b;
                    path.BeginFigure(a,false,false);
                    path.LineTo(end,true,false);
                }
                else foreach (var t in triangles)
                {
                    var p=Screen(t.A); var q=Screen(t.B); var r=Screen(t.C);
                    double area=System.Windows.Vector.CrossProduct(q-p,r-p);
                    if (Math.Abs(area)<1e-8) continue;
                    if (area<0) (q,r)=(r,q);
                    path.BeginFigure(p,true,true);
                    path.LineTo(q,false,false);
                    path.LineTo(r,false,false);
                }
            }
            if (m.Keys.Any(hot.Contains))
            {
                if ((a-b).Length<3) { a=point-new Vector(4,0); b=point+new Vector(4,0); }
                ctx.BeginFigure(a,false,false); ctx.LineTo(b,true,false);
            }
            if (!dialog.Labels) continue;
            double score=anchor.Length+(segment.Straight ? 10000 : 0);
            foreach (var k in m.Keys)
                if ((applied.Checked.Contains(k) || reveal) && (!anchors.TryGetValue(k.Name,out var old) || old.Score<score))
                    anchors[k.Name]=(k,point,score);
        }
        foreach (var path in paths.Values) path.Close();
        foreach (var (bucket,shape) in ghosts)
        {
            shape.Freeze();
            var tint=bucket.Restore ? Brushes.MediumSpringGreen : Brushes.Orange;
            canvas.Children.Add(new System.Windows.Shapes.Path {
                Data=shape,Clip=new RectangleGeometry(clip),Stroke=bucket.Width==0 ? null : tint,
                Fill=bucket.Width==0 ? tint : null,
                Opacity=bucket.Restore ? .68 : .42,StrokeThickness=bucket.Width,
                StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,IsHitTestVisible=false });
        }
        if (hot.Count>0) canvas.Children.Add(new System.Windows.Shapes.Path {
            Data=highlights,Clip=new RectangleGeometry(clip),Stroke=Brushes.DeepSkyBlue,Opacity=.68,StrokeThickness=8,IsHitTestVisible=false });
        List<(double,double,double,double)> taken=[];
        var origin=PointFromScreen(dialog.PointToScreen(new Point()));
        taken.Add((origin.X,origin.Y,dialog.ActualWidth,dialog.ActualHeight));
        foreach (var (key,point,_) in anchors.Values.OrderBy(x=>x.Point.Y))
            Draw(key,point,hot.Contains(key),width,height,taken, reveal && (!applied.Checked.Contains(key) || applied.Partial(key)));
        previous=layout;
    }

    void Draw(SystemKey key,Point p,bool hot,double width,double height,List<(double,double,double,double)> taken,bool hidden)
    {
        var color=hot ? Brushes.Gold : hidden ? Brushes.Orange : Brushes.DeepSkyBlue;
        var panel=new StackPanel { Orientation=Orientation.Horizontal };
        void Add(object content,string hint,Action click)
        {
            var button=new Button { Content=content, ToolTip=hint, Foreground=Brushes.White,
                Background=Brushes.Transparent, BorderThickness=new(0), Padding=new(5,2,5,2), Focusable=false };
            button.Click += (_,_)=>click();
            panel.Children.Add(button);
        }
        Add(FloatingToolbarIcons.Draw(FloatingToolbarIcons.Eye,15),"Оставить только эту систему",()=>dialog.LabelAction(key,true));
        Add(new TextBlock { Text=key.Name,MaxWidth=190,TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=FontWeights.SemiBold },
            key.Type+" · "+key.Name+" — найти в таблице",()=>dialog.Pick(key));
        if (hidden) Add("+","Вернуть систему",()=>dialog.RestoreKey(key));
        else Add("×","Скрыть систему",()=>dialog.LabelAction(key,false));
        var tag=new Border { Child=panel, BorderBrush=color, BorderThickness=new(1),CornerRadius=new(4),
            Background=new SolidColorBrush(Color.FromRgb(26,42,61)) };
        tag.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        var size=tag.DesiredSize;
        var (x,y)=SystemLabelLayout.Place(p.X,p.Y,size.Width,size.Height,width,height,taken);
        var line=new Line { X1=p.X,Y1=p.Y,X2=Math.Clamp(p.X,x,x+size.Width),Y2=y+size.Height/2,
            Stroke=color,StrokeThickness=hot?2:1,IsHitTestVisible=false };
        canvas.Children.Insert(0,line);
        Canvas.SetLeft(tag,x); Canvas.SetTop(tag,y); canvas.Children.Add(tag);
    }
}
