using Autodesk.Revit.DB;
using BotPlus.RT.Tags.Core.Geometry;
using BotPlus.RT.Tags.Core.Services;

namespace BotPlus.RT.Tags.RevitApi;

internal sealed class CompactTagPass(Document doc, View view, ITaggingProgressSink progress, bool shorten, bool resolveCrossings, double minMm, double maxMm)
{
    private readonly ViewCoordinateFrame _frame = RevitViewAdapter.BuildViewFrame(view);
    private Vec2 Project(XYZ p) => _frame.ProjectToScreen(RevitConverters.ToVec3(p));
    private XYZ AtDepth(Vec2 p, XYZ original) => RevitConverters.ToXyz(
        _frame.UnprojectFromScreen(p, _frame.ProjectDepth(RevitConverters.ToVec3(original))));

    private CompactTag? Read(IndependentTag tag)
    {
        if (tag.Pinned || tag.IsOrphaned || tag.GroupId != ElementId.InvalidElementId ||
            tag.TagOrientation != TagOrientation.Horizontal || !tag.HasLeader ||
            tag.LeaderEndCondition != LeaderEndCondition.Free) return null;
        var refs = tag.GetTaggedReferences();
        if (refs.Count != 1 || !tag.IsLeaderVisible(refs[0]) || !tag.HasLeaderElbow(refs[0])) return null;
        var reference = refs[0];
        var tip = Project(tag.GetLeaderEnd(reference));
        var knee = Project(tag.GetLeaderElbow(reference));
        var head = Project(tag.TagHeadPosition);
        var symbol = (FamilySymbol)doc.GetElement(tag.GetTypeId());
        var mm = _frame.SheetMmToModelFeet(1);
        var width = ExistingTagNormalizer.ShelfWidthMm(tag, symbol, view.Scale).GetValueOrDefault() * mm;
        var text = tag.TagText;
        var font = ExistingTagNormalizer.FontHeightMm(tag, symbol);
        var estimate = new ShelfSizingService().EstimateTextWidthSheetMm(text, font) * mm;
        using var probe = new SubTransaction(doc);
        probe.Start();
        var box = LeaderGeometry.IsolatedBounds(doc, view, tag, _frame);
        if (width > 0)
        {
            var isolatedHead = Project(tag.TagHeadPosition);
            var start = LeaderGeometry.FindShelfStart(tag, view, _frame, isolatedHead, width) + (head.X - isolatedHead.X);
            box = TagNormalization.ShelfBounds(box, head, width, symbol.FamilyName, start);
        }
        else
        {
            box = TagNormalization.TextOnlyBounds(box, head, estimate);
            var span = Math.Max(box.Width, estimate * 1.35);
            box = Rect2D.FromCenterAndSize(box.Center, span, box.Height);
        }
        probe.RollBack();
        // Revit returns a world-axis box. Its projected height can include the full
        // width of a horizontal label on an axonometric view.
        var textHeight = mm * font * 1.5 * (1 + text.Count(ch => ch == '\n'));
        var height = Math.Clamp(box.Height, textHeight, textHeight + 2 * mm);
        var centerY = Math.Clamp(box.Center.Y, head.Y - height / 2, head.Y + height / 2);
        box = Rect2D.FromCenterAndSize(new Vec2(box.Center.X, centerY), box.Width, height);
        return new CompactTag(tag.Id.Value, reference.ElementId.Value, tip, knee, head, box);
    }

    private void Move(CompactTag layout)
    {
        using var item = new SubTransaction(doc);
        item.Start();
        var tag = (IndependentTag)doc.GetElement(new ElementId(layout.Id));
        var reference = tag.GetTaggedReferences().Single();
        var end = tag.GetLeaderEnd(reference);
        var text = tag.TagText;
        var knee = AtDepth(layout.Knee, tag.GetLeaderElbow(reference));
        tag.TagHeadPosition = AtDepth(layout.Head, tag.TagHeadPosition);
        tag.SetLeaderEnd(reference, end);
        tag.SetLeaderElbow(reference, knee);
        doc.Regenerate();
        if (!tag.HasLeaderElbow(reference) || !tag.GetLeaderEnd(reference).IsAlmostEqualTo(end) ||
            Project(tag.TagHeadPosition).DistanceTo(layout.Head) > 1e-6 ||
            Project(tag.GetLeaderElbow(reference)).DistanceTo(layout.Knee) > 1e-6 || tag.TagText != text)
            throw new InvalidOperationException("Revit изменил привязку, подпись или перегиб");
        if (item.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit отклонил перенос");
    }

    internal (int Moved, int Blocked, int Excluded) Run(List<ElementId> ids, HashSet<long> changed, List<string> errors)
    {
        var current = new Dictionary<long, CompactTag>();
        var moved = new HashSet<long>();
        void Error(long id, Exception ex)
        {
            if (errors.Count < 10) errors.Add($"#{id} — {ex.Message}");
        }

        for (int i = 0; i < ids.Count; i++)
        {
            progress.ReportProgress(i, ids.Count * 2, $"Измерение марок · {view.Name}");
            if (progress.IsCancellationRequested) return default;
            try
            {
                if (Read((IndependentTag)doc.GetElement(ids[i])) is { } entry) current.Add(entry.Id, entry);
            }
            catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
            catch (Exception ex) { Error(ids[i].Value, ex); }
        }
        if (current.Count == 0) return (0, 0, ids.Count);
        var snapshot = RevitViewAdapter.CaptureViewSnapshot(doc, view, current.Keys.ToHashSet());
        var planner = new CompactTagLayout(_frame.SheetMmToModelFeet(1), snapshot.CropBoxScreen,
            snapshot.Obstacles, snapshot.ModelCurveObstacles, snapshot.ExistingLeaderSegments, snapshot.Section, shorten, resolveCrossings, minMm, maxMm);
        // Keep original positions occupied until Revit accepts each move. Revisit
        // blocked tags once the longer leaders have released their space.
        var order = current.Values.OrderByDescending(t => current.Values.Any(o => o.Id != t.Id && t.Leg.ConflictsWith(o.Leg)))
            .ThenByDescending(t => t.Leg.Length).ThenBy(t => t.Id).Select(t => t.Id).ToArray();
        for (int pass = 0; pass < 2; pass++)
        {
            int before = moved.Count;
            for (int i = 0; i < order.Length; i++)
            {
                var id = order[i];
                if (moved.Contains(id)) continue;
                progress.ReportProgress(ids.Count + i, ids.Count * 2, $"Компактная расстановка · {view.Name}");
                if (progress.IsCancellationRequested) return default;
                try
                {
                    var partner = !resolveCrossings ? null : current.Values.FirstOrDefault(t => t.Id != id && !moved.Contains(t.Id)
                        && current[id].Leg.ConflictsWith(t.Leg));
                    if (partner != null && planner.FindPair(current[id], partner, current.Values) is { } pair)
                    {
                        using var both = new SubTransaction(doc);
                        both.Start();
                        Move(pair.A);
                        Move(pair.B);
                        if (both.Commit() != TransactionStatus.Committed)
                            throw new InvalidOperationException("Revit отклонил перенос пары");
                        foreach (var placement in new[] { pair.A, pair.B })
                        {
                            current[placement.Id] = placement;
                            changed.Add(placement.Id);
                            moved.Add(placement.Id);
                        }
                        continue;
                    }
                    if (planner.Find(current[id], current.Values) is not { } next) continue;
                    Move(next);
                    current[id] = next;
                    changed.Add(id);
                    moved.Add(id);
                }
                catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
                catch (Exception ex) { Error(id, ex); }
            }
            if (moved.Count == before) break;
        }
        return (moved.Count, current.Values.Count(t => planner.HasConflict(t, current.Values)), ids.Count - current.Count);
    }
}
