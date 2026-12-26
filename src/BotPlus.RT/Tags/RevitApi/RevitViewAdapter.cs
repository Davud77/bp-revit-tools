using BotPlus.RT.Tags.Core.Geometry;
using BotPlus.RT.Tags.Core.Models;
using BotPlus.RT.Tags.Core.Services;
using Autodesk.Revit.DB;

namespace BotPlus.RT.Tags.RevitApi;

internal sealed record ViewTagSnapshot
{
    public required ViewCoordinateFrame Frame { get; init; }
    public SectionVolume? Section { get; init; }
    internal ViewTagSnapshot ForSection(bool enabled) => enabled || Section == null ? this : this with { Section = null };
    internal bool Inside3D(Vec2 p) => (Section?.Inside(p) ?? true) && (CropBoxScreen?.Contains(p) ?? true);
    internal bool Inside3D(Rect2D box) => (Section?.Inside(box) ?? true) && (CropBoxScreen?.ContainsRect(box) ?? true);
    public Rect2D? CropBoxScreen { get; init; }
    public Rect2D ModelContentBoundsScreen { get; init; }
    public required List<ObstacleRect> Obstacles { get; init; }
    public required List<ModelCurveObstacle> ModelCurveObstacles { get; init; }
    public required List<Segment2D> ExistingLeaderSegments { get; init; }
    public required Dictionary<(long LinkInstanceId, long ElementId), HashSet<string>> TaggedFamiliesByElement { get; init; }
}

internal static class RevitViewAdapter
{
    public static (bool IsSupported, ViewCategoryKind? Kind, ViewSkipReason? SkipReason, string? Details) ClassifyView(View view)
    {
        if (view.IsTemplate)
        {
            return (false, null, ViewSkipReason.ViewTemplate, "Выбран шаблон вида.");
        }

        if (view is View3D view3D)
        {
            if (view3D.IsPerspective)
            {
                return (false, null, ViewSkipReason.UnsupportedViewType, "Перспективные 3D-виды не поддерживаются для маркировки.");
            }
            return (true, ViewCategoryKind.Axonometric3D, null, null);
        }

        if (view is ViewPlan)
        {
            return view.ViewType switch
            {
                ViewType.FloorPlan or ViewType.CeilingPlan or ViewType.EngineeringPlan or ViewType.AreaPlan
                    => (true, ViewCategoryKind.Plan, null, null),
                _ => (false, null, ViewSkipReason.UnsupportedViewType, $"Тип плана '{view.ViewType}' не поддерживается.")
            };
        }

        if (view is ViewSection)
        {
            return view.ViewType switch
            {
                ViewType.Section or ViewType.Elevation or ViewType.Detail
                    => (true, ViewCategoryKind.SectionOrDetail, null, null),
                _ => (false, null, ViewSkipReason.UnsupportedViewType, $"Тип разреза '{view.ViewType}' не поддерживается.")
            };
        }

        return (false, null, ViewSkipReason.UnsupportedViewType, $"Тип вида '{view.ViewType}' не поддерживается.");
    }

    public static ViewCoordinateFrame BuildViewFrame(View view)
    {
        return new ViewCoordinateFrame(
            RevitConverters.ToVec3(view.Origin),
            RevitConverters.ToVec3(view.RightDirection),
            RevitConverters.ToVec3(view.UpDirection),
            RevitConverters.ToVec3(view.ViewDirection),
            view.Scale);
    }

    public static Rect2D? GetCropBoxScreenRect(View view, ViewCoordinateFrame frame)
    {
        if (!view.CropBoxActive)
        {
            return null;
        }

        return RevitConverters.ProjectBoundingBox(view.CropBox, frame);
    }

    public static (double? BottomZ, double? TopZ) GetViewPlanVerticalRange(Document doc, ViewPlan viewPlan)
    {
        try
        {
            var range = viewPlan.GetViewRange();
            var bottomId = range.GetLevelId(PlanViewPlane.ViewDepthPlane);
            if (bottomId == ElementId.InvalidElementId)
            {
                bottomId = range.GetLevelId(PlanViewPlane.BottomClipPlane);
            }
            var topId = range.GetLevelId(PlanViewPlane.TopClipPlane);

            double? bottomZ = null;
            if (bottomId != ElementId.InvalidElementId && doc.GetElement(bottomId) is Level bottomLvl)
            {
                var offset = range.GetLevelId(PlanViewPlane.ViewDepthPlane) != ElementId.InvalidElementId
                    ? range.GetOffset(PlanViewPlane.ViewDepthPlane)
                    : range.GetOffset(PlanViewPlane.BottomClipPlane);
                bottomZ = bottomLvl.Elevation + offset;
            }

            double? topZ = null;
            if (topId != ElementId.InvalidElementId && doc.GetElement(topId) is Level topLvl)
            {
                topZ = topLvl.Elevation + range.GetOffset(PlanViewPlane.TopClipPlane);
            }

            return (bottomZ, topZ);
        }
        catch
        {
            return (null, null);
        }
    }

    private static readonly HashSet<BuiltInCategory> CompactObstacleCategories = new()
    {
        BuiltInCategory.OST_PipeCurves,
        BuiltInCategory.OST_FlexPipeCurves,
        BuiltInCategory.OST_PipeAccessory,
        BuiltInCategory.OST_PipeFitting,
        BuiltInCategory.OST_DuctCurves,
        BuiltInCategory.OST_FlexDuctCurves,
        BuiltInCategory.OST_DuctAccessory,
        BuiltInCategory.OST_DuctTerminal,
        BuiltInCategory.OST_DuctFitting,
        BuiltInCategory.OST_MechanicalEquipment,
        BuiltInCategory.OST_PlumbingFixtures,
        BuiltInCategory.OST_Sprinklers,
        BuiltInCategory.OST_LightingFixtures,
        BuiltInCategory.OST_ElectricalFixtures,
        BuiltInCategory.OST_ElectricalEquipment,
        BuiltInCategory.OST_CableTray,
        BuiltInCategory.OST_Conduit,
        BuiltInCategory.OST_Columns,
        BuiltInCategory.OST_StructuralColumns
    };

    public static ViewTagSnapshot CaptureViewSnapshot(Document doc, View view, ISet<long>? movingTags = null)
    {
        var frame = BuildViewFrame(view);
        var cropRect = GetCropBoxScreenRect(view, frame);
        SectionVolume? section = null;
        if (view is View3D { IsSectionBoxActive: true } three)
        {
            using var box = three.GetSectionBox();
            var transform = box.Transform;
            section = new SectionVolume(RevitConverters.ToVec3(transform.Origin),
                RevitConverters.ToVec3(transform.BasisX), RevitConverters.ToVec3(transform.BasisY),
                RevitConverters.ToVec3(transform.BasisZ), RevitConverters.ToVec3(box.Min),
                RevitConverters.ToVec3(box.Max), frame);
        }
        var obstacles = new List<ObstacleRect>();
        var curveObstacles = new List<ModelCurveObstacle>();
        var existingLeaders = new List<Segment2D>();
        var taggedMap = new Dictionary<(long LinkInstanceId, long ElementId), HashSet<string>>();

        double modelMinX = double.PositiveInfinity, modelMinY = double.PositiveInfinity;
        double modelMaxX = double.NegativeInfinity, modelMaxY = double.NegativeInfinity;

        var collector = new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType();
        foreach (var elem in collector)
        {
            if (elem is IndependentTag tag)
            {
                if (movingTags?.Contains(tag.Id.Value) == true) continue;
                var familyName = GetTagFamilyName(doc, tag);
                foreach (var localId in tag.GetTaggedLocalElementIds())
                {
                    if (localId == ElementId.InvalidElementId) continue;
                    AddTaggedFamily(taggedMap, 0L, localId.Value, familyName);
                }

                foreach (var linkElemId in tag.GetTaggedElementIds())
                {
                    var hostOrLinkId = linkElemId.HostElementId != ElementId.InvalidElementId
                        ? linkElemId.HostElementId.Value
                        : 0L;
                    var targetId = linkElemId.LinkedElementId != ElementId.InvalidElementId
                        ? linkElemId.LinkedElementId.Value
                        : hostOrLinkId;
                    var linkInstId = linkElemId.LinkInstanceId != ElementId.InvalidElementId
                        ? linkElemId.LinkInstanceId.Value
                        : 0L;

                    if (targetId != 0L)
                    {
                        AddTaggedFamily(taggedMap, linkInstId, targetId, familyName);
                    }
                }

                var tagRect = RevitConverters.ProjectBoundingBox(tag.get_BoundingBox(view), frame);
                if (tagRect.HasValue)
                {
                    if (tag.HasLeader)
                    {
                        try
                        {
                            var headScreen = frame.ProjectToScreen(RevitConverters.ToVec3(tag.TagHeadPosition));
                            var compactWidth = Math.Min(tagRect.Value.Width, frame.SheetMmToModelFeet(35.0));
                            var compactHeight = Math.Min(tagRect.Value.Height, frame.SheetMmToModelFeet(8.0));
                            var headBox = Rect2D.FromCenterAndSize(headScreen, Math.Max(frame.SheetMmToModelFeet(6.0), compactWidth), Math.Max(frame.SheetMmToModelFeet(4.0), compactHeight));
                            obstacles.Add(new ObstacleRect(tag.Id.Value, ObstacleKind.ExistingTag, headBox, $"Марка #{tag.Id.Value}"));

                            foreach (var r in tag.GetTaggedReferences())
                            {
                                var elbow = tag.HasLeaderElbow(r) ? frame.ProjectToScreen(RevitConverters.ToVec3(tag.GetLeaderElbow(r))) : headScreen;
                                XYZ? endPt = null;
                                try { endPt = tag.GetLeaderEnd(r); } catch { /* Attached end */ }
                                if (endPt != null)
                                {
                                    var endScreen = frame.ProjectToScreen(RevitConverters.ToVec3(endPt));
                                    existingLeaders.Add(new Segment2D(endScreen, elbow));
                                }
                                existingLeaders.Add(new Segment2D(elbow, headScreen));
                            }
                        }
                        catch
                        {
                            obstacles.Add(new ObstacleRect(tag.Id.Value, ObstacleKind.ExistingTag, tagRect.Value, $"Марка #{tag.Id.Value}"));
                        }
                    }
                    else
                    {
                        obstacles.Add(new ObstacleRect(tag.Id.Value, ObstacleKind.ExistingTag, tagRect.Value, $"Марка #{tag.Id.Value}"));
                    }
                }
                continue;
            }

            if (elem is TextNote textNote)
            {
                var rect = RevitConverters.ProjectBoundingBox(textNote.get_BoundingBox(view), frame);
                if (rect.HasValue)
                {
                    obstacles.Add(new ObstacleRect(textNote.Id.Value, ObstacleKind.TextNote, rect.Value, "Текст"));
                }
                continue;
            }

            if (elem is Dimension dim)
            {
                var rect = RevitConverters.ProjectBoundingBox(dim.get_BoundingBox(view), frame);
                var maxDimSize = frame.SheetMmToModelFeet(45.0);
                if (rect.HasValue && rect.Value.Width <= maxDimSize && rect.Value.Height <= maxDimSize)
                {
                    obstacles.Add(new ObstacleRect(dim.Id.Value, ObstacleKind.Dimension, rect.Value, "Размер"));
                }
                continue;
            }

            if (elem is Grid grid)
            {
                // Sample thin corridor along the actual Grid curve instead of using BoundingBox
                // (an angled/rotated Grid BoundingBox can cover the entire building plan!)
                if (grid.Curve != null)
                {
                    var p0 = frame.ProjectToScreen(RevitConverters.ToVec3(grid.Curve.GetEndPoint(0)));
                    var p1 = frame.ProjectToScreen(RevitConverters.ToVec3(grid.Curve.GetEndPoint(1)));
                    var len = p0.DistanceTo(p1);
                    if (len > 1e-6)
                    {
                        var halfGrid = frame.SheetMmToModelFeet(0.35);
                        var steps = Math.Clamp((int)Math.Ceiling(len / frame.SheetMmToModelFeet(8.0)), 2, 24);
                        for (var s = 0; s <= steps; s++)
                        {
                            var t = (double)s / steps;
                            var pt = new Vec2(p0.X + (p1.X - p0.X) * t, p0.Y + (p1.Y - p0.Y) * t);
                            obstacles.Add(new ObstacleRect(
                                grid.Id.Value,
                                ObstacleKind.Grid,
                                Rect2D.FromCenterAndSize(pt, halfGrid * 2.0, halfGrid * 2.0),
                                $"Ось {grid.Name}"));
                        }
                    }
                }
                continue;
            }

            if (elem.Category == null || elem.Category.CategoryType != CategoryType.Model)
            {
                continue;
            }

            if (!CompactObstacleCategories.Contains(elem.Category.BuiltInCategory))
            {
                continue;
            }

            var modelRect = RevitConverters.ProjectBoundingBox(elem.get_BoundingBox(view), frame);
            if (!modelRect.HasValue)
            {
                continue;
            }

            // Update content bounds for Section/Detail exterior column calculation
            if (modelRect.Value.MinX < modelMinX) modelMinX = modelRect.Value.MinX;
            if (modelRect.Value.MinY < modelMinY) modelMinY = modelRect.Value.MinY;
            if (modelRect.Value.MaxX > modelMaxX) modelMaxX = modelRect.Value.MaxX;
            if (modelRect.Value.MaxY > modelMaxY) modelMaxY = modelRect.Value.MaxY;

            // Register exact continuous centerline segments for linear MEP curves so leaders cannot slip through sample gaps
            if (elem.Location is LocationCurve locCurve && locCurve.Curve != null)
            {
                var a = RevitConverters.ToVec3(locCurve.Curve.GetEndPoint(0));
                var b = RevitConverters.ToVec3(locCurve.Curve.GetEndPoint(1));
                if (section != null && !section.Clip(a, b, out a, out b)) continue;
                var p0 = frame.ProjectToScreen(a);
                var p1 = frame.ProjectToScreen(b);
                var segLen = p0.DistanceTo(p1);
                if (segLen > frame.SheetMmToModelFeet(1.0))
                {
                    curveObstacles.Add(new ModelCurveObstacle(
                        elem.Id.Value,
                        new Segment2D(p0, p1),
                        frame.SheetMmToModelFeet(0.9),
                        elem.Category.Name));
                    continue;
                }
            }

            // Skip abnormally large container boxes (>60 mm on sheet) that would falsely block open space
            var maxSheetSideFeet = frame.SheetMmToModelFeet(60.0);
            if (modelRect.Value.Width <= maxSheetSideFeet && modelRect.Value.Height <= maxSheetSideFeet)
            {
                obstacles.Add(new ObstacleRect(elem.Id.Value, ObstacleKind.ModelElement, modelRect.Value, elem.Category.Name));
            }
        }

        var contentBounds = cropRect
            ?? (!double.IsInfinity(modelMinX)
                ? new Rect2D(modelMinX, modelMinY, modelMaxX, modelMaxY)
                : new Rect2D(-10, -10, 10, 10));

        return new ViewTagSnapshot
        {
            Frame = frame,
            Section = section,
            CropBoxScreen = cropRect,
            ModelContentBoundsScreen = contentBounds,
            Obstacles = obstacles,
            ModelCurveObstacles = curveObstacles,
            ExistingLeaderSegments = existingLeaders,
            TaggedFamiliesByElement = taggedMap
        };
    }

    private static string GetTagFamilyName(Document doc, IndependentTag tag)
    {
        if (doc.GetElement(tag.GetTypeId()) is FamilySymbol sym)
        {
            return sym.FamilyName ?? string.Empty;
        }
        return tag.Name ?? string.Empty;
    }

    private static void AddTaggedFamily(
        Dictionary<(long LinkInstanceId, long ElementId), HashSet<string>> map,
        long linkInstanceId,
        long elementId,
        string familyName)
    {
        if (string.IsNullOrWhiteSpace(familyName))
        {
            return;
        }

        var key = (linkInstanceId, elementId);
        if (!map.TryGetValue(key, out var set))
        {
            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            map[key] = set;
        }
        set.Add(familyName);
    }
}
