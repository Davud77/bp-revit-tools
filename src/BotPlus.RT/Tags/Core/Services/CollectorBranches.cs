using BotPlus.RT.Tags.Core.Geometry;
using BotPlus.RT.Tags.Core.Models;

namespace BotPlus.RT.Tags.Core.Services;

internal sealed record PipePort(long Pipe, Vec2 Point, double Diameter, bool Outlet, bool Terminal, List<long> Neighbors);

internal static class CollectorBranches
{
    // A manifold can feed branches of more than one size. Only exclude the larger feed.
    internal static bool IsOutlet(double radius, IEnumerable<double> connectedRadii)
    {
        var sizes = connectedRadii.ToArray();
        return sizes.Length > 0 && (sizes.Max() - sizes.Min() <= 1e-6 || radius < sizes.Max() - 1e-6);
    }

    // Distances are measured along the visible centreline in sheet space.
    internal static IReadOnlyList<Vec2> Anchors(Vec2 end, Vec2 other, ViewCoordinateFrame frame)
    {
        var length = end.DistanceTo(other);
        var inset = frame.SheetMmToModelFeet(10);
        if (length <= 2 * inset) return [(end + other) * 0.5];
        var direction = (other - end) * (1 / length);
        var limit = Math.Min(length / 2, inset * 2);
        var points = new List<Vec2> { end + direction * inset };
        for (var d = inset + inset / 4; d < limit; d += inset / 4)
            points.Add(end + direction * d);
        var last = end + direction * limit;
        if (last.DistanceTo(points[^1]) > 1e-5) points.Add(last);
        return points;
    }

    // Reserve the most constrained neighbourhoods first, within the user's priority.
    internal static Dictionary<TagTargetGroup, int> Density(IEnumerable<TagTargetGroup> groups,
        ViewCoordinateFrame frame, ProfileGeometrySettings settings)
    {
        var branches = groups.Where(g => g.BranchAnchors.Count > 0).ToArray();
        return branches.ToDictionary(g => g, g =>
        {
            var radius = frame.SheetMmToModelFeet(2 * (g.Rule.LeaderLengthSheetMm ?? settings.PlanLeaderLengthSheetMm));
            return branches.Count(other => other != g && other.Rule.Priority == g.Rule.Priority &&
                other.BranchAnchors[0].DistanceTo(g.BranchAnchors[0]) < radius);
        });
    }

    // Traverse all visible pipes, including short drops and previously tagged segments.
    internal static List<TagTargetGroup> Select(List<PipePort> ports, Dictionary<long, ElementDescriptor> pipes,
        HashSet<ElementDescriptor> eligible, TaggingRule rule, ViewCoordinateFrame frame)
    {
        var index = ports.ToLookup(p => p.Pipe);
        // Enter each pipe from its collector side. At tees the other outlet is a
        // sibling, not another downstream transition on this branch.
        var queue = new Queue<PipePort>(ports.Where(p => p.Outlet));
        var seen = new HashSet<long>();
        var result = new List<TagTargetGroup>();
        while (queue.TryDequeue(out var entry))
        {
            if (!seen.Add(entry.Pipe) || !pipes.TryGetValue(entry.Pipe, out var pipe)) continue;
            foreach (var port in index[entry.Pipe])
            {
                if (ReferenceEquals(port, entry) || port.Outlet) continue;
                var downstream = port.Neighbors.SelectMany(id => index[id])
                    .Where(next => next.Neighbors.Contains(port.Pipe) && !next.Outlet).ToArray();
                foreach (var next in downstream)
                    if (!seen.Contains(next.Pipe)) queue.Enqueue(next);
                if (pipe.IsVertical || !eligible.Contains(pipe)) continue;
                if (pipe.ScreenLineStart is not Vec2 a || pipe.ScreenLineEnd is not Vec2 b ||
                    Math.Min(a.DistanceTo(port.Point), b.DistanceTo(port.Point)) > 1e-4) continue;

                // A short vertical tap to a fixture is not the end of a continuing main.
                var runs = downstream.Where(next => !pipes[next.Pipe].IsVertical).ToArray();
                var reduction = runs.Any(next => next.Diameter > 0 && next.Diameter < port.Diameter - 0.1);
                var terminal = runs.Length == 0 && (port.Terminal || downstream.Any(EndsInDrop));
                if (!terminal && !reduction) continue;
                var anchors = a.DistanceTo(port.Point) < b.DistanceTo(port.Point)
                    ? Anchors(a, b, frame) : Anchors(b, a, frame);
                result.Add(new TagTargetGroup { Rule = rule, PrimaryElement = pipe, Elements = [pipe], BranchAnchors = anchors });
            }
        }
        foreach (var g in result)
        {
            var axis = (g.PrimaryElement.ScreenLineEnd!.Value - g.PrimaryElement.ScreenLineStart!.Value).Normalize();
            var best = frame.SheetMmToModelFeet(2);
            foreach (var other in result)
            {
                if (other == g) continue;
                var parallel = (other.PrimaryElement.ScreenLineEnd!.Value - other.PrimaryElement.ScreenLineStart!.Value).Normalize();
                if (Math.Abs(axis.Dot(parallel)) < .99) continue;
                var delta = g.BranchAnchors[0] - other.BranchAnchors[0];
                if (Math.Abs(delta.Dot(axis)) > frame.SheetMmToModelFeet(3)) continue;
                var normal = delta - axis * delta.Dot(axis);
                if (normal.Length < 1e-5 || normal.Length >= best) continue;
                best = normal.Length;
                g.Outward = normal.Normalize();
            }
        }
        return result;

        bool EndsInDrop(PipePort start)
        {
            var visited = new HashSet<long>();
            var pending = new Queue<PipePort>();
            pending.Enqueue(start);
            while (pending.TryDequeue(out var incoming))
            {
                if (!visited.Add(incoming.Pipe)) continue;
                foreach (var exit in index[incoming.Pipe])
                {
                    if (ReferenceEquals(incoming, exit) || exit.Outlet) continue;
                    if (exit.Terminal && exit.Neighbors.Count == 0) return true;
                    foreach (var neighbor in exit.Neighbors)
                        if (pipes.TryGetValue(neighbor, out var connected) && connected.IsVertical)
                            foreach (var target in index[neighbor].Where(p => p.Neighbors.Contains(exit.Pipe)))
                                pending.Enqueue(target);
                }
            }
            return false;
        }
    }
}
