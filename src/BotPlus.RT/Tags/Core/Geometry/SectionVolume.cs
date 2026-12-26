namespace BotPlus.RT.Tags.Core.Geometry;

// The section box has its own axes. Clip model segments in that frame first.
// Its orthographic silhouette is generally a hexagon, not its bounding rectangle.
internal sealed class SectionVolume
{
    private readonly Vec3 _center;
    private readonly (Vec3 Axis, double Half)[] _axes;
    private readonly Vec2 _screenCenter;
    private readonly List<(Vec2 Normal, double Radius)> _edges = new();

    internal SectionVolume(Vec3 origin, Vec3 x, Vec3 y, Vec3 z, Vec3 min, Vec3 max, ViewCoordinateFrame frame)
    {
        var mid = (min + max) * 0.5;
        var half = (max - min) * 0.5;
        _center = origin + x * mid.X + y * mid.Y + z * mid.Z;
        _axes = [(x, half.X), (y, half.Y), (z, half.Z)];
        _screenCenter = frame.ProjectToScreen(_center);
        var spans = _axes.Select(a => frame.ProjectToScreen(_center + a.Axis * a.Half) - _screenCenter).ToArray();
        foreach (var span in spans)
        {
            if (span.Length < 1e-9) continue;
            var normal = new Vec2(-span.Y, span.X).Normalize();
            _edges.Add((normal, spans.Sum(v => Math.Abs(normal.Dot(v)))));
        }
    }

    internal bool Contains(Vec3 p) => _axes.All(a => Math.Abs((p - _center).Dot(a.Axis)) <= a.Half + 1e-7);

    internal bool Clip(Vec3 start, Vec3 end, out Vec3 first, out Vec3 last)
    {
        first = start;
        last = end;
        double low = 0, high = 1;
        var delta = end - start;
        foreach (var (axis, half) in _axes)
        {
            var a = (start - _center).Dot(axis);
            var d = delta.Dot(axis);
            if (Math.Abs(d) < 1e-10)
            {
                if (Math.Abs(a) > half + 1e-8) return false;
                continue;
            }
            var u = (-half - a) / d;
            var v = (half - a) / d;
            low = Math.Max(low, Math.Min(u, v));
            high = Math.Min(high, Math.Max(u, v));
            if (high <= low) return false;
        }
        first = start + delta * low;
        last = start + delta * high;
        return first.DistanceTo(last) > 1e-8;
    }

    internal bool Inside(Vec2 p)
    {
        foreach (var (normal, radius) in _edges)
            if (Math.Abs((p - _screenCenter).Dot(normal)) > radius + 1e-7) return false;
        return true;
    }

    internal bool Inside(Rect2D box) =>
        Inside(new Vec2(box.MinX, box.MinY)) && Inside(new Vec2(box.MaxX, box.MaxY)) &&
        Inside(new Vec2(box.MinX, box.MaxY)) && Inside(new Vec2(box.MaxX, box.MinY));
}
