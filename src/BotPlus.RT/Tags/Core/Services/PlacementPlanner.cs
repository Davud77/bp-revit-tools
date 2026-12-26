using BotPlus.RT.Tags.Core.Geometry;
using BotPlus.RT.Tags.Core.Models;

namespace BotPlus.RT.Tags.Core.Services;

/// <summary>
/// Generates ordered candidate positions for tags across Plan, 3D/Axonometric, and Section/Detail views.
/// </summary>
public sealed class PlacementPlanner
{
    private readonly ShelfSizingService _shelfSizing;

    public PlacementPlanner(ShelfSizingService shelfSizing)
    {
        _shelfSizing = shelfSizing;
    }

    /// <summary>
    /// Builds candidate placements for a single target group on Plan or 3D Axonometric views.
    /// </summary>
    public List<PlacementCandidate> BuildCandidates(
        TagTargetGroup group,
        ViewCategoryKind viewKind,
        ViewCoordinateFrame frame,
        ProfileGeometrySettings settings,
        int ladderSlotIndex = 0)
        => EnumerateCandidates(group, viewKind, frame, settings, ladderSlotIndex).ToList();

    public IEnumerable<PlacementCandidate> EnumerateCandidates(
        TagTargetGroup group,
        ViewCategoryKind viewKind,
        ViewCoordinateFrame frame,
        ProfileGeometrySettings settings,
        int ladderSlotIndex = 0)
    {
        var shelfFeet = frame.SheetMmToModelFeet(ShelfWidthMm(group));
        var tagHeightFeet = frame.SheetMmToModelFeet(EstimateHeight(group));

        return EnumerateSized(group, viewKind, frame, settings, shelfFeet, tagHeightFeet, ladderSlotIndex);
    }

    private double ShelfWidthMm(TagTargetGroup group)
    {
        var rule = group.Rule;

        var shelfMm = rule.AutoShelfMode is AutoShelfMode.ByTypeName or AutoShelfMode.ByInstanceParameter
            ? _shelfSizing.ComputeTargetStep5ShelfSheetMm(group.PrimaryElement, rule)
            : _shelfSizing.ComputeRequiredShelfSheetMm(group.PrimaryElement, rule);
        if (rule.AutoShelfMode != AutoShelfMode.ByTypeName)
        {
            var typeShelfMm = ShelfSizingService.ParseShelfLengthFromTypeName(rule.TagTypeName);
            if (typeShelfMm.HasValue)
            {
                shelfMm = Math.Max(shelfMm, typeShelfMm.Value);
            }
        }
        return shelfMm;
    }

    private static IEnumerable<PlacementCandidate> EnumerateSized(
        TagTargetGroup group, ViewCategoryKind viewKind, ViewCoordinateFrame frame,
        ProfileGeometrySettings settings, double shelfFeet, double tagHeightFeet, int ladderSlotIndex)
    {
        var rule = group.Rule;
        if (!rule.HasLeader)
        {
            foreach (var placement in BuildLeaderlessCandidates(group, frame, settings, shelfFeet, tagHeightFeet))
                yield return placement;
            yield break;
        }

        var baseAngle = rule.LeaderAngleDegrees
                        ?? (viewKind == ViewCategoryKind.Axonometric3D
                            ? settings.AxoLeaderAngleDegrees
                            : settings.PlanLeaderAngleDegrees);

        var baseLengthMm = rule.LeaderLengthSheetMm
                           ?? (viewKind == ViewCategoryKind.Axonometric3D
                               ? settings.AxoLeaderLengthSheetMm
                               : settings.PlanLeaderLengthSheetMm);

        // In 3D axonometric views, apply staircase/ladder offset for clustered elements
        if (viewKind == ViewCategoryKind.Axonometric3D && ladderSlotIndex > 0)
        {
            baseLengthMm += ladderSlotIndex * settings.AxoLadderStepSheetMm;
        }

        var sectors = rule.PreferredSectors is { Count: > 0 }
            ? rule.PreferredSectors
            : (viewKind == ViewCategoryKind.Axonometric3D
                ? BuildAxonometricSectorOrder(settings.SectorSearchOrder)
                : (settings.SectorSearchOrder.Count > 0
                    ? settings.SectorSearchOrder
                    : new List<PlacementSector>
                    {
                        PlacementSector.RightUp,
                        PlacementSector.LeftUp,
                        PlacementSector.RightDown,
                        PlacementSector.LeftDown
                    }));

        var maxIter = Math.Max(0, group.Rule.MaxExtensionIterations ?? settings.MaxExtensionIterations);

        var anchorsToTry = BuildAnchorOrder(group);
        var anglesToTry = viewKind == ViewCategoryKind.Plan
            ? BuildPlanAngleVariations(baseAngle)
            : new[] { baseAngle, 45.0 }.Distinct().ToArray();

        if (viewKind == ViewCategoryKind.Plan && group.BranchAnchors.Count > 0)
            anglesToTry = anglesToTry.Concat(new[] { 15d, 26, 38, 51, 65, 78, 84 }).Distinct().ToArray();

        // First try compact leaders at midpoint and slide positions along linear elements before stretching out
        for (var iter = 0; iter <= maxIter; iter++)
        {
            var leaderLengthFeet = frame.SheetMmToModelFeet(baseLengthMm + iter * (group.Rule.ExtensionStepSheetMm ?? settings.ExtensionStepSheetMm));

            for (var slideIdx = 0; slideIdx < anchorsToTry.Count; slideIdx++)
            {
                var anchorPt = anchorsToTry[slideIdx];
                foreach (var angle in anglesToTry)
                {
                    foreach (var sector in sectors)
                    {
                        yield return CreateLeaderCandidate(
                            anchorPt,
                            sector,
                            angle,
                            leaderLengthFeet,
                            shelfFeet,
                            tagHeightFeet,
                            iter,
                            slideIdx);
                    }
                }
            }
        }
    }

    private double EstimateHeight(TagTargetGroup group)
    {
        var lines = _shelfSizing.BuildPreviewText(group.PrimaryElement, group.Rule).Count(c => c == '\n') + 1;
        return Math.Max(Math.Max(3.5, group.Rule.FontHeightMm * 1.4) * lines, group.Rule.EstimatedTagHeightSheetMm);
    }

    private static Vec2 GetEffectiveAnchor(TagTargetGroup group) =>
        group.SharedAnchors.Count > 0 ? group.SharedAnchors[0] :
        group.BranchAnchors.Count > 0 ? group.BranchAnchors[0] :
        group.Rule.AnchorAtTerminalEnd && group.PrimaryElement.ScreenTerminalEndPoint.HasValue
            ? group.PrimaryElement.ScreenTerminalEndPoint.Value
            : group.PrimaryElement.ScreenAnchorPoint;

    private static List<Vec2> BuildAnchorOrder(TagTargetGroup group)
    {
        var anchor = GetEffectiveAnchor(group);
        var list = new List<Vec2> { anchor };
        if (group.SharedAnchors.Count > 0) return group.SharedAnchors.ToList();
        if (group.BranchAnchors.Count > 0) return group.BranchAnchors.ToList();
        if (group.Rule.AnchorAtTerminalEnd)
        {
            return list;
        }
        foreach (var alt in group.PrimaryElement.AlternativeScreenAnchors)
        {
            if (list.All(existing => existing.DistanceTo(alt) > 1e-4))
            {
                list.Add(alt);
            }
        }
        return list;
    }

    private static double[] BuildPlanAngleVariations(double baseAngle)
    {
        var list = new List<double> { baseAngle };
        foreach (var alt in new[] { 45.0, 58.0, 32.0, 72.0, 20.0, 8.0 })
        {
            if (list.All(existing => Math.Abs(alt - existing) > 4.0))
            {
                list.Add(alt);
            }
        }
        return list.ToArray();
    }

    /// <summary>
    /// Builds candidate placements for Section / Detail views, prioritizing vertical columns
    /// outside the left and right bounds of the detail/CropBox with uniform vertical step Δ.
    /// </summary>
    public Dictionary<TagTargetGroup, List<PlacementCandidate>> BuildSectionOrDetailLayout(
        IReadOnlyList<TagTargetGroup> groups,
        Rect2D nodeBoundsScreen,
        ViewCoordinateFrame frame,
        ProfileGeometrySettings settings)
    {
        var result = new Dictionary<TagTargetGroup, List<PlacementCandidate>>();
        if (groups.Count == 0)
        {
            return result;
        }

        var centerX = nodeBoundsScreen.Center.X;
        var colOffsetFeet = frame.SheetMmToModelFeet(settings.SectionColumnOffsetSheetMm);

        var leftGroups = groups
            .Where(g => !g.Rule.HasLeader || g.PrimaryElement.ScreenAnchorPoint.X < centerX)
            .OrderByDescending(g => g.PrimaryElement.ScreenAnchorPoint.Y)
            .ToList();

        var rightGroups = groups
            .Where(g => g.Rule.HasLeader && g.PrimaryElement.ScreenAnchorPoint.X >= centerX)
            .OrderByDescending(g => g.PrimaryElement.ScreenAnchorPoint.Y)
            .ToList();

        AssignColumnCandidates(leftGroups, isLeft: true, nodeBoundsScreen.MinX - colOffsetFeet, frame, settings, result);
        AssignColumnCandidates(rightGroups, isLeft: false, nodeBoundsScreen.MaxX + colOffsetFeet, frame, settings, result);

        return result;
    }

    /// <summary>
    /// Computes deterministic ladder slot indices for Axonometric 3D views so elements along
    /// the same vertical riser or tight horizontal cluster form a clean staircase ("лесенка").
    /// </summary>
    public Dictionary<TagTargetGroup, int> ComputeAxonometricLadderSlots(
        IReadOnlyList<TagTargetGroup> groups,
        ViewCoordinateFrame frame)
    {
        var slots = new Dictionary<TagTargetGroup, int>();
        // Only stagger when elements are tightly clustered (<5.5 mm on sheet, e.g. parallel pipe bundle),
        // NOT across separate building floors (15-30 mm apart).
        var tightClusterFeet = frame.SheetMmToModelFeet(5.5);

        var ordered = groups
            .OrderByDescending(g => g.PrimaryElement.ScreenAnchorPoint.Y)
            .ThenBy(g => g.PrimaryElement.ScreenAnchorPoint.X)
            .ToList();

        var assignedAnchors = new List<Vec2>();
        foreach (var group in ordered)
        {
            var p = group.PrimaryElement.ScreenAnchorPoint;
            var nearbyCount = Math.Min(4, assignedAnchors.Count(a => a.DistanceTo(p) < tightClusterFeet));
            slots[group] = nearbyCount;
            assignedAnchors.Add(p);
        }

        return slots;
    }

    /// <summary>
    /// Recomputes candidates using an actual measured Revit BoundingBox size after initial regeneration.
    /// </summary>
    public List<PlacementCandidate> RebuildCandidatesWithMeasuredSize(
        TagTargetGroup group,
        ViewCategoryKind viewKind,
        ViewCoordinateFrame frame,
        ProfileGeometrySettings settings,
        double measuredWidthFeet,
        double measuredHeightFeet,
        int ladderSlotIndex = 0)
        => EnumerateSized(group, viewKind, frame, settings, measuredWidthFeet, measuredHeightFeet, ladderSlotIndex).ToList();

    private void AssignColumnCandidates(
        List<TagTargetGroup> sideGroups,
        bool isLeft,
        double columnEdgeX,
        ViewCoordinateFrame frame,
        ProfileGeometrySettings settings,
        Dictionary<TagTargetGroup, List<PlacementCandidate>> output)
    {
        double? previousRowY = null;
        double previousHeight = 0;

        foreach (var group in sideGroups)
        {
            if (!group.Rule.HasLeader)
            {
                var shelfMm = ShelfWidthMm(group);
                output[group] = BuildLeaderlessCandidates(
                    group,
                    frame,
                    settings,
                    frame.SheetMmToModelFeet(shelfMm),
                    frame.SheetMmToModelFeet(EstimateHeight(group)));
                continue;
            }

            var anchor = GetEffectiveAnchor(group);
            var shelfWidthFeet = frame.SheetMmToModelFeet(ShelfWidthMm(group));
            var tagHeightFeet = frame.SheetMmToModelFeet(EstimateHeight(group));

            // Maintain top-to-bottom monotonic spacing with minimum step Δ so leaders never cross
            var desiredY = anchor.Y;
            var stepYFeet = frame.SheetMmToModelFeet(group.Rule.SectionVerticalStepSheetMm ?? settings.SectionVerticalStepSheetMm);
            var spacing = Math.Max(stepYFeet, (previousHeight + tagHeightFeet) / 2 +
                frame.SheetMmToModelFeet(group.Rule.CollisionBufferSheetMm ?? settings.CollisionBufferSheetMm));
            previousHeight = tagHeightFeet;
            if (previousRowY.HasValue && desiredY > previousRowY.Value - spacing)
            {
                desiredY = previousRowY.Value - spacing;
            }
            previousRowY = desiredY;

            var candidates = new List<PlacementCandidate>();
            var maxIter = Math.Max(0, group.Rule.MaxExtensionIterations ?? settings.MaxExtensionIterations);

            for (var iter = 0; iter <= maxIter; iter++)
            {
                var extraX = frame.SheetMmToModelFeet(iter * (group.Rule.ExtensionStepSheetMm ?? settings.ExtensionStepSheetMm));
                var elbowX = isLeft ? columnEdgeX - extraX : columnEdgeX + extraX;
                var elbow = new Vec2(elbowX, desiredY);
                var headCenterX = isLeft ? elbowX - shelfWidthFeet * 0.5 : elbowX + shelfWidthFeet * 0.5;
                var head = new Vec2(headCenterX, desiredY);

                candidates.Add(new PlacementCandidate
                {
                    AnchorScreen = anchor,
                    ElbowScreen = elbow,
                    HeadScreen = head,
                    TagBoxScreen = Rect2D.FromCenterAndSize(head, shelfWidthFeet, tagHeightFeet),
                    IsLeftSide = isLeft,
                    Sector = isLeft ? PlacementSector.LeftUp : PlacementSector.RightUp,
                    ExtensionIteration = iter,
                    LeaderAngleDegrees = 0.0
                });
            }

            output[group] = candidates;
        }
    }

    private static List<PlacementCandidate> BuildLeaderlessCandidates(
        TagTargetGroup group,
        ViewCoordinateFrame frame,
        ProfileGeometrySettings settings,
        double shelfFeet,
        double tagHeightFeet)
    {
        var anchor = GetEffectiveAnchor(group);
        var candidates = new List<PlacementCandidate>();

        // Determine orientation along linear element if applicable
        var isVertical = group.Rule.LeaderlessOrientation == TagOrientationMode.Vertical;
        if (group.Rule.LeaderlessOrientation == TagOrientationMode.AlongElement &&
            group.PrimaryElement.ScreenLineStart.HasValue &&
            group.PrimaryElement.ScreenLineEnd.HasValue)
        {
            var delta = group.PrimaryElement.ScreenLineEnd.Value - group.PrimaryElement.ScreenLineStart.Value;
            if (Math.Abs(delta.Y) > Math.Abs(delta.X) * 1.4)
            {
                isVertical = true;
            }
        }

        var boxWidth = isVertical ? tagHeightFeet : shelfFeet;
        var boxHeight = isVertical ? shelfFeet : tagHeightFeet;

        // Candidate 0: directly centered on element; fallback offsets slightly perpendicular if occupied
        var perp = ComputePerpendicularDirection(group.PrimaryElement);
        var offsetsMm = new[] { 0.0, 3.0, -3.0, 5.5, -5.5 };

        for (var i = 0; i < offsetsMm.Length; i++)
        {
            var pos = anchor + perp * frame.SheetMmToModelFeet(offsetsMm[i]);
            candidates.Add(new PlacementCandidate
            {
                HasLeader = false,
                AnchorScreen = anchor,
                ElbowScreen = pos,
                HeadScreen = pos,
                TagBoxScreen = Rect2D.FromCenterAndSize(pos, boxWidth, boxHeight),
                IsLeftSide = false,
                Sector = PlacementSector.RightUp,
                ExtensionIteration = i
            });
        }

        return candidates;
    }

    private static Vec2 ComputePerpendicularDirection(ElementDescriptor element)
    {
        if (element.ScreenLineStart.HasValue && element.ScreenLineEnd.HasValue)
        {
            var dir = (element.ScreenLineEnd.Value - element.ScreenLineStart.Value).Normalize();
            if (dir.Length > 1e-6)
            {
                return new Vec2(-dir.Y, dir.X);
            }
        }
        return new Vec2(0.0, 1.0);
    }

    private static PlacementCandidate CreateLeaderCandidate(
        Vec2 anchor,
        PlacementSector sector,
        double angleDeg,
        double leaderLengthFeet,
        double shelfWidthFeet,
        double tagHeightFeet,
        int iteration,
        int anchorSlideRank = 0)
    {
        var rad = Math.Clamp(angleDeg, 0.0, 85.0) * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);

        var (sx, sy, isLeft) = sector switch
        {
            PlacementSector.RightUp => (1.0, 1.0, false),
            PlacementSector.LeftUp => (-1.0, 1.0, true),
            PlacementSector.RightDown => (1.0, -1.0, false),
            PlacementSector.LeftDown => (-1.0, -1.0, true),
            _ => (1.0, 1.0, false)
        };

        var elbow = new Vec2(
            anchor.X + sx * cos * leaderLengthFeet,
            anchor.Y + sy * sin * leaderLengthFeet);

        var headCenterX = isLeft
            ? elbow.X - shelfWidthFeet * 0.5
            : elbow.X + shelfWidthFeet * 0.5;

        var head = new Vec2(headCenterX, elbow.Y);

        return new PlacementCandidate
        {
            AnchorScreen = anchor,
            ElbowScreen = elbow,
            HeadScreen = head,
            TagBoxScreen = Rect2D.FromCenterAndSize(head, shelfWidthFeet, tagHeightFeet),
            IsLeftSide = isLeft,
            Sector = sector,
            ExtensionIteration = iteration,
            LeaderAngleDegrees = angleDeg,
            AnchorSlideRank = anchorSlideRank
        };
    }

    private static List<PlacementSector> BuildAxonometricSectorOrder(List<PlacementSector> configured)
    {
        if (configured.Count > 0)
        {
            return configured;
        }
        return new List<PlacementSector>
        {
            PlacementSector.RightUp,
            PlacementSector.LeftUp,
            PlacementSector.RightDown,
            PlacementSector.LeftDown
        };
    }
}
