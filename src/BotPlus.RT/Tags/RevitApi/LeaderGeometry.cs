using Autodesk.Revit.DB;
using BotPlus.RT.Tags.Core.Geometry;
using BotPlus.RT.Tags.Core.Services;

namespace BotPlus.RT.Tags.RevitApi;

internal static class LeaderGeometry
{
    // Caller owns the rollback-only subtransaction. Revit can retain the original
    // leader extent in the bounding box even after HasLeader is switched off.
    internal static Rect2D IsolatedBounds(Document doc, View view, IndependentTag tag, ViewCoordinateFrame frame)
    {
        var head = tag.TagHeadPosition;
        if (tag.HasLeader)
        {
            if (tag.LeaderEndCondition == LeaderEndCondition.Free)
            {
                foreach (var reference in tag.GetTaggedReferences().Where(tag.IsLeaderVisible))
                {
                    if (tag.HasLeaderElbow(reference)) tag.SetLeaderElbow(reference, head);
                    tag.SetLeaderEnd(reference, head);
                }
            }
            tag.HasLeader = false;
        }
        doc.Regenerate();
        var measured = RevitConverters.ProjectBoundingBox(tag.get_BoundingBox(view), frame);
        if (measured is not Rect2D box || box.Width <= 0)
            throw new InvalidOperationException("не удалось измерить границы головки марки");
        var shift = frame.ProjectToScreen(RevitConverters.ToVec3(head)) -
                    frame.ProjectToScreen(RevitConverters.ToVec3(tag.TagHeadPosition));
        return box.Translate(shift);
    }

    // Read while leaders are hidden, so an annotation line cannot be confused with a leader.
    internal static double? FindShelfStart(IndependentTag tag, View view, ViewCoordinateFrame frame,
        Vec2 head, double width)
    {
        var tolerance = frame.SheetMmToModelFeet(0.05);
        double? Find(GeometryElement geometry)
        {
            foreach (var item in geometry)
            {
                if (item is GeometryInstance instance && instance.GetInstanceGeometry() is { } nested &&
                    Find(nested) is double start) return start;
                if (item is not Line { IsBound: true } line) continue;
                var a = frame.ProjectToScreen(RevitConverters.ToVec3(line.GetEndPoint(0)));
                var b = frame.ProjectToScreen(RevitConverters.ToVec3(line.GetEndPoint(1)));
                if (Math.Abs(a.Y - head.Y) > tolerance || Math.Abs(b.Y - head.Y) > tolerance ||
                    Math.Abs(Math.Abs(a.X - b.X) - width) > tolerance) continue;
                var left = Math.Min(a.X, b.X);
                if (head.X >= left - tolerance && head.X <= left + width + tolerance) return left;
            }
            return null;
        }
        try
        {
            using var options = new Options { View = view, IncludeNonVisibleObjects = false };
            return tag.get_Geometry(options) is { } geometry ? Find(geometry) : null;
        }
        catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
        catch (Autodesk.Revit.Exceptions.ApplicationException) { return null; }
    }

    internal static void VerifyPlacement(IndependentTag tag, ViewCoordinateFrame frame, PlacementCandidate planned, int count)
    {
        Vec2 Project(XYZ point) => frame.ProjectToScreen(RevitConverters.ToVec3(point));
        if (!tag.HasLeader || Project(tag.TagHeadPosition).DistanceTo(planned.HeadScreen) > 1e-6)
            throw new InvalidOperationException("Revit сместил марку или отключил выноску.");
        var references = tag.GetTaggedReferences();
        if (references.Count != count)
            throw new InvalidOperationException("Семейство не поддерживает объединение выбранных элементов.");
        foreach (var reference in references)
        {
            var expected = planned.ElbowScreen;
            if (count > 1)
            {
                var end = tag.LeaderEndCondition == LeaderEndCondition.Free
                    ? tag.GetLeaderEnd(reference) : TagOperations.Anchor(tag.Document, reference);
                expected = planned.BranchElbow(Project(end).X);
            }
            if (!tag.IsLeaderVisible(reference) || !tag.HasLeaderElbow(reference) ||
                Project(tag.GetLeaderElbow(reference)).DistanceTo(expected) > 1e-6)
                throw new InvalidOperationException("Revit не сохранил боковой выход выноски.");
        }
    }

    internal static int Normalize(Document doc, View view, IndependentTag tag)
    {
        if (!tag.HasLeader || !tag.GetTaggedReferences().Any(x => tag.IsLeaderVisible(x) && tag.HasLeaderElbow(x)))
            return 0;

        var frame = RevitViewAdapter.BuildViewFrame(view);
        Vec2 Project(XYZ p) => frame.ProjectToScreen(RevitConverters.ToVec3(p));
        var head = Project(tag.TagHeadPosition);
        var limit = frame.SheetMmToModelFeet(TagNormalization.MaxElbowLengthMm);
        var symbol = (FamilySymbol)doc.GetElement(tag.GetTypeId());
        var oneMm = frame.SheetMmToModelFeet(1);
        var width = ExistingTagNormalizer.ShelfWidthMm(tag, symbol, view.Scale).GetValueOrDefault() * oneMm;
        var hasShelf = width > 0 && tag.TagOrientation == TagOrientation.Horizontal;
        Rect2D box;
        double? lineStart = null;
        using (var probe = new SubTransaction(doc))
        {
            probe.Start();
            box = IsolatedBounds(doc, view, tag, frame);
            if (hasShelf)
            {
                var isolatedHead = Project(tag.TagHeadPosition);
                lineStart = FindShelfStart(tag, view, frame, isolatedHead, width) + (head.X - isolatedHead.X);
            }
            probe.RollBack();
        }
        if (hasShelf)
            box = TagNormalization.ShelfBounds(box, head, width, symbol.FamilyName, lineStart);
        else if (tag.TagOrientation == TagOrientation.Horizontal)
        {
            var text = tag.TagText;
            if (!string.IsNullOrWhiteSpace(text))
            {
                var estimate = new ShelfSizingService().EstimateTextWidthSheetMm(text, ExistingTagNormalizer.FontHeightMm(tag, symbol));
                box = TagNormalization.TextOnlyBounds(box, head, frame.SheetMmToModelFeet(estimate));
            }
        }

        // Capture every target before changing merged elbows, which can move together.
        var targets = tag.GetTaggedReferences()
            .Where(x => tag.IsLeaderVisible(x) && tag.HasLeaderElbow(x))
            .Select(x => (Reference: x, Point: tag.GetLeaderElbow(x))).ToList();
        double EndX(Reference reference)
        {
            if (tag.LeaderEndCondition == LeaderEndCondition.Free)
                return Project(tag.GetLeaderEnd(reference)).X;
            return Project(TagOperations.Anchor(doc, reference)).X;
        }
        var merged = hasShelf && targets.Count > 1 && tag.MergeElbows
            ? targets.Average(t => EndX(t.Reference)) : (double?)null;
        var changes = targets.Select(t =>
        {
            var old = Project(t.Point);
            var expected = hasShelf && old.X >= box.MinX - 1e-8 && old.X <= box.MaxX + 1e-8
                ? TagNormalization.ShelfElbow(old, head, box, merged ?? EndX(t.Reference), oneMm)
                : TagNormalization.HorizontalElbow(old, head, box, limit);
            if (hasShelf && targets.Count > 1 && !merged.HasValue)
            {
                var gap = Math.Max(box.MinX - expected.X, expected.X - box.MaxX);
                expected = TagNormalization.SideElbow(box, head, EndX(t.Reference), gap, expected.X);
            }
            return (t.Reference, t.Point, Old: old, Expected: expected);
        }).ToList();
        var count = 0;
        foreach (var (reference, point, old, target) in changes)
        {
            if (old == target) continue;
            var depth = frame.ProjectDepth(RevitConverters.ToVec3(point));
            tag.SetLeaderElbow(reference, RevitConverters.ToXyz(frame.UnprojectFromScreen(target, depth)));
            count++;
        }
        if (count == 0) return 0;
        doc.Regenerate();
        if (Project(tag.TagHeadPosition).DistanceTo(head) > 1e-6)
            throw new InvalidOperationException("при правке перегиба сместилась марка");
        foreach (var (reference, _, _, expected) in changes)
        {
            if (!tag.HasLeaderElbow(reference) || Project(tag.GetLeaderElbow(reference)).DistanceTo(expected) > 1e-6)
                throw new InvalidOperationException("Revit не сохранил горизонтальный перегиб");
        }
        return count;
    }
}
