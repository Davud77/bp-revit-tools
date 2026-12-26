using BotPlus.RT.Tags.Core.Geometry;
using BotPlus.RT.Tags.Core.Models;

namespace BotPlus.RT.Tags.Core.Services;

public enum ObstacleKind
{
    ExistingTag,
    CreatedTag,
    TextNote,
    Dimension,
    Grid,
    ModelElement,
    VerticalRiser
}

public sealed record ObstacleRect(
    long ElementId,
    ObstacleKind Kind,
    Rect2D ScreenRect,
    string Description);

public sealed record ModelCurveObstacle(
    long ElementId,
    Segment2D Segment,
    double HalfWidthFeet,
    string Description);

public sealed record PlacementCandidate
{
    public required Vec2 AnchorScreen { get; init; }
    public required Vec2 ElbowScreen { get; init; }
    public required Vec2 HeadScreen { get; init; }
    public required Rect2D TagBoxScreen { get; init; }
    public required bool IsLeftSide { get; init; }
    public required PlacementSector Sector { get; init; }
    public required int ExtensionIteration { get; init; }
    public double LeaderAngleDegrees { get; init; }
    public int AnchorSlideRank { get; init; }

    public bool? HasLeader { get; init; }
    public bool DrawsLeader => HasLeader ?? AnchorScreen.DistanceTo(ElbowScreen) > 1e-6;

    public Vec2 BranchElbow(double targetX)
    {
        var gap = IsLeftSide ? ElbowScreen.X - TagBoxScreen.MaxX : TagBoxScreen.MinX - ElbowScreen.X;
        return TagNormalization.SideElbow(TagBoxScreen, HeadScreen, targetX, Math.Max(0, gap), ElbowScreen.X);
    }

    public Vec2 ShelfFarEndScreen =>
        new(IsLeftSide ? TagBoxScreen.MinX : TagBoxScreen.MaxX, ElbowScreen.Y);
}

public sealed class CollisionResolutionResult
{
    public required PlacementCandidate ChosenCandidate { get; init; }
    public bool HasUnresolvedCollision { get; init; }
    public double OverlapAreaModelFeet2 { get; init; }
    public double OverlapAreaSheetMm2 { get; init; }
    public string CollidingWithSummary { get; init; } = string.Empty;
}

/// <summary>
/// Resolves 2D screen-space collisions with strict priority ranking:
/// 1) Zero-intersection placement (neither tag box nor leader crosses anything) is always chosen first.
/// 2) When zero-intersection is impossible, candidates are scored by CollisionPriorityWeights
///    so crossing a pipe with a thin leader is preferred over overlapping tags/text/risers.
/// </summary>
public sealed class CollisionResolver
{
    private readonly SpatialIndex<ObstacleRect> _obstacles = new();
    private readonly SpatialIndex<ModelCurveObstacle> _modelCurveSegments = new();
    private readonly SpatialIndex<Segment2D> _placedLeaders = new();

    private static Rect2D Bounds(Vec2 a, Vec2 b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

    public IReadOnlyList<ObstacleRect> Obstacles => _obstacles.Items;

    public void AddObstacle(ObstacleRect obstacle) => _obstacles.Add(obstacle, obstacle.ScreenRect);

    public void AddObstacles(IEnumerable<ObstacleRect> obstacles)
    {
        foreach (var obstacle in obstacles) AddObstacle(obstacle);
    }

    public void AddModelCurveSegment(ModelCurveObstacle curve) =>
        _modelCurveSegments.Add(curve, Bounds(curve.Segment.Start, curve.Segment.End).Inflate(curve.HalfWidthFeet));

    public void AddModelCurveSegments(IEnumerable<ModelCurveObstacle> segments)
    {
        foreach (var segment in segments) AddModelCurveSegment(segment);
    }

    public void AddPlacedLeader(Vec2 start, Vec2 end)
    {
        if (start.DistanceTo(end) > 1e-6)
        {
            _placedLeaders.Add(new Segment2D(start, end), Bounds(start, end));
        }
    }

    public void AddPlacedTagSegments(PlacementCandidate candidate)
    {
        if (!candidate.DrawsLeader) return;
        AddPlacedLeader(candidate.AnchorScreen, candidate.ElbowScreen);
        AddPlacedLeader(candidate.ElbowScreen, candidate.ShelfFarEndScreen);
    }

    public void RegisterPlacedTag(long tagId, Rect2D actualOrEstimatedRect, string description)
    {
        AddObstacle(new ObstacleRect(tagId, ObstacleKind.CreatedTag, actualOrEstimatedRect, description));
    }

    /// <summary>Reuse the measured family offsets only on the side for which the symbol was selected.</summary>
    public CollisionResolutionResult Refine(PlacementCandidate measured, IEnumerable<PlacementCandidate> candidates,
        ViewCoordinateFrame frame, ProfileGeometrySettings settings, Rect2D? crop, bool enforceCrop,
        long elementId, TagTargetGroup group, Func<PlacementCandidate, bool>? fits = null)
    {
        IEnumerable<PlacementCandidate> Positions()
        {
            yield return measured;
            foreach (var other in candidates)
            {
                if (other.IsLeftSide != measured.IsLeftSide)
                {
                    if ((fits != null || group.BranchAnchors.Count > 0) && measured.DrawsLeader && string.IsNullOrWhiteSpace(group.Rule.TagTypeLeft)
                        && string.IsNullOrWhiteSpace(group.Rule.TagTypeRight))
                    {
                        var gap = measured.IsLeftSide ? measured.ElbowScreen.X - measured.TagBoxScreen.MaxX
                            : measured.TagBoxScreen.MinX - measured.ElbowScreen.X;
                        yield return TagNormalization.AlignShelf(other, measured.HeadScreen, measured.TagBoxScreen, gap);
                    }
                    continue;
                }
                var shift = other.ElbowScreen - measured.ElbowScreen;
                if (shift.Length < 1e-7 && other.AnchorScreen.DistanceTo(measured.AnchorScreen) < 1e-7) continue;
                yield return other with
                {
                    HeadScreen = measured.HeadScreen + shift,
                    TagBoxScreen = measured.TagBoxScreen.Translate(shift)
                };
            }
        }

        var options = Positions();
        if (fits != null) options = options.Where(fits);
        return Resolve(options, frame, settings, crop, enforceCrop, elementId, group);
    }

    public CollisionResolutionResult Resolve(
        IEnumerable<PlacementCandidate> candidates,
        ViewCoordinateFrame frame,
        ProfileGeometrySettings settings,
        Rect2D? cropBoxScreen,
        bool enforceInsideCropBox,
        long? ownElementId = null, TagTargetGroup? group = null)
    {
        var bufferMm = group?.Rule.CollisionBufferSheetMm ?? settings.CollisionBufferSheetMm;
        var bufferFeet = frame.SheetMmToModelFeet(bufferMm);
        var leaderClearanceFeet = frame.SheetMmToModelFeet(Math.Max(0.8, bufferMm * 0.8));

        PlacementCandidate? bestCandidate = null;
        var bestHasCollision = true;
        var bestTier = int.MaxValue;
        var bestScore = double.PositiveInfinity;
        var bestHardOverlapFeet2 = double.PositiveInfinity;
        var bestSummary = string.Empty;

        foreach (var candidate in candidates)
        {
            var eval = EvaluateCandidate(
                candidate,
                bufferFeet,
                leaderClearanceFeet,
                frame,
                settings,
                cropBoxScreen,
                enforceInsideCropBox,
                ownElementId, group);

            // Strict Priority 0: completely clean (0 box overlaps, inside CropBox, 0 leader crossings including pipes)
            if (eval.HardOverlapFeet2 <= 1e-10 &&
                !eval.OutsideCrop &&
                eval.TotalLeaderCrossings == 0 &&
                (group?.Outward is not Vec2 outward || (candidate.ElbowScreen - candidate.AnchorScreen).Dot(outward) > 0))
            {
                return new CollisionResolutionResult
                {
                    ChosenCandidate = candidate,
                    HasUnresolvedCollision = false,
                    OverlapAreaModelFeet2 = 0.0,
                    OverlapAreaSheetMm2 = 0.0,
                    CollidingWithSummary = string.Empty
                };
            }

            // Prefer a leg crossing a pipe over obscuring a label or leaving the view.
            var tier = eval.OutsideCrop ? 3 : eval.HardOverlapFeet2 > 1e-10 ? 2 : eval.ProtectedHit ? 1 : 0;
            // Prefer a clear annotation path over a marginal improvement in model clearance.
            if (group?.BranchAnchors.Count > 0 && !eval.OutsideCrop)
                tier = eval.AnnotationHits == 0 ? tier : 3 + eval.AnnotationHits;
            if (eval.OutsideCrop) tier = int.MaxValue - 1;
            if (tier < bestTier || (tier == bestTier && eval.PriorityScore < bestScore))
            {
                bestHasCollision = eval.HardOverlapFeet2 > 1e-10 || eval.OutsideCrop || eval.TotalLeaderCrossings > 0;
                bestTier = tier;
                bestScore = eval.PriorityScore;
                bestCandidate = candidate;
                bestHardOverlapFeet2 = eval.HardOverlapFeet2;
                bestSummary = eval.Summary;
            }
        }

        var overlapSheetMm2 = Feet2ToSheetMm2(bestHardOverlapFeet2, frame.ViewScale);
        if (bestCandidate == null)
            throw new ArgumentException("At least one placement candidate is required.", nameof(candidates));

        return new CollisionResolutionResult
        {
            ChosenCandidate = bestCandidate,
            HasUnresolvedCollision = bestHasCollision,
            OverlapAreaModelFeet2 = bestHardOverlapFeet2,
            OverlapAreaSheetMm2 = overlapSheetMm2,
            CollidingWithSummary = bestSummary
        };
    }

    private (double HardOverlapFeet2, bool OutsideCrop, int TotalLeaderCrossings, double PriorityScore, bool ProtectedHit, int AnnotationHits, string Summary)
        EvaluateCandidate(
            PlacementCandidate candidate,
            double bufferFeet,
            double leaderClearanceFeet,
            ViewCoordinateFrame frame,
            ProfileGeometrySettings settings,
            Rect2D? cropBoxScreen,
            bool enforceInsideCropBox,
            long? ownElementId, TagTargetGroup? group)
    {
        var weights = settings.PriorityWeights ?? new CollisionPriorityWeights();
        var inflatedBox = candidate.TagBoxScreen.Inflate(bufferFeet);

        var hardOverlapFeet2 = 0.0;
        var totalLeaderCrossings = 0;
        var score = candidate.ExtensionIteration * weights.ExtensionDistanceStep
                    + candidate.AnchorSlideRank * weights.SlideFromMidpoint;

        var hitLabels = new List<string>();

        var legSeg = new Segment2D(candidate.AnchorScreen, candidate.ElbowScreen);
        var shelfSeg = new Segment2D(candidate.ElbowScreen, candidate.ShelfFarEndScreen);
        if (group?.Outward is Vec2 outward && (candidate.ElbowScreen - candidate.AnchorScreen).Dot(outward) <= 0)
        {
            // Search the outer side first. Retain the inner side as a fallback in tight spaces.
            score += weights.LeaderCrossesTagOrText;
        }
        var hasLeader = candidate.DrawsLeader;
        var protectedHit = false;
        var annotationHits = 0;
        var area = inflatedBox;
        if (hasLeader)
        {
            var leg = Bounds(candidate.AnchorScreen, candidate.ElbowScreen);
            area = new Rect2D(Math.Min(area.MinX, leg.MinX), Math.Min(area.MinY, leg.MinY),
                Math.Max(area.MaxX, leg.MaxX), Math.Max(area.MaxY, leg.MaxY));
        }
        area = area.Inflate(leaderClearanceFeet);

        foreach (var obs in _obstacles.Query(area))
        {
            var isOwnElement = ownElementId.HasValue &&
                               obs.ElementId == ownElementId.Value &&
                               (obs.Kind == ObstacleKind.ModelElement || obs.Kind == ObstacleKind.VerticalRiser);

            if (!ShouldCheckObstacle(obs, settings))
            {
                continue;
            }

            // If this tag has a leader, never allow its text box to cover its own pipe either!
            if (isOwnElement && !hasLeader)
            {
                continue;
            }

            // 1. Tag box overlap check
            var tagBoxToCheck = isOwnElement ? candidate.TagBoxScreen : inflatedBox;
            var checkBox = !isOwnElement && (obs.Kind == ObstacleKind.ModelElement || obs.Kind == ObstacleKind.VerticalRiser)
                ? obs.ScreenRect.Inflate(leaderClearanceFeet * 0.4)
                : obs.ScreenRect;

            var areaFeet2 = tagBoxToCheck.IntersectionArea(checkBox);
            if (areaFeet2 > 1e-10)
            {
                if (obs.Kind is ObstacleKind.ExistingTag or ObstacleKind.CreatedTag or ObstacleKind.TextNote or ObstacleKind.Dimension) annotationHits++;
                hardOverlapFeet2 += areaFeet2;
                var areaSheetMm2 = Feet2ToSheetMm2(areaFeet2, frame.ViewScale);

                var boxWeight = obs.Kind switch
                {
                    ObstacleKind.ExistingTag or ObstacleKind.CreatedTag or ObstacleKind.TextNote or ObstacleKind.Dimension
                        => weights.TagOverlapsTagOrText,
                    ObstacleKind.VerticalRiser => weights.TagOverlapsRiserOrEquip,
                    ObstacleKind.Grid => 20.0,
                    _ => weights.TagOverlapsPipeOrModel
                };

                score += boxWeight * (1.0 + areaSheetMm2 * 0.1);
                if (hitLabels.Count < 4)
                {
                    hitLabels.Add(obs.Description);
                }
            }

            // 2. Leader & shelf crossing check (skip own element because leader tip starts on it)
            if (hasLeader && !isOwnElement && obs.Kind != ObstacleKind.Grid)
            {
                var obsForLeader = obs.Kind == ObstacleKind.VerticalRiser
                    ? obs.ScreenRect.Inflate(leaderClearanceFeet * 0.35)
                    : obs.ScreenRect;

                var legHit = legSeg.IntersectsRect(obsForLeader);
                var shelfHit = shelfSeg.Length > 1e-6 && shelfSeg.IntersectsRect(obsForLeader);

                if (legHit || shelfHit)
                {
                    totalLeaderCrossings++;
                    if (obs.Kind is ObstacleKind.ExistingTag or ObstacleKind.CreatedTag or ObstacleKind.TextNote or ObstacleKind.Dimension) annotationHits++;
                    protectedHit |= obs.Kind != ObstacleKind.ModelElement;
                    var leaderWeight = obs.Kind switch
                    {
                        ObstacleKind.ExistingTag or ObstacleKind.CreatedTag or ObstacleKind.TextNote
                            => weights.LeaderCrossesTagOrText,
                        ObstacleKind.VerticalRiser
                            => weights.LeaderCrossesRiser,
                        ObstacleKind.ModelElement or ObstacleKind.Grid or ObstacleKind.Dimension
                            => weights.LeaderCrossesPipeOrModel,
                        _ => weights.LeaderCrossesPipeOrModel
                    };

                    score += leaderWeight;
                    if (hitLabels.Count < 4 && !hitLabels.Contains($"Выноска->{obs.Description}"))
                    {
                        hitLabels.Add($"Выноска->{obs.Description}");
                    }
                }
            }
        }

        // 1b. Exact continuous linear pipe/duct curve segments (zero blind gaps along pipes)
        if (settings.AvoidModelElements && _modelCurveSegments.Items.Count > 0)
        {
            var endpointTol = frame.SheetMmToModelFeet(1.5);
            foreach (var curveObs in _modelCurveSegments.Query(area))
            {
                var isOwnCurve = ownElementId.HasValue && curveObs.ElementId == ownElementId.Value;
                if (isOwnCurve && !hasLeader)
                {
                    continue;
                }

                // Tag box overlapping pipe centerline
                var boxCheckRect = isOwnCurve
                    ? candidate.TagBoxScreen.Inflate(curveObs.HalfWidthFeet)
                    : candidate.TagBoxScreen.Inflate(curveObs.HalfWidthFeet + leaderClearanceFeet * 0.35);

                if (ViewCoordinateFrame.TryClipSegmentToRect(
                        curveObs.Segment.Start, curveObs.Segment.End, boxCheckRect, out var cStart, out var cEnd))
                {
                    var clippedLen = cStart.DistanceTo(cEnd);
                    if (clippedLen > 1e-4)
                    {
                        var areaFeet2 = clippedLen * Math.Max(curveObs.HalfWidthFeet * 2.0, frame.SheetMmToModelFeet(1.0));
                        hardOverlapFeet2 += areaFeet2;
                        var areaSheetMm2 = Feet2ToSheetMm2(areaFeet2, frame.ViewScale);
                        score += weights.TagOverlapsPipeOrModel * (1.0 + areaSheetMm2 * 0.1);
                        if (hitLabels.Count < 4 && !hitLabels.Contains(curveObs.Description))
                        {
                            hitLabels.Add(curveObs.Description);
                        }
                    }
                }

                // Leader & shelf crossing pipe centerline
                if (hasLeader && !isOwnCurve)
                {
                    // Skip connected-end fitting outward leader leaving the pipe endpoint
                    var touchesPipeEndpoint =
                        curveObs.Segment.Start.DistanceTo(candidate.AnchorScreen) <= endpointTol ||
                        curveObs.Segment.End.DistanceTo(candidate.AnchorScreen) <= endpointTol;

                    if (touchesPipeEndpoint)
                    {
                        var pipeDir = (curveObs.Segment.End - curveObs.Segment.Start).Normalize();
                        var endRef = curveObs.Segment.Start.DistanceTo(candidate.AnchorScreen) <= endpointTol
                            ? curveObs.Segment.Start
                            : curveObs.Segment.End;
                        var inwardDir = endRef.DistanceTo(curveObs.Segment.Start) < 1e-6 ? pipeDir : pipeDir * -1.0;
                        var legDir = (candidate.ElbowScreen - candidate.AnchorScreen).Normalize();
                        if (legDir.Dot(inwardDir) <= 0.1)
                        {
                            continue;
                        }
                    }

                    var legCrosses = legSeg.Intersects(curveObs.Segment);
                    var shelfCrosses = shelfSeg.Length > 1e-6 && shelfSeg.Intersects(curveObs.Segment);
                    if (legCrosses || shelfCrosses)
                    {
                        totalLeaderCrossings++;
                        score += weights.LeaderCrossesPipeOrModel;
                        if (hitLabels.Count < 4) hitLabels.Add($"Выноска->{curveObs.Description}");
                    }
                }
            }
        }

        var outsideCrop = false;
        if (enforceInsideCropBox && settings.AvoidCropBoxBoundary && cropBoxScreen.HasValue)
        {
            if (!cropBoxScreen.Value.ContainsRect(candidate.TagBoxScreen))
            {
                outsideCrop = true;
                score += weights.TagOutsideCropBox;
                if (hitLabels.Count < 4)
                {
                    hitLabels.Add("Граница CropBox");
                }
            }
        }

        foreach (var existing in _placedLeaders.Query(area))
        {
            if (existing.IntersectsRect(inflatedBox))
            {
                protectedHit = true;
                annotationHits += existing.IntersectsRect(candidate.TagBoxScreen) ? 2 : 1;
                totalLeaderCrossings++;
                score += weights.TagOverlapsTagOrText;
                if (hitLabels.Count < 4) hitLabels.Add("Текст на выноске");
            }
            else if (hasLeader && (legSeg.ConflictsWith(existing) || shelfSeg.ConflictsWith(existing)))
            {
                protectedHit = true;
                // A real crossing is worse than a near miss within the padding.
                annotationHits += 2;
                totalLeaderCrossings++;
                score += weights.LeaderCrossesAnotherLeader;
                if (hitLabels.Count < 4) hitLabels.Add("Пересечение выносок");
            }
        }

        if (hasLeader && group != null)
        {
            for (int i = 1; i < group.Elements.Count; i++)
            {
                var element = group.Elements[i];
                var tip = element.BranchAnchor(candidate.AnchorScreen, frame, group.Rule.AnchorAtTerminalEnd);
                var knee = candidate.BranchElbow(tip.X);
                var branch = new Segment2D(tip, knee);
                var bounds = Bounds(tip, knee).Inflate(leaderClearanceFeet);
                if (branch.Length < 1e-6) continue;
                var blocked = _placedLeaders.Query(bounds).Any(branch.ConflictsWith) ||
                    _obstacles.Query(bounds).Any(o => ShouldCheckObstacle(o, settings) &&
                        o.Kind != ObstacleKind.Grid &&
                        !(o.ElementId == element.ElementId && o.Kind is ObstacleKind.ModelElement or ObstacleKind.VerticalRiser) &&
                        branch.IntersectsRect(o.ScreenRect));
                var pipeHit = settings.AvoidModelElements && _modelCurveSegments.Query(bounds)
                    .Any(c => c.ElementId != element.ElementId && branch.Intersects(c.Segment));
                if (!blocked && !pipeHit) continue;
                totalLeaderCrossings++;
                protectedHit |= blocked;
                score += blocked ? weights.LeaderCrossesTagOrText : weights.LeaderCrossesPipeOrModel;
                if (hitLabels.Count < 4) hitLabels.Add($"Дополнительная выноска #{element.ElementId}");
            }
        }

        return (hardOverlapFeet2, outsideCrop, totalLeaderCrossings, score, protectedHit, annotationHits, string.Join(", ", hitLabels));
    }

    private static bool ShouldCheckObstacle(ObstacleRect obs, ProfileGeometrySettings settings)
    {
        return obs.Kind switch
        {
            ObstacleKind.ExistingTag => settings.AvoidExistingTags,
            ObstacleKind.CreatedTag => settings.AvoidExistingTags,
            ObstacleKind.TextNote => settings.AvoidTextNotes,
            ObstacleKind.Dimension => settings.AvoidDimensions,
            ObstacleKind.Grid => settings.AvoidGrids,
            ObstacleKind.ModelElement => settings.AvoidModelElements,
            ObstacleKind.VerticalRiser => settings.AvoidModelElements,
            _ => true
        };
    }

    private static double Feet2ToSheetMm2(double feet2, int viewScale)
    {
        var mmPerFootOnSheet = UnitConvert.MillimetersPerFoot / Math.Max(1, viewScale);
        return feet2 * mmPerFootOnSheet * mmPerFootOnSheet;
    }
}
