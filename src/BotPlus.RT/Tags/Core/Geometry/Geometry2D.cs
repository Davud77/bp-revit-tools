namespace BotPlus.RT.Tags.Core.Geometry;

/// <summary>
/// Immutable 2D vector representing coordinates in view screen space (internal feet or millimeters).
/// </summary>
public readonly record struct Vec2(double X, double Y)
{
    public static Vec2 Zero => new(0.0, 0.0);

    public double Length => Math.Sqrt(X * X + Y * Y);

    public Vec2 Normalize()
    {
        var len = Length;
        return len > 1e-9 ? new Vec2(X / len, Y / len) : Zero;
    }

    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 operator *(Vec2 a, double s) => new(a.X * s, a.Y * s);
    public static Vec2 operator /(Vec2 a, double s) => new(a.X / s, a.Y / s);

    public double DistanceTo(Vec2 other) => (this - other).Length;

    public double Dot(Vec2 other) => X * other.X + Y * other.Y;
}

/// <summary>
/// Immutable 3D vector representing Revit model coordinates in internal feet.
/// </summary>
public readonly record struct Vec3(double X, double Y, double Z)
{
    public static Vec3 Zero => new(0.0, 0.0, 0.0);

    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);

    public Vec3 Normalize()
    {
        var len = Length;
        return len > 1e-9 ? new Vec3(X / len, Y / len, Z / len) : Zero;
    }

    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator *(Vec3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    public double Dot(Vec3 other) => X * other.X + Y * other.Y + Z * other.Z;

    public double DistanceTo(Vec3 other) => (this - other).Length;
}

/// <summary>
/// Axis-aligned 2D rectangle in view screen coordinates.
/// </summary>
public readonly record struct Rect2D(double MinX, double MinY, double MaxX, double MaxY)
{
    public double Width => Math.Max(0.0, MaxX - MinX);
    public double Height => Math.Max(0.0, MaxY - MinY);
    public double Area => Width * Height;
    public Vec2 Center => new((MinX + MaxX) * 0.5, (MinY + MinY + Height) * 0.5);

    public static Rect2D FromCenterAndSize(Vec2 center, double width, double height)
    {
        var hw = Math.Abs(width) * 0.5;
        var hh = Math.Abs(height) * 0.5;
        return new Rect2D(center.X - hw, center.Y - hh, center.X + hw, center.Y + hh);
    }

    public Rect2D Inflate(double margin) =>
        new(MinX - margin, MinY - margin, MaxX + margin, MaxY + margin);

    public Rect2D Translate(Vec2 delta) =>
        new(MinX + delta.X, MinY + delta.Y, MaxX + delta.X, MaxY + delta.Y);

    public bool Intersects(Rect2D other) =>
        MinX < other.MaxX && MaxX > other.MinX &&
        MinY < other.MaxY && MaxY > other.MinY;

    public double IntersectionArea(Rect2D other)
    {
        var ix = Math.Min(MaxX, other.MaxX) - Math.Max(MinX, other.MinX);
        var iy = Math.Min(MaxY, other.MaxY) - Math.Max(MinY, other.MinY);
        if (ix <= 0.0 || iy <= 0.0)
        {
            return 0.0;
        }
        return ix * iy;
    }

    public bool Contains(Vec2 point) =>
        point.X >= MinX && point.X <= MaxX &&
        point.Y >= MinY && point.Y <= MaxY;

    public bool ContainsRect(Rect2D inner) =>
        inner.MinX >= MinX && inner.MaxX <= MaxX &&
        inner.MinY >= MinY && inner.MaxY <= MaxY;
}

/// <summary>
/// 2D line segment in view screen space.
/// </summary>
public readonly record struct Segment2D(Vec2 Start, Vec2 End)
{
    public double Length => Start.DistanceTo(End);

    // Shared tips are allowed, T-junctions and coincident spans are not.
    public bool ConflictsWith(Segment2D other)
    {
        const double eps = 1e-6;
        if (Length <= eps || other.Length <= eps) return false;
        if (Intersects(other)) return true;

        static bool Interior(Segment2D segment, Vec2 point)
        {
            var axis = (segment.End - segment.Start).Normalize();
            var distance = (point - segment.Start).Dot(axis);
            return distance > eps && distance < segment.Length - eps &&
                   (segment.Start + axis * distance).DistanceTo(point) <= eps;
        }

        return Interior(this, other.Start) || Interior(this, other.End) ||
               Interior(other, Start) || Interior(other, End) ||
               Interior(this, other.MidPoint) && Interior(other, MidPoint);
    }
    public Vec2 MidPoint => new((Start.X + End.X) * 0.5, (Start.Y + End.Y) * 0.5);

    /// <summary>
    /// Returns true if two segments intersect (excluding endpoints within small tolerance).
    /// </summary>
    public bool Intersects(Segment2D other, double epsilon = 1e-6)
    {
        static double Cross(Vec2 a, Vec2 b, Vec2 c) =>
            (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

        var d1 = Cross(other.Start, other.End, Start);
        var d2 = Cross(other.Start, other.End, End);
        var d3 = Cross(Start, End, other.Start);
        var d4 = Cross(Start, End, other.End);

        return ((d1 > epsilon && d2 < -epsilon) || (d1 < -epsilon && d2 > epsilon)) &&
               ((d3 > epsilon && d4 < -epsilon) || (d3 < -epsilon && d4 > epsilon));
    }

    /// <summary>
    /// Returns true if this segment intersects or lies inside the given axis-aligned rectangle.
    /// </summary>
    public bool IntersectsRect(Rect2D rect) =>
        ViewCoordinateFrame.TryClipSegmentToRect(Start, End, rect, out _, out _);
}

/// <summary>
/// Orthonormal coordinate frame of a Revit view (Plan, 3D/Axonometric, Section/Detail)
/// allowing projection between 3D model coordinates (feet) and 2D view screen coordinates (feet).
/// </summary>
public sealed class ViewCoordinateFrame
{
    public Vec3 Origin { get; }
    public Vec3 RightDirection { get; }
    public Vec3 UpDirection { get; }
    public Vec3 ViewDirection { get; }
    public int ViewScale { get; }

    public ViewCoordinateFrame(
        Vec3 origin,
        Vec3 rightDirection,
        Vec3 upDirection,
        Vec3 viewDirection,
        int viewScale)
    {
        Origin = origin;
        RightDirection = rightDirection.Normalize();
        UpDirection = upDirection.Normalize();
        ViewDirection = viewDirection.Normalize();
        ViewScale = Math.Max(1, viewScale);
    }

    public Vec2 ProjectToScreen(Vec3 modelPoint)
    {
        var rel = modelPoint - Origin;
        return new Vec2(rel.Dot(RightDirection), rel.Dot(UpDirection));
    }

    public double ProjectDepth(Vec3 modelPoint) =>
        (modelPoint - Origin).Dot(ViewDirection);

    public Vec3 UnprojectFromScreen(Vec2 screenPoint, double depth = 0.0) =>
        Origin + (RightDirection * screenPoint.X) + (UpDirection * screenPoint.Y) + (ViewDirection * depth);

    /// <summary>
    /// Converts sheet millimeters (paper space) to model internal feet using the view scale.
    /// </summary>
    public double SheetMmToModelFeet(double sheetMm) =>
        UnitConvert.MmToFeet(sheetMm * ViewScale);

    /// <summary>
    /// Converts model internal feet to sheet millimeters (paper space).
    /// </summary>
    public double ModelFeetToSheetMm(double modelFeet) =>
        UnitConvert.FeetToMm(modelFeet) / ViewScale;

    /// <summary>
    /// Projects a 3D bounding box (min/max corners) into an axis-aligned 2D screen rectangle.
    /// </summary>
    public Rect2D ProjectBoundingBoxToScreen(Vec3 min, Vec3 max)
    {
        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;

        for (var ix = 0; ix <= 1; ix++)
        {
            var x = ix == 0 ? min.X : max.X;
            for (var iy = 0; iy <= 1; iy++)
            {
                var y = iy == 0 ? min.Y : max.Y;
                for (var iz = 0; iz <= 1; iz++)
                {
                    var z = iz == 0 ? min.Z : max.Z;
                    var p = ProjectToScreen(new Vec3(x, y, z));
                    if (p.X < minX) minX = p.X;
                    if (p.Y < minY) minY = p.Y;
                    if (p.X > maxX) maxX = p.X;
                    if (p.Y > maxY) maxY = p.Y;
                }
            }
        }

        return new Rect2D(minX, minY, maxX, maxY);
    }

    /// <summary>
    /// Liang-Barsky 2D clipping of a segment against a crop rectangle.
    /// Returns false if the segment lies completely outside the rectangle.
    /// </summary>
    public static bool TryClipSegmentToRect(Vec2 p0, Vec2 p1, Rect2D rect, out Vec2 clippedStart, out Vec2 clippedEnd)
    {
        var dx = p1.X - p0.X;
        var dy = p1.Y - p0.Y;

        double t0 = 0.0, t1 = 1.0;

        bool ClipTest(double p, double q)
        {
            if (Math.Abs(p) < 1e-12)
            {
                return q >= 0.0;
            }
            var r = q / p;
            if (p < 0.0)
            {
                if (r > t1) return false;
                if (r > t0) t0 = r;
            }
            else
            {
                if (r < t0) return false;
                if (r < t1) t1 = r;
            }
            return true;
        }

        if (ClipTest(-dx, p0.X - rect.MinX) &&
            ClipTest(dx, rect.MaxX - p0.X) &&
            ClipTest(-dy, p0.Y - rect.MinY) &&
            ClipTest(dy, rect.MaxY - p0.Y))
        {
            clippedStart = new Vec2(p0.X + t0 * dx, p0.Y + t0 * dy);
            clippedEnd = new Vec2(p0.X + t1 * dx, p0.Y + t1 * dy);
            return true;
        }

        clippedStart = Vec2.Zero;
        clippedEnd = Vec2.Zero;
        return false;
    }
}

public static class UnitConvert
{
    public const double MillimetersPerFoot = 304.8;

    public static double MmToFeet(double mm) => mm / MillimetersPerFoot;

    public static double FeetToMm(double feet) => feet * MillimetersPerFoot;
}
