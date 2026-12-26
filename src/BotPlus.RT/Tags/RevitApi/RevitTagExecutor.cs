using BotPlus.RT.Tags.Core.Geometry;
using BotPlus.RT.Tags.Core.Models;
using BotPlus.RT.Tags.Core.Services;
using Autodesk.Revit.DB;

namespace BotPlus.RT.Tags.RevitApi;

public enum Lock3DDecision
{
    LockThis,
    LockAll,
    SkipView
}

internal sealed class RevitTagExecutor
{
    private sealed class OutsideViewException() : Exception("Марка не помещается внутри границ 3D-вида.");
    private readonly ShelfSizingService _shelfSizing = new();
    private readonly RuleFilterEngine _filterEngine = new();
    private readonly GroupingPlanner _groupingPlanner = new();
    private readonly PlacementPlanner _placementPlanner;

    public RevitTagExecutor()
    {
        _placementPlanner = new PlacementPlanner(_shelfSizing);
    }

    public TaggingRunReport Execute(
        Document doc,
        IReadOnlyList<View> targetViews,
        TaggingProfile profile,
        IReadOnlyDictionary<long, PlacementSession.Plan> plans,
        Func<View3D, Lock3DDecision> prompt3DLock,
        ITaggingProgressSink? progress = null)
    {
        var report = new TaggingRunReport
        {
            StartedAtUtc = DateTime.UtcNow,
            ProfileName = profile.Name
        };

        var symbolCatalog = BuildTagSymbolCatalog(doc);
        var lockAll3D = profile.AutoLock3DViews;

        using var txGroup = new TransactionGroup(doc, $"BotPlus RT · Авторасстановка: {profile.Name}");
        txGroup.Start();

        var totalViews = targetViews.Count;
        for (var vi = 0; vi < totalViews; vi++)
        {
            if (progress?.IsCancellationRequested == true)
            {
                report.WasCancelled = true;
                break;
            }

            var view = targetViews[vi];
            progress?.ReportProgress(vi, totalViews, $"Обработка вида ({vi + 1}/{totalViews}): {view.Name}");

            var viewResult = new ViewProcessingResult
            {
                ViewId = view.Id.Value,
                ViewName = view.Name
            };

            var (isSupported, kind, skipReason, details) = RevitViewAdapter.ClassifyView(view);
            if (!isSupported || !kind.HasValue)
            {
                viewResult.WasSkipped = true;
                viewResult.SkipReason = skipReason ?? ViewSkipReason.UnsupportedViewType;
                viewResult.SkipDetails = details;
                report.ViewResults.Add(viewResult);
                continue;
            }

            viewResult.ViewKind = kind.Value;

            // Check 3D lock requirement before starting tagging transaction
            var needs3DLock = false;
            if (view is View3D v3d && !v3d.IsLocked)
            {
                if (!lockAll3D)
                {
                    var decision = prompt3DLock(v3d);
                    if (decision == Lock3DDecision.SkipView)
                    {
                        viewResult.WasSkipped = true;
                        viewResult.SkipReason = ViewSkipReason.Unlocked3DViewDeclined;
                        viewResult.SkipDetails = "Пользователь отказался от блокировки 3D-вида.";
                        report.ViewResults.Add(viewResult);
                        continue;
                    }
                    if (decision == Lock3DDecision.LockAll)
                    {
                        lockAll3D = true;
                    }
                }
                needs3DLock = true;
            }

            using var tx = new Transaction(doc, $"BotPlus RT · Марки: {view.Name}");
            try
            {
                tx.Start();

                if (needs3DLock && view is View3D view3DToLock)
                {
                    view3DToLock.SaveOrientationAndLock();
                }

                var pending = new TaggingRunReport();
                var plan = plans[view.Id.Value];
                plan.RemoveChanged(doc, view);
                if (profile.Rules.Any(r => r.IsEnabled && plan.Changed.Contains(r.Id)))
                    ProcessSingleView(doc, view, kind.Value, profile, plan.Changed, symbolCatalog, viewResult, pending, progress);

                var failed = pending.SkippedElements.FirstOrDefault(e =>
                    (e.Reason is SkipReason.TagSymbolNotFound or SkipReason.PlacementFailed or SkipReason.OutsideCropBox)
                    && plan.Previous.Any(t => t.RuleId == e.RuleId));
                if (failed != null)
                    throw new InvalidOperationException($"Старые марки сохранены. {failed.Details}");

                if (progress?.IsCancellationRequested == true)
                {
                    tx.RollBack();
                    report.WasCancelled = true;
                    break;
                }

                if (tx.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не сохранил изменения вида.");
                report.IncludeCommittedView(pending);
            }
            catch (Exception ex)
            {
                if (tx.HasStarted() && tx.GetStatus() == TransactionStatus.Started)
                {
                    tx.RollBack();
                }
                symbolCatalog = BuildTagSymbolCatalog(doc);
                viewResult = new ViewProcessingResult { ViewId = view.Id.Value, ViewName = view.Name, ViewKind = kind, WasSkipped = true };
                viewResult.SkipReason = ViewSkipReason.Error;
                viewResult.SkipDetails = ex.Message;
            }

            report.ViewResults.Add(viewResult);
        }

        if (report.ProcessedViewsCount > 0 || report.TotalTagsCreated > 0)
        {
            if (txGroup.Assimilate() != TransactionStatus.Committed)
                throw new InvalidOperationException("Revit не сохранил группу изменений.");
        }
        else
        {
            txGroup.RollBack();
        }

        progress?.ReportProgress(totalViews, totalViews, "Завершено");
        report.FinishedAtUtc = DateTime.UtcNow;
        return report;
    }

    private void ProcessSingleView(
        Document doc,
        View view,
        ViewCategoryKind viewKind,
        TaggingProfile profile,
        HashSet<string> changedRules,
        Dictionary<string, List<(TagSymbolDescriptor Descriptor, FamilySymbol Symbol)>> symbolCatalog,
        ViewProcessingResult viewResult,
        TaggingRunReport report,
        ITaggingProgressSink? progress)
    {
        viewResult.ViewScale = view.Scale;

        var snapshot = RevitViewAdapter.CaptureViewSnapshot(doc, view);

        var resolver = new CollisionResolver();
        resolver.AddObstacles(snapshot.Obstacles);
        resolver.AddModelCurveSegments(snapshot.ModelCurveObstacles);
        foreach (var seg in snapshot.ExistingLeaderSegments)
        {
            resolver.AddPlacedLeader(seg.Start, seg.End);
        }

        var enabledRules = profile.Rules
            .Where(r => r.IsEnabled && changedRules.Contains(r.Id))
            .OrderBy(r => r.Priority)
            .ToList();

        if (enabledRules.Count == 0)
        {
            viewResult.WasSkipped = true;
            viewResult.SkipReason = ViewSkipReason.NoMatchingRules;
            viewResult.SkipDetails = "В профиле нет активных правил.";
            return;
        }

        // Match elements against rules
        var elementByDescriptor = new Dictionary<ElementDescriptor, ExtractedRevitElement>();
        var groupsAll = new List<TagTargetGroup>();
        // A pipe can participate in both a bounded and an unrestricted rule.
        // Keep separate descriptors but share the collision map across all rules.
        bool UsesSection(TaggingRule rule) => snapshot.Section != null && rule.RespectSectionBox;
        var batches = enabledRules.GroupBy(UsesSection).ToDictionary(g => g.Key,
            g => RevitElementExtractor.ExtractCandidateElements(doc, view, snapshot.ForSection(g.Key), profile, g.ToList()));
        static (long?, long) Key(ElementDescriptor d) => (d.LinkInstanceId, d.ElementId);
        var matchedAnyRule = new HashSet<(long?, long)>();
        var indexedRisers = new HashSet<(long?, long)>();
        var deferredSkips = new List<(ElementDescriptor Desc, TaggingRule Rule, SkipReason Reason, string Details)>();

        foreach (var item in batches.OrderByDescending(g => g.Key).SelectMany(g => g.Value))
        {
            elementByDescriptor[item.Descriptor] = item;
            if (item.Descriptor.IsVertical && indexedRisers.Add(Key(item.Descriptor)))
            {
                // Ensure every vertical riser (including linked risers) has a clean keep-out circle on plans
                var minRiserHalf = snapshot.Frame.SheetMmToModelFeet(2.0);
                var riserBox = Rect2D.FromCenterAndSize(
                    item.Descriptor.ScreenAnchorPoint,
                    Math.Max(item.Descriptor.ScreenBoundingBox.Width, minRiserHalf * 2.0),
                    Math.Max(item.Descriptor.ScreenBoundingBox.Height, minRiserHalf * 2.0));
                resolver.AddObstacle(new ObstacleRect(
                    item.Descriptor.ElementId,
                    ObstacleKind.VerticalRiser,
                    riserBox,
                    $"Стояк #{item.Descriptor.ElementId}"));
            }
        }

        foreach (var rule in enabledRules)
        {
            var ruleSummary = GetOrCreateRuleSummary(report, rule);
            var matchedForRule = new List<ElementDescriptor>();

            foreach (var item in batches[UsesSection(rule)])
            {
                var desc = item.Descriptor;
                if (!_filterEngine.MatchesCategory(desc, rule))
                {
                    continue;
                }

                var eval = _filterEngine.Evaluate(desc, rule, profile.SkipAlreadyTaggedBySameFamily, profile.SkipAlreadyTaggedByAnyFamily);
                if (!eval.IsMatch)
                {
                    var reason = eval.SkipReason!.Value;
                    switch (reason)
                    {
                        case SkipReason.AlreadyTagged:
                            ruleSummary.SkippedAlreadyTagged++;
                            break;
                        case SkipReason.MissingRequiredParameter:
                        case SkipReason.EmptyRequiredParameter:
                            ruleSummary.SkippedMissingOrEmptyParams++;
                            break;
                        case SkipReason.TooShortSegment:
                            ruleSummary.SkippedTooShort++;
                            break;
                        case SkipReason.FilteredOut:
                            ruleSummary.SkippedFilteredOut++;
                            viewResult.FilteredOutChecksCount++;
                            break;
                    }

                    if (reason != SkipReason.FilteredOut)
                    {
                        deferredSkips.Add((desc, rule, reason, eval.Details ?? string.Empty));
                    }
                    continue;
                }

                matchedAnyRule.Add(Key(desc));
                ruleSummary.MatchedElements++;
                matchedForRule.Add(desc);
            }

            var groups = rule.DeduplicationMode == DeduplicationMode.CollectorBranches
                ? CollectorNetwork.Build(batches[UsesSection(rule)], matchedForRule, rule, snapshot.Frame)
                : _groupingPlanner.BuildGroups(matchedForRule, rule, snapshot.Frame);
            ruleSummary.GroupsBuilt += groups.Count;
            groupsAll.AddRange(groups);
        }

        // Only log actionable skips for elements that were NOT claimed by any rule on this view
        var recordedUnmatchedSkips = new HashSet<(long?, long)>();
        foreach (var (desc, rule, reason, details) in deferredSkips)
        {
            if (!matchedAnyRule.Contains(Key(desc)) && recordedUnmatchedSkips.Add(Key(desc)))
            {
                RecordSkip(desc, view, rule, reason, details, viewResult, report);
            }
        }

        if (groupsAll.Count == 0)
        {
            return;
        }

        var density = CollectorBranches.Density(groupsAll, snapshot.Frame, profile.Geometry);
        groupsAll = groupsAll
            .OrderBy(g => g.Rule.Priority)
            .ThenByDescending(g => density.GetValueOrDefault(g))
            .ThenBy(g => g.PrimaryElement.ScreenAnchorPoint.X)
            .ThenByDescending(g => g.PrimaryElement.ScreenAnchorPoint.Y)
            .ToList();

        // Precompute view-kind-specific placement candidate layouts
        Dictionary<TagTargetGroup, List<PlacementCandidate>>? sectionLayouts = null;
        Dictionary<TagTargetGroup, int>? axoLadderSlots = null;

        if (viewKind == ViewCategoryKind.SectionOrDetail)
        {
            sectionLayouts = _placementPlanner.BuildSectionOrDetailLayout(
                groupsAll,
                snapshot.ModelContentBoundsScreen,
                snapshot.Frame,
                profile.Geometry);
        }
        else if (viewKind == ViewCategoryKind.Axonometric3D)
        {
            axoLadderSlots = _placementPlanner.ComputeAxonometricLadderSlots(groupsAll, snapshot.Frame);
        }

        var highlightColor = new Color(
            profile.CollisionHighlightColor.R,
            profile.CollisionHighlightColor.G,
            profile.CollisionHighlightColor.B);

        var enforceInsideCrop = viewKind != ViewCategoryKind.SectionOrDetail;

        foreach (var group in groupsAll)
        {
            if (progress?.IsCancellationRequested == true)
            {
                return;
            }

            var rule = group.Rule;
            var primaryDesc = group.PrimaryElement;
            var primaryRevit = elementByDescriptor[primaryDesc];

            var candidates = sectionLayouts != null && sectionLayouts.TryGetValue(group, out var secCands)
                ? secCands
                : _placementPlanner.EnumerateCandidates(
                    group,
                    viewKind,
                    snapshot.Frame,
                    profile.Geometry,
                    axoLadderSlots != null && axoLadderSlots.TryGetValue(group, out var slot) ? slot : 0);

            var bounds = snapshot.ForSection(rule.RespectSectionBox);
            var bounded = view is View3D && (bounds.Section != null || bounds.CropBoxScreen.HasValue);
            bool Fits(PlacementCandidate p)
            {
                if (!bounds.Inside3D(p.TagBoxScreen) || !bounds.Inside3D(p.HeadScreen)) return false;
                if (!rule.HasLeader) return true;
                if (!bounds.Inside3D(p.AnchorScreen) || !bounds.Inside3D(p.ElbowScreen)) return false;
                if (group.Elements.Count > 1)
                {
                    foreach (var member in group.Elements)
                    {
                        var tip = member.BranchAnchor(p.AnchorScreen, snapshot.Frame, rule.AnchorAtTerminalEnd);
                        if (!bounds.Inside3D(tip) || !bounds.Inside3D(p.BranchElbow(tip.X))) return false;
                    }
                }
                return true;
            }

            var allCandidates = candidates;
            if (bounded)
            {
                candidates = allCandidates.Where(Fits);
                if (!candidates.Any())
                {
                    RecordSkip(primaryDesc, view, rule, SkipReason.OutsideCropBox,
                        "Нет места внутри границ 3D-вида.", viewResult, report);
                    continue;
                }
            }

            var finalResolution = resolver.Resolve(
                candidates,
                snapshot.Frame,
                profile.Geometry,
                snapshot.CropBoxScreen,
                enforceInsideCrop,
                primaryDesc.ElementId, group);

            var chosen = finalResolution.ChosenCandidate;
            var (symbol, wasAutoCreatedType) = ResolveTagSymbol(doc, view.Scale, rule, primaryDesc, chosen.IsLeftSide, symbolCatalog);

            if (symbol == null)
            {
                RecordSkip(
                    primaryDesc,
                    view,
                    rule,
                    SkipReason.TagSymbolNotFound,
                    $"Не найдено семейство '{rule.TagFamilyName}' / тип '{rule.TagTypeName}'.",
                    viewResult,
                    report);
                continue;
            }

            if (wasAutoCreatedType)
            {
                var fullTypeLabel = $"{symbol.FamilyName}: {symbol.Name}";
                if (!report.AutoCreatedTagTypes.Contains(fullTypeLabel, StringComparer.OrdinalIgnoreCase))
                {
                    report.AutoCreatedTagTypes.Add(fullTypeLabel);
                }
            }

            if (!symbol.IsActive)
            {
                symbol.Activate();
                doc.Regenerate();
            }

            using var placement = new SubTransaction(doc);
            placement.Start();
            IndependentTag tag;
            Rect2D registeredBox;
            try
            {
                var created = CreateFinalTag(
                    doc,
                    view,
                    group,
                    primaryRevit,
                    elementByDescriptor,
                    symbol,
                    chosen,
                    snapshot.Frame,
                    rule.HasLeader ? snapshot.Frame.SheetMmToModelFeet(rule.ResolveElbowLength(profile.Geometry)) : 0,
                    (measured, headBounds) =>
                    {
                        bool MeasuredFits(PlacementCandidate p) => Fits(p) &&
                            bounds.Inside3D(headBounds.Translate(p.HeadScreen - measured.HeadScreen));
                        if (measured.TagBoxScreen == chosen.TagBoxScreen && (!bounded || MeasuredFits(measured)))
                            return chosen = measured;
                        try
                        {
                            finalResolution = resolver.Refine(measured, allCandidates, snapshot.Frame, profile.Geometry,
                                snapshot.CropBoxScreen, enforceInsideCrop, primaryDesc.ElementId, group, bounded ? MeasuredFits : null);
                        }
                        catch (ArgumentException ex) when (bounded && ex.ParamName == "candidates")
                        {
                            throw new OutsideViewException();
                        }
                        return chosen = finalResolution.ChosenCandidate;
                    });

                if (created == null)
                    throw new InvalidOperationException("Revit API отклонил создание марки.");
                (tag, registeredBox) = created.Value;
                doc.Regenerate();
                if (rule.HasLeader) LeaderGeometry.VerifyPlacement(tag, snapshot.Frame, chosen, group.Elements.Count);
                if (bounded)
                {
                    if (!Fits(chosen) || !bounds.Inside3D(snapshot.Frame.ProjectToScreen(RevitConverters.ToVec3(tag.TagHeadPosition))))
                        throw new OutsideViewException();
                    if (!tag.HasLeader)
                    {
                        var actual = RevitConverters.ProjectBoundingBox(tag.get_BoundingBox(view), snapshot.Frame);
                        if (!actual.HasValue || !bounds.Inside3D(actual.Value)) throw new OutsideViewException();
                    }
                    else
                    {
                        foreach (var reference in tag.GetTaggedReferences())
                        {
                            if (!bounds.Inside3D(snapshot.Frame.ProjectToScreen(RevitConverters.ToVec3(tag.GetLeaderElbow(reference)))))
                                throw new OutsideViewException();
                            if (tag.LeaderEndCondition == LeaderEndCondition.Free &&
                                !bounds.Inside3D(snapshot.Frame.ProjectToScreen(RevitConverters.ToVec3(tag.GetLeaderEnd(reference)))))
                                throw new OutsideViewException();
                        }
                    }
                }
                symbol = (FamilySymbol)doc.GetElement(tag.GetTypeId());
                if (placement.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit отклонил размещение марки");
            }
            catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
            catch (Exception ex)
            {
                if (placement.GetStatus() == TransactionStatus.Started) placement.RollBack();
                RecordSkip(primaryDesc, view, rule, ex is OutsideViewException ? SkipReason.OutsideCropBox : SkipReason.PlacementFailed, ex.Message, viewResult, report);
                continue;
            }
            resolver.RegisterPlacedTag(tag.Id.Value, registeredBox, $"{rule.TagFamilyName} #{tag.Id.Value}");
            if (rule.HasLeader)
            {
                resolver.AddPlacedTagSegments(chosen);
                foreach (var extraElem in group.Elements.Skip(1))
                {
                    var tip = extraElem.BranchAnchor(chosen.AnchorScreen, snapshot.Frame, rule.AnchorAtTerminalEnd);
                    resolver.AddPlacedLeader(tip, chosen.BranchElbow(tip.X));
                }
            }

            var ruleSummaryForTag = GetOrCreateRuleSummary(report, rule);
            viewResult.TagsCreated++;
            ruleSummaryForTag.TagsCreated++;
            if (group.Elements.Count > 1)
            {
                viewResult.MultiLeaderTagsCreated++;
                ruleSummaryForTag.MultiLeaderCreated++;
            }

            var previewText = _shelfSizing.BuildPreviewText(primaryDesc, rule);
            try
            {
                var actualText = tag.TagText;
                if (!string.IsNullOrWhiteSpace(actualText)) previewText = actualText;
            }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException)
            {
                // Some tag families do not expose the displayed text.
            }
            var sectorName = rule.HasLeader ? chosen.Sector.ToString() : "InContour";
            var leaderDx = chosen.ElbowScreen.X - chosen.AnchorScreen.X;
            var leaderDy = chosen.ElbowScreen.Y - chosen.AnchorScreen.Y;
            var leaderSheetMm = rule.HasLeader
                ? Math.Round(snapshot.Frame.ModelFeetToSheetMm(Math.Sqrt(leaderDx * leaderDx + leaderDy * leaderDy)), 1)
                : 0.0;
            var headBoxMm = ToSheetRectMm(registeredBox, snapshot.Frame);
            var elementIds = group.Elements.Select(e => e.ElementId).ToList();

            report.CreatedTags.Add(new CreatedTagInfo
            {
                ViewId = view.Id.Value,
                ViewName = view.Name,
                TagId = tag.Id.Value,
                ElementIds = elementIds,
                LinkInstanceId = primaryDesc.LinkInstanceId,
                RuleId = rule.Id,
                RuleName = rule.Name,
                TagFamilyName = symbol.FamilyName,
                TagTypeName = symbol.Name,
                PreviewText = previewText,
                Sector = sectorName,
                LeaderLengthSheetMm = leaderSheetMm,
                HasLeader = rule.HasLeader,
                IsAutoCreatedShelfType = wasAutoCreatedType,
                AnchorSheetMm = ToSheetPointMm(chosen.AnchorScreen, snapshot.Frame),
                ElbowSheetMm = rule.HasLeader ? ToSheetPointMm(chosen.ElbowScreen, snapshot.Frame) : null,
                HeadSheetMm = ToSheetPointMm(chosen.HeadScreen, snapshot.Frame),
                HeadBoxSheetMm = headBoxMm,
                HasUnresolvedCollision = finalResolution.HasUnresolvedCollision,
                CollisionSummary = finalResolution.HasUnresolvedCollision ? finalResolution.CollidingWithSummary : null
            });

            if (finalResolution.HasUnresolvedCollision)
            {
                viewResult.UnresolvedCollisions++;
                ruleSummaryForTag.UnresolvedCollisions++;
                var ogs = new OverrideGraphicSettings();
                ogs.SetProjectionLineColor(highlightColor);
                view.SetElementOverrides(tag.Id, ogs);

                report.UnresolvedCollisions.Add(new CollisionIssueInfo
                {
                    ViewId = view.Id.Value,
                    ViewName = view.Name,
                    TagId = tag.Id.Value,
                    TaggedElementId = primaryDesc.ElementId,
                    TaggedElementIds = elementIds,
                    LinkInstanceId = primaryDesc.LinkInstanceId,
                    RuleId = rule.Id,
                    RuleName = rule.Name,
                    TagFamilyAndType = $"{symbol.FamilyName}: {symbol.Name}",
                    PreviewText = previewText,
                    Sector = sectorName,
                    HeadBoxSheetMm = headBoxMm,
                    OverlapAreaSheetMm2 = Math.Round(finalResolution.OverlapAreaSheetMm2, 2),
                    CollidingWithSummary = finalResolution.CollidingWithSummary
                });
            }
        }
    }

    private (IndependentTag Tag, Rect2D RegisteredHeadBox)? CreateFinalTag(
        Document doc,
        View view,
        TagTargetGroup group,
        ExtractedRevitElement primaryRevit,
        Dictionary<ElementDescriptor, ExtractedRevitElement> elementMap,
        FamilySymbol symbol,
        PlacementCandidate chosen,
        ViewCoordinateFrame frame,
        double elbowGap,
        Func<PlacementCandidate, Rect2D, PlacementCandidate> refine)
    {
        var rule = group.Rule;
        var depth = frame.ProjectDepth(primaryRevit.Descriptor.ModelAnchorPoint);
        var headScreen = chosen.HeadScreen;
        var head3D = RevitConverters.ToXyz(frame.UnprojectFromScreen(headScreen, depth));
        var orientation = ResolveRevitTagOrientation(rule, primaryRevit.Descriptor);

        IndependentTag? tag;
        try
        {
            // Create without leader first so get_BoundingBox(view) measures only the exact head/shelf extent
            tag = IndependentTag.Create(
                doc,
                symbol.Id,
                view.Id,
                primaryRevit.TagReference,
                false,
                orientation,
                head3D);
        }
        catch
        {
            return null;
        }

        if (tag == null)
        {
            return null;
        }

        if (rule.AutoShelfMode == AutoShelfMode.ByInstanceParameter &&
            !string.IsNullOrWhiteSpace(rule.ShelfLengthParameterName))
        {
            var shelfMm = _shelfSizing.ComputeTargetStep5ShelfSheetMm(primaryRevit.Descriptor, rule);
            var targetMm = rule.ShelfParameterIsModelUnits ? shelfMm * view.Scale : shelfMm;
            var internalFeet = UnitUtils.ConvertToInternalUnits(targetMm, UnitTypeId.Millimeters);

            var shelfParam = tag.LookupParameter(rule.ShelfLengthParameterName);
            if (shelfParam != null && !shelfParam.IsReadOnly && shelfParam.StorageType == StorageType.Double)
            {
                shelfParam.Set(internalFeet);
            }
            // A type parameter is shared by existing annotations. Never edit it in instance mode.
        }

        tag.TagHeadPosition = head3D;
        doc.Regenerate();

        if (group.Elements.Count > 1)
        {
            tag.AddReferences(group.Elements.Skip(1).Select(d => elementMap[d].TagReference).ToList());
            doc.Regenerate();
        }
        if (rule.HasLeader && rule.AutoShelfMode != AutoShelfMode.None)
        {
            ExistingTagNormalizer.FitPlacedShelf(doc, view, tag, symbol, rule);
            symbol = (FamilySymbol)doc.GetElement(tag.GetTypeId());
            tag.TagHeadPosition = head3D;
            doc.Regenerate();
        }

        var measured = RevitConverters.ProjectBoundingBox(tag.get_BoundingBox(view), frame);
        var box = measured is Rect2D bounds && bounds.Width > 1e-4 &&
                  bounds.Width <= Math.Max(chosen.TagBoxScreen.Width * 2, frame.SheetMmToModelFeet(20)) &&
                  bounds.Height <= Math.Max(chosen.TagBoxScreen.Height * 3, frame.SheetMmToModelFeet(15))
            ? bounds : chosen.TagBoxScreen;
        if (rule.HasLeader)
        {
            var width = ExistingTagNormalizer.ShelfWidthMm(tag, symbol, view.Scale);
            if (rule.AutoShelfMode == AutoShelfMode.ByInstanceParameter &&
                tag.LookupParameter(rule.ShelfLengthParameterName) is { StorageType: StorageType.Double } instance)
                width = UnitConvert.FeetToMm(instance.AsDouble()) / (rule.ShelfParameterIsModelUnits ? view.Scale : 1);
            if (width is > 0)
            {
                var length = frame.SheetMmToModelFeet(width.Value);
                var start = LeaderGeometry.FindShelfStart(tag, view, frame, headScreen, length);
                box = TagNormalization.ShelfBounds(box, headScreen, length, symbol.FamilyName, start);
            }
            var aligned = TagNormalization.AlignShelf(chosen, headScreen, box, elbowGap);
            chosen = refine(aligned, (measured ?? box).Translate(aligned.HeadScreen - headScreen));
        }
        else chosen = refine(chosen with { TagBoxScreen = box }, measured ?? box);
        var alignedHeadScreen = chosen.HeadScreen;
        var registeredHeadBox = chosen.TagBoxScreen;
        var alignedHead3D = RevitConverters.ToXyz(frame.UnprojectFromScreen(alignedHeadScreen, depth));
        tag.TagHeadPosition = alignedHead3D;

        if (rule.HasLeader)
        {
            tag.HasLeader = true;
            tag.TagHeadPosition = alignedHead3D;
            var useFree = rule.LeaderEndCondition == LeaderEndConditionMode.Free;
            if (group.Elements.Count > 1 && tag.MergeElbows) tag.MergeElbows = false;
            XYZ Elbow(XYZ target)
            {
                var x = frame.ProjectToScreen(RevitConverters.ToVec3(target)).X;
                var knee = group.Elements.Count > 1 ? chosen.BranchElbow(x) : chosen.ElbowScreen;
                return RevitConverters.ToXyz(frame.UnprojectFromScreen(knee, depth));
            }

            if (useFree)
            {
                tag.LeaderEndCondition = LeaderEndCondition.Free;
                doc.Regenerate();

                var refs = tag.GetTaggedReferences();
                for (var i = 0; i < refs.Count; i++)
                {
                    var r = refs[i];
                    var targetId = r.LinkedElementId != ElementId.InvalidElementId
                        ? r.LinkedElementId.Value
                        : r.ElementId.Value;

                    var elemDesc = group.Elements.FirstOrDefault(e => e.ElementId == targetId)
                                   ?? (i < group.Elements.Count ? group.Elements[i] : primaryRevit.Descriptor);
                    var end3D = rule.AnchorAtTerminalEnd && elemDesc.ModelTerminalEndPoint.HasValue
                        ? RevitConverters.ToXyz(elemDesc.ModelTerminalEndPoint.Value)
                        : ReferenceEquals(elemDesc, primaryRevit.Descriptor)
                            ? RevitConverters.ToXyz(elemDesc.LeaderTarget(chosen.AnchorScreen, frame))
                            : (elemDesc.IsLinear && !elemDesc.IsVertical
                                ? RevitConverters.ToXyz(elemDesc.LeaderTarget(chosen.AnchorScreen, frame))
                                : RevitConverters.ToXyz(elemDesc.ModelAnchorPoint));

                    tag.SetLeaderEnd(r, end3D);
                    tag.SetLeaderElbow(r, Elbow(end3D));
                }
            }
            else
            {
                tag.LeaderEndCondition = LeaderEndCondition.Attached;
                doc.Regenerate();

                foreach (var r in tag.GetTaggedReferences())
                {
                    tag.SetLeaderElbow(r, Elbow(group.Elements.Count > 1 ? TagOperations.Anchor(doc, r) : alignedHead3D));
                }
            }

            tag.TagHeadPosition = alignedHead3D;
        }
        else if (rule.LeaderlessOrientation == TagOrientationMode.AlongElement &&
                 primaryRevit.Descriptor.ScreenLineStart.HasValue &&
                 primaryRevit.Descriptor.ScreenLineEnd.HasValue)
        {
            var delta = primaryRevit.Descriptor.ScreenLineEnd.Value - primaryRevit.Descriptor.ScreenLineStart.Value;
            if (delta.Length > 1e-6)
            {
                var angle = Math.Atan2(delta.Y, delta.X);
                if (angle > Math.PI * 0.5) angle -= Math.PI;
                if (angle < -Math.PI * 0.5) angle += Math.PI;

                if (Math.Abs(angle) > 0.08 && Math.Abs(Math.Abs(angle) - Math.PI * 0.5) > 0.08)
                {
                    try
                    {
                        var axis = Line.CreateBound(alignedHead3D, alignedHead3D + view.ViewDirection);
                        ElementTransformUtils.RotateElement(doc, tag.Id, axis, angle);
                    }
                    catch
                    {
                        // Tag family may restrict arbitrary rotation
                    }
                }
            }
        }

        return (tag, registeredHeadBox);
    }

    private static TagOrientation ResolveRevitTagOrientation(TaggingRule rule, ElementDescriptor element)
    {
        if (rule.HasLeader)
        {
            return TagOrientation.Horizontal;
        }

        return rule.LeaderlessOrientation switch
        {
            TagOrientationMode.Vertical => TagOrientation.Vertical,
            TagOrientationMode.AlongElement when element.ScreenLineStart.HasValue && element.ScreenLineEnd.HasValue =>
                Math.Abs(element.ScreenLineEnd.Value.Y - element.ScreenLineStart.Value.Y) >
                Math.Abs(element.ScreenLineEnd.Value.X - element.ScreenLineStart.Value.X) * 1.4
                    ? TagOrientation.Vertical
                    : TagOrientation.Horizontal,
            _ => TagOrientation.Horizontal
        };
    }

    private (FamilySymbol? Symbol, bool WasAutoCreated) ResolveTagSymbol(
        Document doc,
        int viewScale,
        TaggingRule rule,
        ElementDescriptor element,
        bool isLeftSide,
        Dictionary<string, List<(TagSymbolDescriptor Descriptor, FamilySymbol Symbol)>> catalog)
    {
        var preferredTypeSpec = isLeftSide && !string.IsNullOrWhiteSpace(rule.TagTypeLeft)
            ? rule.TagTypeLeft
            : (!isLeftSide && !string.IsNullOrWhiteSpace(rule.TagTypeRight)
                ? rule.TagTypeRight
                : rule.TagTypeName);

        if (rule.Id == "vk-water-plan-risers" && element.IsVertical &&
            preferredTypeSpec == "Сокращение_Номер стояка_Внешний диаметр_Толщина стенки_13" &&
            (!element.TryGetParameterValue("ADSK_Номер стояка", ParameterScope.InstanceOrType, out _, out var number)
                || string.IsNullOrWhiteSpace(number) || number.Trim() == "?"))
            preferredTypeSpec = "Сокращение_Диаметр_13";

        const StringSplitOptions split = StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries;
        var typeSpec = preferredTypeSpec == rule.TagTypeName && ShelfSizingService.UseTerminalTypeName(element, rule)
            ? "Имя типоразмера_25"
            : $"{preferredTypeSpec}|{rule.TagTypeName}";
        var types = typeSpec.Split('|', split)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var byLength = rule.AutoShelfMode == AutoShelfMode.ByTypeName;
        var target = byLength ? _shelfSizing.ComputeTargetStep5ShelfSheetMm(element, rule) : 0;

        foreach (var family in (rule.TagFamilyName ?? string.Empty).Split('|', split))
        {
            if (!catalog.TryGetValue(family, out var entries) || entries.Count == 0) continue;
            if (types.Length == 0)
            {
                if (entries.Count == 1) return (entries[0].Symbol, false);
                continue;
            }

            foreach (var type in types)
            {
                if (byLength)
                {
                    var match = TryGetOrCreateStep5Symbol(doc, viewScale, target, type, entries);
                    if (match.Symbol != null) return match;

                    var descriptor = _shelfSizing.SelectBestSymbolByShelfLength(
                        entries.Select(x => x.Descriptor).ToList(), target, type);
                    if (descriptor != null)
                        return (entries.First(x => x.Descriptor.SymbolId == descriptor.SymbolId).Symbol, false);
                }
                else
                {
                    var exact = entries.FirstOrDefault(x =>
                        string.Equals(x.Descriptor.TypeName, type, StringComparison.OrdinalIgnoreCase));
                    if (exact.Symbol != null) return (exact.Symbol, false);
                }
            }
        }

        // Skip a missing requested label rather than placing an unrelated parameter from the same family.
        return (null, false);
    }

    private static (FamilySymbol? Symbol, bool WasAutoCreated) TryGetOrCreateStep5Symbol(
        Document doc,
        int viewScale,
        double targetStep5Mm,
        string? preferredBaseTypeName,
        List<(TagSymbolDescriptor Descriptor, FamilySymbol Symbol)> familyEntries)
    {
        var prefix = !string.IsNullOrWhiteSpace(preferredBaseTypeName)
            ? ShelfSizingService.ExtractPrefixBeforeLengthForCatalog(preferredBaseTypeName)
            : string.Empty;

        var prefixGroup = familyEntries
            .Where(x => x.Descriptor.ParsedShelfLengthMm.HasValue)
            .ToList();

        if (!string.IsNullOrEmpty(prefix))
        {
            var matching = prefixGroup
                .Where(x => ShelfSizingService.ExtractPrefixBeforeLengthForCatalog(x.Descriptor.TypeName)
                    .Equals(prefix, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matching.Count > 0)
            {
                prefixGroup = matching;
            }
            else
            {
                // Base type has no numeric shelf suffix yet (e.g. Выпуск_Сокращение_Номер выпуска_Диаметр)
                prefixGroup = new List<(TagSymbolDescriptor Descriptor, FamilySymbol Symbol)>();
            }
        }

        (TagSymbolDescriptor Descriptor, FamilySymbol Symbol) template;
        double templateLenMm;
        if (prefixGroup.Count > 0)
        {
            // Exact step-5 match already exists?
            var exactStep5 = prefixGroup.FirstOrDefault(x =>
                Math.Abs(x.Descriptor.ParsedShelfLengthMm!.Value - targetStep5Mm) <= 0.5);
            if (exactStep5.Symbol != null)
            {
                return (exactStep5.Symbol, false);
            }

            // Pick closest template from same prefix group to duplicate
            template = prefixGroup
                .OrderBy(x => Math.Abs(x.Descriptor.ParsedShelfLengthMm!.Value - targetStep5Mm))
                .First();
            templateLenMm = template.Descriptor.ParsedShelfLengthMm!.Value;
        }
        else if (!string.IsNullOrWhiteSpace(preferredBaseTypeName))
        {
            template = familyEntries.FirstOrDefault(x =>
                string.Equals(x.Descriptor.TypeName, preferredBaseTypeName, StringComparison.OrdinalIgnoreCase));
            if (template.Symbol == null)
            {
                return (null, false);
            }
            templateLenMm = 0;
        }
        else
        {
            return (null, false);
        }

        var newTypeName = ShelfSizingService.BuildTypeNameWithShelfLength(template.Descriptor.TypeName, targetStep5Mm);
        if (string.IsNullOrWhiteSpace(newTypeName))
        {
            return (null, false);
        }

        var alreadyNamed = familyEntries.FirstOrDefault(x =>
            string.Equals(x.Descriptor.TypeName, newTypeName, StringComparison.OrdinalIgnoreCase));
        if (alreadyNamed.Symbol != null)
        {
            return (alreadyNamed.Symbol, false);
        }

        var shelfParamInfo = FindWritableShelfLengthParameter(template.Symbol, templateLenMm, viewScale);
        if (shelfParamInfo == null)
        {
            // Family type has no editable shelf length parameter; fall back to standard selector
            return (null, false);
        }

        try
        {
            var duplicated = template.Symbol.Duplicate(newTypeName) as FamilySymbol;
            if (duplicated == null)
            {
                return (null, false);
            }

            var targetMm = shelfParamInfo.Value.IsModelUnits
                ? targetStep5Mm * Math.Max(1, viewScale)
                : targetStep5Mm;
            var internalFeet = UnitUtils.ConvertToInternalUnits(targetMm, UnitTypeId.Millimeters);

            var dupParam = duplicated.LookupParameter(shelfParamInfo.Value.ParameterName);
            if (dupParam == null || dupParam.IsReadOnly || dupParam.StorageType != StorageType.Double)
            {
                return (null, false);
            }

            dupParam.Set(internalFeet);
            if (!duplicated.IsActive)
            {
                duplicated.Activate();
            }
            doc.Regenerate();

            var newDesc = new TagSymbolDescriptor
            {
                SymbolId = duplicated.Id.Value,
                FamilyName = template.Descriptor.FamilyName,
                TypeName = newTypeName,
                ParsedShelfLengthMm = targetStep5Mm
            };
            familyEntries.Add((newDesc, duplicated));
            return (duplicated, true);
        }
        catch
        {
            return (null, false);
        }
    }

    private static (string ParameterName, bool IsModelUnits)? FindWritableShelfLengthParameter(
        FamilySymbol symbol,
        double expectedSheetMm,
        int viewScale)
    {
        var preferredNames = new[]
        {
            "Длина полки",
            "ADSK_Длина полки",
            "Полка",
            "Ширина полки",
            "L полки",
            "Длина выноски",
            "Длина текста",
            "Длина",
            "Ширина"
        };

        foreach (var name in preferredNames)
        {
            var p = symbol.LookupParameter(name);
            if (p != null && !p.IsReadOnly && p.StorageType == StorageType.Double)
            {
                var curMm = UnitUtils.ConvertFromInternalUnits(p.AsDouble(), UnitTypeId.Millimeters);
                var isModelUnits = viewScale > 1 &&
                                   (expectedSheetMm > 0
                                       ? curMm > expectedSheetMm * 1.8 &&
                                         Math.Abs(curMm - expectedSheetMm * viewScale) <= Math.Max(5.0, expectedSheetMm * viewScale * 0.2)
                                       : curMm > 300.0);
                return (p.Definition.Name, isModelUnits);
            }
        }

        if (expectedSheetMm <= 0)
        {
            return null;
        }

        // Generic fallback: match any editable length double parameter whose current value equals expectedSheetMm (or scaled)
        foreach (Parameter p in symbol.Parameters)
        {
            if (p.IsReadOnly || p.StorageType != StorageType.Double)
            {
                continue;
            }

            var curMm = UnitUtils.ConvertFromInternalUnits(p.AsDouble(), UnitTypeId.Millimeters);
            if (Math.Abs(curMm - expectedSheetMm) <= 0.6)
            {
                return (p.Definition.Name, false);
            }
            if (viewScale > 1 && Math.Abs(curMm - expectedSheetMm * viewScale) <= Math.Max(5.0, expectedSheetMm * viewScale * 0.1))
            {
                return (p.Definition.Name, true);
            }
        }

        return null;
    }

    private static Dictionary<string, List<(TagSymbolDescriptor Descriptor, FamilySymbol Symbol)>> BuildTagSymbolCatalog(Document doc)
    {
        var result = new Dictionary<string, List<(TagSymbolDescriptor, FamilySymbol)>>(StringComparer.OrdinalIgnoreCase);

        var symbols = new FilteredElementCollector(doc)
            .OfClass(typeof(FamilySymbol))
            .Cast<FamilySymbol>()
            .Where(fs => fs.Category?.CategoryType == CategoryType.Annotation);

        foreach (var fs in symbols)
        {
            var famName = fs.FamilyName ?? string.Empty;
            if (string.IsNullOrWhiteSpace(famName))
            {
                continue;
            }

            if (!result.TryGetValue(famName, out var list))
            {
                list = new List<(TagSymbolDescriptor, FamilySymbol)>();
                result[famName] = list;
            }

            var desc = new TagSymbolDescriptor
            {
                SymbolId = fs.Id.Value,
                FamilyName = famName,
                TypeName = fs.Name ?? string.Empty,
                ParsedShelfLengthMm = ShelfSizingService.ParseShelfLengthFromTypeName(fs.Name)
            };
            list.Add((desc, fs));
        }

        return result;
    }

    private static RuleExecutionSummary GetOrCreateRuleSummary(TaggingRunReport report, TaggingRule rule)
    {
        var summary = report.RuleSummaries.FirstOrDefault(s =>
            string.Equals(s.RuleId, rule.Id, StringComparison.OrdinalIgnoreCase));
        if (summary != null)
        {
            return summary;
        }

        summary = new RuleExecutionSummary
        {
            RuleId = rule.Id,
            RuleName = rule.Name,
            Priority = rule.Priority
        };
        report.RuleSummaries.Add(summary);
        return summary;
    }

    private static SheetPointMm ToSheetPointMm(Vec2 pt, ViewCoordinateFrame frame) => new()
    {
        X = Math.Round(frame.ModelFeetToSheetMm(pt.X), 1),
        Y = Math.Round(frame.ModelFeetToSheetMm(pt.Y), 1)
    };

    private static SheetRectMm ToSheetRectMm(Rect2D rect, ViewCoordinateFrame frame) => new()
    {
        MinX = Math.Round(frame.ModelFeetToSheetMm(rect.MinX), 1),
        MinY = Math.Round(frame.ModelFeetToSheetMm(rect.MinY), 1),
        MaxX = Math.Round(frame.ModelFeetToSheetMm(rect.MaxX), 1),
        MaxY = Math.Round(frame.ModelFeetToSheetMm(rect.MaxY), 1)
    };

    private static void RecordSkip(
        ElementDescriptor desc,
        View view,
        TaggingRule rule,
        SkipReason reason,
        string details,
        ViewProcessingResult viewResult,
        TaggingRunReport report)
    {
        switch (reason)
        {
            case SkipReason.AlreadyTagged:
                viewResult.ElementsSkippedAlreadyTagged++;
                break;
            case SkipReason.MissingRequiredParameter:
            case SkipReason.EmptyRequiredParameter:
                viewResult.ElementsSkippedMissingOrEmptyParams++;
                break;
            default:
                viewResult.ElementsSkippedOther++;
                break;
        }

        report.SkippedElements.Add(new SkippedElementInfo
        {
            ViewId = view.Id.Value,
            ViewName = view.Name,
            ElementId = desc.ElementId,
            LinkInstanceId = desc.LinkInstanceId,
            ElementCategory = desc.CategoryName,
            ElementName = desc.ElementDisplayName,
            RuleId = rule.Id,
            RuleName = rule.Name,
            Reason = reason,
            Details = details
        });
    }
}
