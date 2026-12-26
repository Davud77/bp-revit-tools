using BotPlus.RT.Tags.Core.Geometry;

namespace BotPlus.RT.Tags.Core.Services;

// All lengths are in the projected frame, including the scale conversion for one paper mm.
internal sealed record CompactTag(long Id, long Host, Vec2 Tip, Vec2 Knee, Vec2 Head, Rect2D Box)
{
    internal Segment2D Leg => new(Tip, Knee);
    internal Segment2D Shoulder => new(Knee, Head);
    internal bool Hits(Segment2D line) =>
        line.IntersectsRect(Box) || Leg.ConflictsWith(line) || Shoulder.ConflictsWith(line);

    internal bool Overlaps(CompactTag other, double margin) =>
        Box.Inflate(margin).Intersects(other.Box) || Hits(other.Leg) || Hits(other.Shoulder)
        || Leg.IntersectsRect(other.Box) || Shoulder.IntersectsRect(other.Box);
}

internal sealed class CompactTagLayout(double mm, Rect2D? crop, IReadOnlyList<ObstacleRect> obstacles,
    IReadOnlyList<ModelCurveObstacle> curves, IReadOnlyList<Segment2D> leaders, SectionVolume? section = null,
    bool shorten = true, bool resolveCrossings = true, double minMm = 8, double maxMm = 15)
{
    internal bool Blocked(CompactTag tag, IEnumerable<CompactTag> neighbors, CompactTag? prior = null)
    {
        if (section != null && (!section.Inside(tag.Box) || !section.Inside(tag.Knee) || !section.Inside(tag.Tip))) return true;
        if (crop is Rect2D bounds && (!bounds.ContainsRect(tag.Box) || !bounds.Contains(tag.Knee))) return true;
        return HasConflict(tag, neighbors, prior);
    }

    internal bool HasConflict(CompactTag tag, IEnumerable<CompactTag> neighbors, CompactTag? prior = null)
    {
        var padded = tag.Box.Inflate(0.6 * mm);
        foreach (var other in neighbors)
            if (tag.Id != other.Id && tag.Overlaps(other, 0.8 * mm)) return true;
        foreach (var line in leaders)
            if (tag.Hits(line)) return true;
        foreach (var obstacle in obstacles)
        {
            if (padded.Intersects(obstacle.ScreenRect) || tag.Shoulder.IntersectsRect(obstacle.ScreenRect)) return true;
            if (obstacle.ElementId != tag.Host && tag.Leg.IntersectsRect(obstacle.ScreenRect)) return true;
        }
        foreach (var curve in curves)
        {
            if (curve.Segment.IntersectsRect(padded.Inflate(curve.HalfWidthFeet)) ||
                tag.Shoulder.ConflictsWith(curve.Segment)) return true;
            if (curve.ElementId != tag.Host && tag.Leg.ConflictsWith(curve.Segment) &&
                (prior == null || !prior.Leg.ConflictsWith(curve.Segment))) return true;
        }
        return false;
    }

    // Include both bounds even for fractional millimetres. Limit work for very wide ranges.
    private IEnumerable<double> Range(double upper)
    {
        upper = Math.Min(upper, maxMm);
        if (upper < minMm) yield break;
        var step = Math.Max(1, (upper - minMm) / 100);
        for (int i = 0; i < 100 && minMm + i * step < upper - 1e-8; i++)
            yield return minMm + i * step;
        yield return upper;
    }

    internal CompactTag? Find(CompactTag original, IEnumerable<CompactTag> neighbors)
    {
        if (!shorten && (!resolveCrossings || !HasConflict(original, neighbors))) return null;
        if (!resolveCrossings)
        {
            // Translate the head and elbow together along the original leader.
            var direction = (original.Knee - original.Tip).Normalize();
            foreach (var length in Range(original.Leg.Length / mm - 1e-6))
            {
                var shift = direction * (length * mm - original.Leg.Length);
                var closer = original with { Knee = original.Knee + shift, Head = original.Head + shift,
                    Box = original.Box.Translate(shift) };
                if (!Blocked(closer, neighbors, original)) return closer;
            }
            return null;
        }
        var options = Candidates(original, Blocked(original, neighbors));
        CompactTag? fallback = null;
        foreach (var option in options)
        {
            if (!Blocked(option, neighbors)) return option;
            // In a dense bundle the tip may already be behind another pipe. Never
            // introduce a new crossing or cover a pipe with a label.
            if (shorten && fallback == null && option.Leg.Length + 0.5 * mm < original.Leg.Length &&
                !Blocked(option, neighbors, original)) fallback = option;
        }
        return fallback;
    }

    // Each tag may be sitting on the only clear path available to the other.
    // Test both final positions together, excluding only their two old positions.
    internal (CompactTag A, CompactTag B)? FindPair(CompactTag a, CompactTag b, IEnumerable<CompactTag> neighbors)
    {
        if (!resolveCrossings || !a.Leg.ConflictsWith(b.Leg)) return null;
        var rest = neighbors.Where(t => t.Id != a.Id && t.Id != b.Id).ToArray();
        var left = Candidates(a, true).Where(t => !Blocked(t, rest)).Take(64).ToArray();
        if (left.Length == 0) return null;
        var right = Candidates(b, true).Where(t => !Blocked(t, rest)).Take(64).ToArray();
        (CompactTag A, CompactTag B)? best = null;
        var limit = double.PositiveInfinity;
        foreach (var first in left)
        foreach (var second in right)
        {
            var length = shorten ? first.Leg.Length + second.Leg.Length
                : Math.Abs(first.Leg.Length - a.Leg.Length) + Math.Abs(second.Leg.Length - b.Leg.Length);
            if (length >= limit || first.Overlaps(second, 0.8 * mm)) continue;
            best = (first, second);
            limit = length;
        }
        return best;
    }

    private IEnumerable<CompactTag> Candidates(CompactTag original, bool blocked)
    {
        var oldLength = original.Leg.Length / mm;
        if (!blocked && oldLength <= minMm + 1e-6) yield break;
        var dx = original.Knee.X - original.Tip.X;
        var dy = original.Knee.Y - original.Tip.Y;
        var sx = original.Box.Center.X < original.Tip.X ? -1 : 1;
        var sy = dy < 0 ? -1 : 1;
        var current = Math.Atan2(Math.Abs(dy), Math.Abs(dx)) * 180 / Math.PI;
        var angles = new[] { current, 45, 60, 30, 75, 15 }.Where(x => x >= 15 && x <= 75).Distinct().ToArray();
        var maxLength = blocked ? maxMm : oldLength - 1e-6;
        var gap = Math.Clamp(Math.Max(original.Knee.X - original.Box.MaxX,
            original.Box.MinX - original.Knee.X), mm, 2 * mm);
        IEnumerable<double> Lengths()
        {
            if (!shorten)
            {
                yield return oldLength;
                for (int step = 1; step <= 3; step++) yield return oldLength + step;
                yield break;
            }
            foreach (var length in Range(maxLength)) yield return length;
        }
        foreach (var length in Lengths())
        foreach (var side in new[] { sx, -sx })
        foreach (var vertical in new[] { sy, -sy })
        foreach (var degrees in angles)
        {
            var angle = degrees * Math.PI / 180;
            var knee = original.Tip + new Vec2(side * Math.Cos(angle), vertical * Math.Sin(angle)) * (length * mm);
            var edge = side > 0 ? original.Box.MinX : original.Box.MaxX;
            var shift = new Vec2(knee.X + side * gap - edge, knee.Y - original.Head.Y);
            var candidate = original with { Knee = knee, Head = new Vec2(original.Head.X + shift.X, knee.Y), Box = original.Box.Translate(shift) };
            yield return candidate;
        }
    }
}
