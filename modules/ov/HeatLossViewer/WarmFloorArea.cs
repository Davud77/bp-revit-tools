using Autodesk.Revit.DB;

namespace HeatLossViewer;

internal sealed class WarmFloorArea
{
    internal sealed record Rectangle(double Left, double Bottom, double Right, double Top)
    {
        public double Width => Right - Left;
        public double Height => Top - Bottom;
        public UV[] Corners => [new(Left, Bottom), new(Right, Bottom), new(Right, Top), new(Left, Top), new(Left, Bottom)];
    }

    readonly Func<UV, double, bool>? roomCellFits;
    internal Rectangle Bounds { get; }
    internal IReadOnlyList<UV[]> Outline { get; }
    internal bool IsRoom => roomCellFits != null;

    WarmFloorArea(Rectangle bounds, IReadOnlyList<UV[]> outline, Func<UV, double, bool>? roomCellFits)
    {
        Bounds = bounds;
        Outline = outline;
        this.roomCellFits = roomCellFits;
    }

    internal static WarmFloorArea FromBox(UV first, UV second)
    {
        var bounds = new Rectangle(Math.Min(first.U, second.U), Math.Min(first.V, second.V),
            Math.Max(first.U, second.U), Math.Max(first.V, second.V));
        return new WarmFloorArea(bounds, [bounds.Corners], null);
    }

    internal static WarmFloorArea FromRoom(Curve[][] loops, Func<XYZ, UV> project, Func<UV, double, XYZ> model)
    {
        var curves = loops.SelectMany(loop => loop).ToArray();
        if (curves.Length == 0) throw new InvalidOperationException("У помещения нет замкнутой границы.");
        var outline = loops.Select(loop => loop.SelectMany(curve => curve.Tessellate().SkipLast(1))
            .Select(project).Append(project(loop[0].GetEndPoint(0))).ToArray()).ToArray();
        var points = outline.SelectMany(loop => loop).ToArray();
        var bounds = new Rectangle(points.Min(point => point.U), points.Min(point => point.V),
            points.Max(point => point.U), points.Max(point => point.V));
        double boundaryZ = curves[0].GetEndPoint(0).Z;
        return new WarmFloorArea(bounds, outline,
            (p, clearance) => Inside(outline, p) && curves.All(curve => curve.Distance(model(p, boundaryZ)) >= clearance));
    }

    static bool Inside(IReadOnlyList<UV[]> loops, UV point)
    {
        bool inside = false;
        foreach (var loop in loops)
        {
            for (int i = 1; i < loop.Length; i++)
            {
                var a = loop[i - 1];
                var b = loop[i];
                if ((a.V > point.V) != (b.V > point.V) && point.U < (b.U - a.U) * (point.V - a.V) / (b.V - a.V) + a.U)
                    inside = !inside;
            }
        }
        return inside;
    }

    internal (Rectangle Working, UV[] Points, double Length) Layout(double step, double offset, double minimum)
    {
        if (step <= minimum) throw new InvalidOperationException("Увеличьте шаг. Участок короче допуска Revit.");
        var working = roomCellFits == null
            ? new Rectangle(Bounds.Left + offset, Bounds.Bottom + offset, Bounds.Right - offset, Bounds.Top - offset)
            : InscribedRectangle(offset, step);
        if (Math.Min(working.Width, working.Height) < step)
            throw new InvalidOperationException("Зона с указанным отступом слишком мала для двух проходов.");

        bool horizontal = working.Width >= working.Height;
        double spread = horizontal ? working.Height : working.Width;
        double passes = Math.Floor(spread / step) + 1;
        if (passes > 150) throw new InvalidOperationException("В контуре более 150 проходов. Увеличьте шаг или выберите меньшую зону.");
        double start = (horizontal ? working.Bottom : working.Left) + (spread - (passes - 1) * step) / 2;
        var points = new List<UV>((int)passes * 2);
        for (int i = 0; i < passes; i++)
        {
            double at = start + i * step;
            double from = horizontal ? working.Left : working.Bottom;
            double to = horizontal ? working.Right : working.Top;
            if (i % 2 != 0) (from, to) = (to, from);
            points.Add(horizontal ? new UV(from, at) : new UV(at, from));
            points.Add(horizontal ? new UV(to, at) : new UV(at, to));
        }
        double length = points.Zip(points.Skip(1), (a, b) => (b - a).GetLength()).Sum();
        return (working, points.ToArray(), length);
    }

    Rectangle InscribedRectangle(double offset, double step)
    {
        double cell = Math.Clamp(step / 2, WarmFloorCommand.Mm(40), WarmFloorCommand.Mm(100));
        int columns = (int)Math.Clamp(Math.Ceiling(Bounds.Width / cell), 1, 110);
        int rows = (int)Math.Clamp(Math.Ceiling(Bounds.Height / cell), 1, 110);
        double dx = Bounds.Width / columns, dy = Bounds.Height / rows;
        // Clearance for the whole cell follows from its center-to-boundary distance.
        double clearance = offset + Math.Sqrt(dx * dx + dy * dy) / 2;
        var height = new int[columns];
        var best = new Rectangle(0, 0, 0, 0);
        for (int y = 0; y < rows; y++)
        {
            for (int x = 0; x < columns; x++)
            {
                var center = new UV(Bounds.Left + (x + 0.5) * dx, Bounds.Bottom + (y + 0.5) * dy);
                height[x] = roomCellFits!(center, clearance) ? height[x] + 1 : 0;
            }
            var stack = new Stack<int>();
            for (int x = 0; x <= columns; x++)
            {
                int current = x < columns ? height[x] : 0;
                while (stack.Count > 0 && height[stack.Peek()] > current)
                {
                    int h = height[stack.Pop()];
                    int start = stack.Count > 0 ? stack.Peek() + 1 : 0;
                    if ((x - start) * dx >= step && h * dy >= step && (x - start) * dx * h * dy > best.Width * best.Height)
                        best = new Rectangle(Bounds.Left + start * dx, Bounds.Bottom + (y + 1 - h) * dy,
                            Bounds.Left + x * dx, Bounds.Bottom + (y + 1) * dy);
                }
                stack.Push(x);
            }
        }
        return best;
    }
}
