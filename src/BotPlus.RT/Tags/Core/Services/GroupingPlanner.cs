using BotPlus.RT.Tags.Core.Geometry;
using BotPlus.RT.Tags.Core.Models;

namespace BotPlus.RT.Tags.Core.Services;

/// <summary>
/// Represents a single tagging target (one element, or multiple clustered elements for MultiLeaderGroup).
/// </summary>
public sealed class TagTargetGroup
{
    public required TaggingRule Rule { get; init; }
    public required ElementDescriptor PrimaryElement { get; init; }
    public required List<ElementDescriptor> Elements { get; init; }
    internal Vec2? Outward { get; set; }
    public IReadOnlyList<Vec2> BranchAnchors { get; init; } = [];
    internal IReadOnlyList<Vec2> SharedAnchors { get; init; } = [];
    public string? GroupingKey { get; init; }
}

/// <summary>
/// Groups candidate elements according to rule DeduplicationMode:
/// - EveryElement
/// - OnePerMarkValuePerView (optionally scoped per room)
/// - MultiLeaderGroup (clusters parallel/identical elements within MultiLeaderRadiusMm,
///   and collapses collinear split trunk segments of the same linear pipe run into one single-leader tag).
/// </summary>
public sealed class GroupingPlanner
{
    public IReadOnlyList<TagTargetGroup> BuildGroups(
        IReadOnlyList<ElementDescriptor> matchedElements,
        TaggingRule rule, ViewCoordinateFrame? frame = null)
    {
        if (matchedElements.Count == 0)
        {
            return Array.Empty<TagTargetGroup>();
        }

        switch (rule.DeduplicationMode)
        {
            case DeduplicationMode.CollectorBranches:
                return Array.Empty<TagTargetGroup>(); // Requires connector topology from the view.
            case DeduplicationMode.OnePerMarkValuePerView:
                return BuildUniqueValueGroups(matchedElements, rule);

            case DeduplicationMode.MultiLeaderGroup:
                return BuildMultiLeaderGroups(matchedElements, rule, frame);

            case DeduplicationMode.OnePerRiserColumn:
                return BuildOnePerRiserColumnGroups(matchedElements, rule);

            case DeduplicationMode.EveryElement:
            default:
                return matchedElements
                    .Select(e => new TagTargetGroup
                    {
                        Rule = rule,
                        PrimaryElement = e,
                        Elements = new List<ElementDescriptor> { e }
                    })
                    .ToList();
        }
    }

    private static List<TagTargetGroup> BuildUniqueValueGroups(
        IReadOnlyList<ElementDescriptor> elements,
        TaggingRule rule)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<TagTargetGroup>();

        var ordered = elements
            .OrderByDescending(e => e.VisibleLengthMm)
            .ThenBy(e => e.ElementId);

        foreach (var element in ordered)
        {
            var key = ResolveGroupingKey(element, rule);
            if (string.IsNullOrWhiteSpace(key))
            {
                result.Add(new TagTargetGroup
                {
                    Rule = rule,
                    PrimaryElement = element,
                    Elements = new List<ElementDescriptor> { element }
                });
                continue;
            }

            if (seen.Add(key))
            {
                result.Add(new TagTargetGroup
                {
                    Rule = rule,
                    PrimaryElement = element,
                    Elements = new List<ElementDescriptor> { element },
                    GroupingKey = key
                });
            }
        }

        return result;
    }

    private static List<TagTargetGroup> BuildMultiLeaderGroups(
        IReadOnlyList<ElementDescriptor> elements,
        TaggingRule rule, ViewCoordinateFrame? frame)
    {
        var radiusFeet = UnitConvert.MmToFeet(Math.Max(50.0, rule.MultiLeaderRadiusMm));
        Vec2 Tip(ElementDescriptor element, Vec2 anchor)
        {
            if (frame != null) return element.BranchAnchor(anchor, frame, rule.AnchorAtTerminalEnd);
            if (rule.AnchorAtTerminalEnd && element.ScreenTerminalEndPoint is Vec2 end) return end;
            if (!element.IsLinear || element.IsVertical || element.ScreenLineStart is not Vec2 a ||
                element.ScreenLineEnd is not Vec2 b || a.DistanceTo(b) < 1e-5) return element.ScreenAnchorPoint;
            var axis = b - a;
            return a + axis * Math.Clamp((anchor - a).Dot(axis) / axis.Dot(axis), 0, 1);
        }

        var maxSpan = Math.Min(radiusFeet, frame?.SheetMmToModelFeet(10) ?? radiusFeet);
        var collinearRunMergeFeet = UnitConvert.MmToFeet(12000.0);
        var collinearLateralTolFeet = UnitConvert.MmToFeet(10.0);

        var assigned = new HashSet<int>();
        var result = new List<TagTargetGroup>();

        // Prefer longest linear runs first so the representative tag anchors on the main trunk
        var ordered = elements
            .OrderByDescending(e => e.VisibleLengthMm)
            .ThenByDescending(e => e.ScreenAnchorPoint.Y)
            .ThenBy(e => e.ScreenAnchorPoint.X)
            .ThenBy(e => e.ElementId)
            .ToList();

        var keys = ordered.Select(e => ResolveGroupingKey(e, rule)).ToArray();
        var buckets = Enumerable.Range(0, ordered.Count)
            .ToLookup(i => keys[i], StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < ordered.Count; i++)
        {
            if (assigned.Contains(i))
            {
                continue;
            }

            var seed = ordered[i];
            var seedKey = keys[i];
            var leaderElements = new List<ElementDescriptor> { seed };
            var anchors = rule.AnchorAtTerminalEnd
                ? new List<Vec2> { seed.ScreenTerminalEndPoint ?? seed.ScreenAnchorPoint }
                : new List<Vec2> { seed.ScreenAnchorPoint };
            if (!rule.AnchorAtTerminalEnd) anchors.AddRange(seed.AlternativeScreenAnchors);
            assigned.Add(i);

            if (!string.IsNullOrWhiteSpace(seedKey))
            {
                foreach (var j in buckets[seedKey])
                {
                    if (assigned.Contains(j))
                    {
                        continue;
                    }

                    var candidate = ordered[j];
                    if (seed.LinkInstanceId != candidate.LinkInstanceId ||
                        !string.Equals(seed.SystemName.Trim(), candidate.SystemName.Trim(), StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (seed.IsLinear && candidate.IsLinear)
                    {
                        if (seed.IsVertical != candidate.IsVertical) continue;
                        if (seed.ModelLineStart is Vec3 a && seed.ModelLineEnd is Vec3 b &&
                            candidate.ModelLineStart is Vec3 c && candidate.ModelLineEnd is Vec3 d)
                        {
                            var axis = (b - a).Normalize();
                            if (Math.Abs(axis.Dot((d - c).Normalize())) < 0.995) continue;
                            var delta = c - a;
                            if ((delta - axis * delta.Dot(axis)).Length > radiusFeet) continue;
                        }
                        else if (seed.ScreenLineStart is Vec2 s0 && seed.ScreenLineEnd is Vec2 s1 &&
                                 candidate.ScreenLineStart is Vec2 t0 && candidate.ScreenLineEnd is Vec2 t1 &&
                                 Math.Abs((s1 - s0).Normalize().Dot((t1 - t0).Normalize())) < 0.995)
                            continue;
                    }

                    // 1. If both are collinear horizontal segments of the same continuous trunk (split by tees),
                    // suppress duplicate tag WITHOUT adding extra redundant leaders
                    if (AreCollinearTrunkSegments(seed, candidate, collinearLateralTolFeet, collinearRunMergeFeet))
                    {
                        assigned.Add(j);
                        continue;
                    }

                    // 2. Attach as extra leader if points/anchors are within MultiLeaderRadiusMm
                    //    OR if two parallel horizontal pipes run side-by-side within MultiLeaderRadiusMm
                    var dist = seed.ModelAnchorPoint.DistanceTo(candidate.ModelAnchorPoint);
                    if (dist <= radiusFeet || AreParallelAdjacentRuns(seed, candidate, radiusFeet))
                    {
                        // Overlap of long parallel runs does not guarantee nearby leader ends.
                        // Retain only slides that work for every pair, including secondary tips.
                        var compatible = anchors.Where(anchor =>
                        {
                            var tip = Tip(candidate, anchor);
                            return anchor.DistanceTo(tip) <= maxSpan &&
                                leaderElements.Skip(1).All(other => Tip(other, anchor).DistanceTo(tip) <= maxSpan);
                        }).ToList();
                        if (compatible.Count == 0) continue;
                        anchors = compatible;
                        leaderElements.Add(candidate);
                        assigned.Add(j);
                    }
                }
            }

            result.Add(new TagTargetGroup
            {
                Rule = rule,
                PrimaryElement = seed,
                Elements = leaderElements,
                SharedAnchors = leaderElements.Count > 1 ? anchors : [],
                GroupingKey = seedKey
            });
        }

        return result;
    }

    /// <summary>
    /// Groups stacked vertical riser segments sharing the same XY shaft column (within 250 mm)
    /// and picks the bottom-most segment so a multi-story riser receives one riser tag at its base.
    /// </summary>
    private static List<TagTargetGroup> BuildOnePerRiserColumnGroups(
        IReadOnlyList<ElementDescriptor> elements,
        TaggingRule rule)
    {
        var columnRadiusFeet = UnitConvert.MmToFeet(rule.Id == "vk-water-plan-risers" ? 10.0 : 250.0);
        var ordered = elements
            .OrderBy(e => e.ModelAnchorPoint.Z)
            .ThenBy(e => e.ElementId)
            .ToList();

        var keys = ordered.Select(e => ResolveGroupingKey(e, rule)).ToArray();
        var assigned = new HashSet<int>();
        var result = new List<TagTargetGroup>();

        for (var i = 0; i < ordered.Count; i++)
        {
            if (assigned.Contains(i))
            {
                continue;
            }

            var seed = ordered[i];
            var seedKey = keys[i];
            assigned.Add(i);

            for (var j = i + 1; j < ordered.Count; j++)
            {
                if (assigned.Contains(j))
                {
                    continue;
                }

                var candidate = ordered[j];
                var dx = candidate.ModelAnchorPoint.X - seed.ModelAnchorPoint.X;
                var dy = candidate.ModelAnchorPoint.Y - seed.ModelAnchorPoint.Y;
                var xyDist = Math.Sqrt(dx * dx + dy * dy);
                if (xyDist > columnRadiusFeet)
                {
                    continue;
                }

                if (seed.LinkInstanceId != candidate.LinkInstanceId ||
                    !string.Equals(seed.SystemName.Trim(), candidate.SystemName.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(seedKey, keys[j], StringComparison.OrdinalIgnoreCase))
                    continue;

                assigned.Add(j);
            }

            result.Add(new TagTargetGroup
            {
                Rule = rule,
                PrimaryElement = seed,
                Elements = new List<ElementDescriptor> { seed },
                GroupingKey = seedKey
            });
        }

        return result;
    }

    private static bool AreCollinearTrunkSegments(
        ElementDescriptor a,
        ElementDescriptor b,
        double lateralTolFeet,
        double maxGapFeet)
    {
        if (!a.IsLinear || a.IsVertical || !b.IsLinear || b.IsVertical ||
            !a.ScreenLineStart.HasValue || !a.ScreenLineEnd.HasValue ||
            !b.ScreenLineStart.HasValue || !b.ScreenLineEnd.HasValue)
        {
            return false;
        }

        var dirA = (a.ScreenLineEnd.Value - a.ScreenLineStart.Value).Normalize();
        var dirB = (b.ScreenLineEnd.Value - b.ScreenLineStart.Value).Normalize();
        if (dirA.Length < 1e-6 || dirB.Length < 1e-6)
        {
            return false;
        }

        // Screen coincidence alone cannot prove that two storeys share one run.
        if (a.ModelLineStart is Vec3 start && a.ModelLineEnd is Vec3 end &&
            b.ModelLineStart is Vec3 bStart && b.ModelLineEnd is Vec3 bEnd)
        {
            var axis = (end - start).Normalize();
            double Offset(Vec3 delta) => (delta - axis * delta.Dot(axis)).Length;
            if (Offset(bStart - start) > lateralTolFeet || Offset(bEnd - start) > lateralTolFeet)
                return false;
            var p = (bStart - start).Dot(axis);
            var q = (bEnd - start).Dot(axis);
            var gap = Math.Max(Math.Min(p, q) - (end - start).Length, -Math.Max(p, q));
            if (gap > UnitConvert.MmToFeet(500)) return false;
        }

        // Parallel directions (dot close to +-1)
        if (Math.Abs(dirA.Dot(dirB)) < 0.999)
        {
            return false;
        }

        // Perpendicular distance between the two infinite lines in screen XY
        var diff = b.ScreenAnchorPoint - a.ScreenAnchorPoint;
        var perpDist = Math.Abs(diff.X * (-dirA.Y) + diff.Y * dirA.X);
        if (perpDist > lateralTolFeet)
        {
            return false;
        }

        return a.ScreenAnchorPoint.DistanceTo(b.ScreenAnchorPoint) <= maxGapFeet;
    }

    private static bool AreParallelAdjacentRuns(
        ElementDescriptor a,
        ElementDescriptor b,
        double maxLateralDistFeet)
    {
        if (!a.IsLinear || a.IsVertical || !b.IsLinear || b.IsVertical ||
            !a.ScreenLineStart.HasValue || !a.ScreenLineEnd.HasValue ||
            !b.ScreenLineStart.HasValue || !b.ScreenLineEnd.HasValue)
        {
            return false;
        }

        var dirA = (a.ScreenLineEnd.Value - a.ScreenLineStart.Value).Normalize();
        var dirB = (b.ScreenLineEnd.Value - b.ScreenLineStart.Value).Normalize();
        if (dirA.Length < 1e-6 || dirB.Length < 1e-6)
        {
            return false;
        }

        if (Math.Abs(dirA.Dot(dirB)) < 0.96)
        {
            return false;
        }

        var diff = b.ScreenAnchorPoint - a.ScreenAnchorPoint;
        var perpDist = Math.Abs(diff.X * (-dirA.Y) + diff.Y * dirA.X);
        if (perpDist > maxLateralDistFeet)
        {
            return false;
        }

        // Check longitudinal overlap along axis dirA (with small radius tolerance)
        var a0 = a.ScreenLineStart.Value.Dot(dirA);
        var a1 = a.ScreenLineEnd.Value.Dot(dirA);
        var aMin = Math.Min(a0, a1);
        var aMax = Math.Max(a0, a1);

        var b0 = b.ScreenLineStart.Value.Dot(dirA);
        var b1 = b.ScreenLineEnd.Value.Dot(dirA);
        var bMin = Math.Min(b0, b1);
        var bMax = Math.Max(b0, b1);

        return bMax >= aMin - maxLateralDistFeet && bMin <= aMax + maxLateralDistFeet;
    }

    private static string ResolveGroupingKey(ElementDescriptor element, TaggingRule rule)
    {
        var rawParamSpec = string.IsNullOrWhiteSpace(rule.GroupingParameterName)
            ? "ADSK_Марка"
            : rule.GroupingParameterName;

        var paramNames = rawParamSpec.Split(new[] { ',', '+' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var keyParts = new List<string>();

        foreach (var paramName in paramNames)
        {
            string? part = null;
            if (element.TryGetParameterValue(paramName, ParameterScope.InstanceOrType, out _, out var v))
            {
                part = v?.Trim();
            }
            if (string.IsNullOrWhiteSpace(part) &&
                (paramName.Equals("Имя системы", StringComparison.OrdinalIgnoreCase) ||
                 paramName.Equals("Сокращение для системы", StringComparison.OrdinalIgnoreCase)) &&
                element.TryGetParameterValue("Имя системы", ParameterScope.InstanceOrType, out _, out var system))
                part = system?.Trim();

            if (string.IsNullOrWhiteSpace(part) &&
                (paramName.Equals("Имя системы", StringComparison.OrdinalIgnoreCase) ||
                 paramName.Equals("Сокращение для системы", StringComparison.OrdinalIgnoreCase)) &&
                     !string.IsNullOrWhiteSpace(element.SystemName))
            {
                part = element.SystemName.Trim();
            }

            if (string.IsNullOrWhiteSpace(part) && rule.DeduplicationMode == DeduplicationMode.MultiLeaderGroup &&
                (paramName.Equals("Размер", StringComparison.OrdinalIgnoreCase) ||
                 paramName.Equals("Имя системы", StringComparison.OrdinalIgnoreCase) ||
                 paramName.Equals("Сокращение для системы", StringComparison.OrdinalIgnoreCase)))
                return string.Empty;

            if (!string.IsNullOrWhiteSpace(part) &&
                !keyParts.Contains(part, StringComparer.OrdinalIgnoreCase))
            {
                keyParts.Add(part);
            }
        }

        if (keyParts.Count == 0)
        {
            return string.Empty;
        }

        var value = string.Join("|", keyParts);
        if (rule.ScopeDeduplicationByRoom && !string.IsNullOrWhiteSpace(element.RoomKey))
        {
            return $"{element.RoomKey}::{value}";
        }

        return value;
    }
}
