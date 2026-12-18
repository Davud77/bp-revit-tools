using System.Text.Json;

namespace Ac2Revit;

/// <summary>Source coordinates in metres. Exact circular-segment areas; sampling is display-only.</summary>
public static class SourcePlanarGeometry
{
    // Layer widths are metres, ordered from the top of the floor. A whole
    // join can only be reversed if every intersected layer loses priority.
    public static bool WallCutsFloor(IReadOnlyList<LayerRecord> floor,IReadOnlyList<LayerRecord> wall,
        IReadOnlyDictionary<string,double> priorities,double floorDepth,double fromTop,double toDepth)
    {
        const double eps=1e-6;
        if(!double.IsFinite(floorDepth+fromTop+toDepth) || toDepth<=fromTop || floorDepth<=0 ||
            Math.Abs(floor.Sum(l=>l.Width)-floorDepth)>eps)return false;
        double weakest=double.PositiveInfinity;
        foreach(var layer in wall.Where(l=>l.Width>0))
        {
            if(!priorities.TryGetValue(layer.MaterialKey,out var value))return false;
            weakest=Math.Min(weakest,value);
        }
        bool hit=false;
        double depth=0;
        foreach(var layer in floor)
        {
            double start=depth;depth+=layer.Width;
            if(Math.Min(depth,toDepth)-Math.Max(start,fromTop)<=eps)continue;
            if(!priorities.TryGetValue(layer.MaterialKey,out var value) || !(value<weakest))return false;
            hit=true;
        }
        return hit && double.IsFinite(weakest);
    }

    // Only merge a short step on a straight run. Never erase a corner,
    // close a gap, change an arc or accumulate error through repeated merges.
    public static void CleanSlabLoop(List<Edge> edges,double shortMetres)
    {
        static double Distance(Point a,Point b)=>double.Hypot(a.X-b.X,a.Y-b.Y);
        var merged=new HashSet<Edge>();
        foreach(var step in edges.Where(e=>e.Kind=="line" && Distance(e.Start,e.End)<shortMetres).ToArray())
        {
            if(edges.Count<5)break;
            int i=edges.IndexOf(step);
            if(i<0)continue;
            var left=edges[(i+edges.Count-1)%edges.Count];var right=edges[(i+1)%edges.Count];
            if(left.Kind!="line" || right.Kind!="line" || merged.Contains(left) || merged.Contains(right))continue;
            var a=left.Start;var b=right.End;
            double length=Distance(a,b);
            if(!(length>shortMetres))continue;
            double dx=(b.X-a.X)/length,dy=(b.Y-a.Y)/length;
            bool OnSpan(Point p)=>Math.Abs((p.X-a.X)*dy-(p.Y-a.Y)*dx)<=1e-5
                && (p.X-a.X)*dx+(p.Y-a.Y)*dy>=0 && (p.X-b.X)*dx+(p.Y-b.Y)*dy<=0;
            if(Distance(left.End,step.Start)>1e-6 || Distance(step.End,right.Start)>1e-6
                || !OnSpan(left.End) || !OnSpan(step.Start) || !OnSpan(step.End) || !OnSpan(right.Start))continue;
            var line=new Edge{Start=a,End=b};
            merged.Add(line);
            edges[edges.IndexOf(left)]=line;
            edges.Remove(step);edges.Remove(right);
        }
    }

    public readonly record struct Circle(double X,double Y,double Radius,double Start,double Sweep);
    static double Positive(double angle)=>(angle%Math.Tau+Math.Tau)%Math.Tau;
    public static Circle ArcCircle(Edge edge)
    {
        if(edge.Kind!="arc" || edge.Mid==null)throw new InvalidDataException("Missing circular arc midpoint");
        double dx=edge.End.X-edge.Start.X,dy=edge.End.Y-edge.Start.Y,mx=edge.Mid.X-edge.Start.X,my=edge.Mid.Y-edge.Start.Y;
        double determinant=2*(dx*my-dy*mx);
        if(Math.Abs(determinant)<1e-18)throw new InvalidDataException("Collinear source arc points");
        double b2=dx*dx+dy*dy,m2=mx*mx+my*my;
        double ox=(b2*my-m2*dy)/determinant,oy=(dx*m2-mx*b2)/determinant;
        double radius=Math.Sqrt(ox*ox+oy*oy),start=Math.Atan2(-oy,-ox);
        double ccw=Positive(Math.Atan2(dy-oy,dx-ox)-start),mid=Positive(Math.Atan2(my-oy,mx-ox)-start);
        double sweep=mid<ccw?ccw:ccw-Math.Tau;
        if(!double.IsFinite(radius)||!double.IsFinite(sweep)||radius<=0||Math.Abs(sweep)<1e-12)throw new InvalidDataException("Invalid source arc circle");
        return new(edge.Start.X+ox,edge.Start.Y+oy,radius,start,sweep);
    }
    static double SegmentTerm(double angle)
    {
        if(Math.Abs(angle)>=1e-3)return angle-Math.Sin(angle);
        double square=angle*angle;return angle*square*(1.0/6-square/120+square*square/5040);
    }
    public static double SignedArea(IReadOnlyList<Edge> edges)
    {
        if(edges.Count==0)throw new InvalidDataException("Empty source area loop");
        double x=edges[0].Start.X,y=edges[0].Start.Y,area=0;
        foreach(var edge in edges)
        {
            area+=((edge.Start.X-x)*(edge.End.Y-y)-(edge.End.X-x)*(edge.Start.Y-y))/2;
            if(edge.Kind=="arc")
            {
                var arc=ArcCircle(edge);area+=arc.Radius*arc.Radius*SegmentTerm(arc.Sweep)/2;
            }
            else if(edge.Kind!="line")throw new InvalidDataException("Unsupported source area curve "+edge.Kind);
        }
        if(!double.IsFinite(area))throw new InvalidDataException("Nonfinite source area");return area;
    }
    public static List<Point> DisplayPoints(IEnumerable<Edge> edges,double sagittaMeters=0.001)
    {
        var result=new List<Point>();
        foreach(var edge in edges)
        {
            result.Add(edge.Start);
            if(edge.Kind!="arc")continue;
            var a=ArcCircle(edge);double step=Math.Max(1e-8,2*Math.Acos(Math.Clamp(1-sagittaMeters/a.Radius,-1,1)));
            int count=(int)Math.Ceiling(Math.Abs(a.Sweep)/step);
            if(count>100000)throw new InvalidDataException("Diagnostic arc sampling limit");
            for(int i=1;i<count;i++){double angle=a.Start+a.Sweep*i/count;result.Add(new Point{X=a.X+a.Radius*Math.Cos(angle),Y=a.Y+a.Radius*Math.Sin(angle),Z=edge.Start.Z});}
        }
        return result;
    }

    internal static List<(Edge Edge, int Index)> UnownedManualZoneEdges(ElementRecord zone)
    {
        if (zone.Raw.ValueKind != JsonValueKind.Object || !zone.Raw.TryGetProperty("details", out var details)
            || details.ValueKind != JsonValueKind.Object || !details.B("isManual")
            || !zone.Raw.TryGetProperty("relations", out var relations) || relations.ValueKind != JsonValueKind.Object
            || !relations.TryGetProperty("zoneRelations", out var evidence) || evidence.ValueKind != JsonValueKind.Object) return [];
        var loops = zone.Payload.GetProperty("loops").Read<List<List<Edge>>>();
        if (loops is not [var outline] || outline.Any(e => e.Kind != "line")) return [];
        var owned = new HashSet<int>();
        foreach (var kind in new[] { "wallParts", "curtainWallSegmentParts" })
        {
            if (!evidence.TryGetProperty(kind, out var parts) || parts.ValueKind != JsonValueKind.Array) return [];
            foreach (var part in parts.EnumerateArray())
            {
                if (part.ValueKind != JsonValueKind.Object || !part.TryGetProperty("roomEdgeIndex", out var raw)
                    || raw.ValueKind != JsonValueKind.Number || !raw.TryGetInt32(out int edgeIndex)
                    || edgeIndex < 1 || edgeIndex > outline.Count) return [];
                owned.Add(edgeIndex);
            }
        }
        return outline.Select((edge, index) => (Edge: edge, Index: index + 1)).Where(e => !owned.Contains(e.Index)).ToList();
    }

}
