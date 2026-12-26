using BotPlus.RT.Tags.Core.Geometry;
using BotPlus.RT.Tags.Core.Models;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;

namespace BotPlus.RT.Tags.RevitApi;

internal sealed class ExtractedRevitElement
{
    public required ElementDescriptor Descriptor { get; init; }
    public required Reference TagReference { get; init; }
    public Element? HostElement { get; init; }
    public RevitLinkInstance? LinkInstance { get; init; }
}

internal static class RevitElementExtractor
{
    public static List<ExtractedRevitElement> ExtractCandidateElements(
        Document doc,
        View view,
        ViewTagSnapshot snapshot,
        TaggingProfile profile, List<TaggingRule>? rules = null)
    {
        var enabledRules = rules ?? profile.Rules.Where(r => r.IsEnabled).ToList();
        if (enabledRules.Count == 0)
        {
            return new List<ExtractedRevitElement>();
        }

        var targetCategories = ResolveTargetBuiltInCategories(enabledRules);
        var paramNamesToRead = CollectAllReferencedParameterNames(enabledRules);

        (double? bottomZ, double? topZ) planRange = view is ViewPlan vp
            ? RevitViewAdapter.GetViewPlanVerticalRange(doc, vp)
            : (null, null);

        var results = new List<ExtractedRevitElement>();

        // 1. Local elements visible in the view
        CollectFromDocument(
            sourceDoc: doc,
            hostDoc: doc,
            view: view,
            linkInstance: null,
            linkTransform: Transform.Identity,
            categories: targetCategories,
            paramNames: paramNamesToRead,
            snapshot: snapshot,
            planRange: planRange,
            results: results);

        // 2. Linked elements if enabled in profile
        if (profile.IncludeLinkedElements)
        {
            var links = new FilteredElementCollector(doc, view.Id)
                .OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>()
                .ToList();

            foreach (var link in links)
            {
                var linkDoc = link.GetLinkDocument();
                if (linkDoc == null)
                {
                    continue;
                }

                CollectFromDocument(
                    sourceDoc: linkDoc,
                    hostDoc: doc,
                    view: null,
                    linkInstance: link,
                    linkTransform: link.GetTotalTransform(),
                    categories: targetCategories,
                    paramNames: paramNamesToRead,
                    snapshot: snapshot,
                    planRange: planRange,
                    results: results);
            }
        }

        return results;
    }

    private static void CollectFromDocument(
        Document sourceDoc,
        Document hostDoc,
        View? view,
        RevitLinkInstance? linkInstance,
        Transform linkTransform,
        IReadOnlyCollection<BuiltInCategory> categories,
        IReadOnlyCollection<string> paramNames,
        ViewTagSnapshot snapshot,
        (double? BottomZ, double? TopZ) planRange,
        List<ExtractedRevitElement> results)
    {
        var collector = view != null
            ? new FilteredElementCollector(sourceDoc, view.Id)
            : new FilteredElementCollector(sourceDoc);

        collector.WhereElementIsNotElementType();

        if (categories.Count > 0)
        {
            var filters = categories.Select(c => (ElementFilter)new ElementCategoryFilter(c)).ToList();
            collector.WherePasses(filters.Count == 1 ? filters[0] : new LogicalOrFilter(filters));
        }

        foreach (var elem in collector)
        {
            if (elem.Category == null)
            {
                continue;
            }

            // For linked documents without per-view collector, filter by ViewRange & CropBox
            if (linkInstance != null && !IsLinkedElementVisibleInView(elem, linkTransform, snapshot, planRange))
            {
                continue;
            }

            var descriptor = BuildDescriptor(
                sourceDoc,
                hostDoc,
                elem,
                view,
                linkInstance,
                linkTransform,
                paramNames,
                planRange, snapshot);

            if (descriptor == null)
            {
                continue;
            }

            var tagRef = linkInstance != null
                ? new Reference(elem).CreateLinkReference(linkInstance)
                : new Reference(elem);

            results.Add(new ExtractedRevitElement
            {
                Descriptor = descriptor,
                TagReference = tagRef,
                HostElement = elem,
                LinkInstance = linkInstance
            });
        }
    }

    private static bool IsLinkedElementVisibleInView(
        Element elem,
        Transform linkTransform,
        ViewTagSnapshot snapshot,
        (double? BottomZ, double? TopZ) planRange)
    {
        var bbox = elem.get_BoundingBox(null);
        if (bbox == null)
        {
            return false;
        }

        var worldMin = linkTransform.OfPoint(bbox.Min);
        var worldMax = linkTransform.OfPoint(bbox.Max);
        var minZ = Math.Min(worldMin.Z, worldMax.Z);
        var maxZ = Math.Max(worldMin.Z, worldMax.Z);

        if (planRange.BottomZ.HasValue && maxZ < planRange.BottomZ.Value)
        {
            return false;
        }
        if (planRange.TopZ.HasValue && minZ > planRange.TopZ.Value)
        {
            return false;
        }

        if (snapshot.CropBoxScreen.HasValue)
        {
            var transformedBox = new BoundingBoxXYZ { Min = worldMin, Max = worldMax, Enabled = true };
            var screenBox = RevitConverters.ProjectBoundingBox(transformedBox, snapshot.Frame);
            if (!screenBox.HasValue || !screenBox.Value.Intersects(snapshot.CropBoxScreen.Value))
            {
                return false;
            }
        }

        return true;
    }

    private static ElementDescriptor? BuildDescriptor(
        Document sourceDoc,
        Document hostDoc,
        Element elem,
        View? view,
        RevitLinkInstance? linkInstance,
        Transform linkTransform,
        IReadOnlyCollection<string> paramNames,
        (double? BottomZ, double? TopZ) planRange,
        ViewTagSnapshot snapshot)
    {
        var frame = snapshot.Frame;
        var typeElem = elem.GetTypeId() != ElementId.InvalidElementId
            ? sourceDoc.GetElement(elem.GetTypeId()) as ElementType
            : null;

        var familyName = typeElem?.FamilyName ?? (elem as FamilyInstance)?.Symbol?.FamilyName ?? string.Empty;
        var typeName = typeElem?.Name ?? elem.Name ?? string.Empty;
        var systemName = RevitConverters.ReadParameterAsString(elem.get_Parameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM))
                         ?? RevitConverters.ReadParameterAsString(elem.LookupParameter("Имя системы"))
                         ?? string.Empty;

        var isNested = elem is FamilyInstance fi && fi.SuperComponent != null;
        var isCurtainWall = elem is Wall wall && wall.WallType?.Kind == WallKind.Curtain;

        bool? isStructuralFloor = null;
        if (elem is Floor floor)
        {
            var structParam = floor.get_Parameter(BuiltInParameter.FLOOR_PARAM_IS_STRUCTURAL);
            if (structParam != null)
            {
                isStructuralFloor = structParam.AsInteger() == 1;
            }
        }

        string? roomKey = null;
        if (elem is FamilyInstance fiRoom)
        {
            Room? room = null;
            try { room = fiRoom.Room; } catch { /* Not in phase/room */ }
            if (room != null)
            {
                roomKey = room.Id.Value.ToString();
            }
        }

        // Compute anchor & visible length (handling linear elements clipped to CropBox!)
        var bbox = elem.get_BoundingBox(view) ?? elem.get_BoundingBox(null);
        Rect2D screenBox;
        if (bbox != null)
        {
            var tf = (bbox.Transform ?? Transform.Identity);
            var combined = linkInstance != null ? linkTransform.Multiply(tf) : tf;
            var worldBbox = new BoundingBoxXYZ { Min = bbox.Min, Max = bbox.Max, Transform = combined, Enabled = true };
            screenBox = RevitConverters.ProjectBoundingBox(worldBbox, frame) ?? new Rect2D(0, 0, 0, 0);
        }
        else
        {
            screenBox = new Rect2D(0, 0, 0, 0);
        }

        bool isLinear = false;
        bool isVertical = false;
        Vec3 modelAnchor;
        Vec3? modelStart = null;
        Vec3? modelEnd = null;
        Vec2 screenAnchor;
        Vec2? screenStart = null;
        Vec2? screenEnd = null;
        double visibleLengthMm = 0.0;

        if (elem.Location is LocationCurve locCurve && locCurve.Curve != null)
        {
            isLinear = true;
            var curve = locCurve.Curve;
            var p0 = linkTransform.OfPoint(curve.GetEndPoint(0));
            var p1 = linkTransform.OfPoint(curve.GetEndPoint(1));

            var horizLen = Math.Sqrt((p1.X - p0.X) * (p1.X - p0.X) + (p1.Y - p0.Y) * (p1.Y - p0.Y));
            isVertical = Math.Abs(p1.Z - p0.Z) > Math.Max(1e-4, horizLen * 3.0);

            var span = curve.Length;
            var midpoint = linkTransform.OfPoint(curve.Evaluate(0.5, true));
            if (snapshot.Section is { } section)
            {
                if (!section.Clip(RevitConverters.ToVec3(p0), RevitConverters.ToVec3(p1), out var first, out var last))
                    return null;
                if (curve is not Line && (!section.Contains(RevitConverters.ToVec3(midpoint)) ||
                    !section.Contains(RevitConverters.ToVec3(p0)) || !section.Contains(RevitConverters.ToVec3(p1))))
                    return null; // A clipped chord is not an anchor on a curved host.
                if (curve is Line)
                {
                    p0 = RevitConverters.ToXyz(first);
                    p1 = RevitConverters.ToXyz(last);
                    span = first.DistanceTo(last);
                    midpoint = (p0 + p1) * 0.5;
                }
            }
            modelStart = RevitConverters.ToVec3(p0);
            modelEnd = RevitConverters.ToVec3(p1);
            var s0 = frame.ProjectToScreen(modelStart.Value);
            var s1 = frame.ProjectToScreen(modelEnd.Value);

            if (snapshot.CropBoxScreen.HasValue)
            {
                if (!ViewCoordinateFrame.TryClipSegmentToRect(s0, s1, snapshot.CropBoxScreen.Value, out var cs, out var ce))
                {
                    return null;
                }
                screenStart = cs;
                screenEnd = ce;
                screenAnchor = (cs + ce) * 0.5;

                // Map clipped screen midpoint back to parameter on original 3D line if possible
                var fullScreenLen = s0.DistanceTo(s1);
                if (fullScreenLen > 1e-6)
                {
                    var tMid = s0.DistanceTo(screenAnchor) / fullScreenLen;
                    var midPt = p0 + (p1 - p0) * Math.Clamp(tMid, 0.0, 1.0);
                    modelAnchor = RevitConverters.ToVec3(midPt);
                    var clippedFraction = cs.DistanceTo(ce) / fullScreenLen;
                    visibleLengthMm = UnitConvert.FeetToMm(span * Math.Clamp(clippedFraction, 0.0, 1.0));
                }
                else
                {
                    modelAnchor = RevitConverters.ToVec3(midpoint);
                    visibleLengthMm = UnitConvert.FeetToMm(span);
                }
            }
            else
            {
                screenStart = s0;
                screenEnd = s1;
                modelAnchor = RevitConverters.ToVec3(midpoint);
                screenAnchor = frame.ProjectToScreen(modelAnchor);
                visibleLengthMm = UnitConvert.FeetToMm(span);
            }
        }
        else if (elem.Location is LocationPoint locPt)
        {
            var pt = linkTransform.OfPoint(locPt.Point);
            modelAnchor = RevitConverters.ToVec3(pt);
            if (snapshot.Section != null && !snapshot.Section.Contains(modelAnchor)) return null;
            screenAnchor = frame.ProjectToScreen(modelAnchor);
        }
        else
        {
            screenAnchor = screenBox.Center;
            modelAnchor = snapshot.Section == null || bbox == null ? frame.UnprojectFromScreen(screenAnchor, 0.0)
                : RevitConverters.ToVec3(linkTransform.OfPoint((bbox.Transform ?? Transform.Identity).OfPoint((bbox.Min + bbox.Max) * 0.5)));
            if (snapshot.Section != null && !snapshot.Section.Contains(modelAnchor)) return null;
        }

        // Read all referenced parameters from instance and type
        var paramDict = new Dictionary<string, (string? InstanceValue, string? TypeValue)>(StringComparer.OrdinalIgnoreCase);
        foreach (var pName in paramNames)
        {
            var instParam = elem.LookupParameter(pName);
            var typeParam = typeElem?.LookupParameter(pName);
            if (instParam != null || typeParam != null)
            {
                paramDict[pName] = (
                    RevitConverters.ReadParameterAsString(instParam),
                    RevitConverters.ReadParameterAsString(typeParam));
            }
        }

        // Fill "Сокращение для системы" from MEPSystemType when not stored directly on curve
        if (!paramDict.TryGetValue("Сокращение для системы", out var abbrPair) ||
            (string.IsNullOrWhiteSpace(abbrPair.InstanceValue) && string.IsNullOrWhiteSpace(abbrPair.TypeValue)))
        {
            string? sysAbbr = null;
            if (elem is MEPCurve curveForSys && curveForSys.MEPSystem != null)
            {
                var sysType = sourceDoc.GetElement(curveForSys.MEPSystem.GetTypeId()) as MEPSystemType;
                sysAbbr = RevitConverters.ReadParameterAsString(sysType?.get_Parameter(BuiltInParameter.RBS_SYSTEM_ABBREVIATION_PARAM))
                          ?? sysType?.Abbreviation;
            }
            if (!string.IsNullOrWhiteSpace(sysAbbr))
            {
                paramDict["Сокращение для системы"] = (sysAbbr, sysAbbr);
            }
        }

        // Use the storey visible on this plan, not the midpoint of a multi-storey pipe.
        if (isVertical && elem is Autodesk.Revit.DB.Plumbing.Pipe &&
            modelStart is Vec3 start && modelEnd is Vec3 finish &&
            (planRange.BottomZ.HasValue || planRange.TopZ.HasValue))
        {
            var low = Math.Max(Math.Min(start.Z, finish.Z), planRange.BottomZ ?? double.NegativeInfinity);
            var high = Math.Min(Math.Max(start.Z, finish.Z), planRange.TopZ ?? double.PositiveInfinity);
            if (low <= high)
            {
                modelAnchor = start + (finish - start) * (((low + high) / 2 - start.Z) / (finish.Z - start.Z));
                screenAnchor = frame.ProjectToScreen(modelAnchor);
            }
        }
        if (isVertical && string.IsNullOrWhiteSpace(systemName) && paramDict.TryGetValue("Сокращение для системы", out var abbreviation))
            systemName = abbreviation.InstanceValue ?? abbreviation.TypeValue ?? string.Empty;
        if (isVertical && !string.IsNullOrWhiteSpace(systemName))
            paramDict["Имя системы"] = (systemName, paramDict.GetValueOrDefault("Имя системы").TypeValue);

        // Existing tag families already tagging this element in view
        var linkIdVal = linkInstance?.Id.Value ?? 0L;
        var existingTags = snapshot.TaggedFamiliesByElement.TryGetValue((linkIdVal, elem.Id.Value), out var fams)
            ? new HashSet<string>(fams, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var bicName = elem.Category.BuiltInCategory.ToString();

        var hasUnconnectedLowerEnd = false;
        Vec3? modelTerminalEnd = null;
        Vec2? screenTerminalEnd = null;
        if (isLinear && !isVertical && elem is MEPCurve mepCurve)
        {
            try
            {
                var connectors = mepCurve.ConnectorManager?.Connectors;
                if (connectors != null)
                {
                    var endConns = new List<(XYZ Pt, bool Connected)>();
                    foreach (Connector conn in connectors)
                    {
                        if (conn.ConnectorType == ConnectorType.End)
                        {
                            endConns.Add((linkTransform.OfPoint(conn.Origin), conn.IsConnected));
                        }
                    }

                    if (endConns.Count > 0)
                    {
                        var lowestOpen = endConns
                            .Where(c => !c.Connected)
                            .OrderBy(c => c.Pt.Z)
                            .FirstOrDefault();

                        var maxZ = endConns.Max(c => c.Pt.Z);
                        // Pick open end at lower elevation (gravity outlet leaves downward or flat)
                        if (lowestOpen.Pt != null && lowestOpen.Pt.Z <= maxZ + UnitConvert.MmToFeet(5.0))
                        {
                            var mEnd = RevitConverters.ToVec3(lowestOpen.Pt);
                            var sEnd = frame.ProjectToScreen(mEnd);
                            if ((snapshot.Section == null || snapshot.Section.Contains(mEnd)) &&
                                (!snapshot.CropBoxScreen.HasValue || snapshot.CropBoxScreen.Value.Contains(sEnd)))
                            {
                                hasUnconnectedLowerEnd = true;
                                modelTerminalEnd = mEnd;
                                screenTerminalEnd = sEnd;
                            }
                        }
                    }
                }
            }
            catch
            {
                // Ignore elements without standard ConnectorManager
            }
        }

        var altAnchors = new List<Vec2>();
        if (isLinear && !isVertical && screenStart.HasValue && screenEnd.HasValue && visibleLengthMm >= 1200.0)
        {
            var sA = screenStart.Value;
            var sB = screenEnd.Value;
            foreach (var t in new[] { 0.35, 0.65, 0.22, 0.78 })
            {
                altAnchors.Add(new Vec2(sA.X + (sB.X - sA.X) * t, sA.Y + (sB.Y - sA.Y) * t));
            }
        }

        return new ElementDescriptor
        {
            ElementId = elem.Id.Value,
            LinkInstanceId = linkInstance?.Id.Value,
            CategoryName = bicName,
            FamilyName = familyName,
            TypeName = typeName,
            SystemName = systemName,
            ElementDisplayName = string.IsNullOrWhiteSpace(typeName) ? familyName : $"{familyName}: {typeName}",
            IsNested = isNested,
            IsCurtainWall = isCurtainWall,
            IsStructuralFloor = isStructuralFloor,
            RoomKey = roomKey,
            IsLinear = isLinear,
            IsVertical = isVertical,
            ModelAnchorPoint = modelAnchor,
            ModelLineStart = modelStart,
            ModelLineEnd = modelEnd,
            HasUnconnectedLowerEnd = hasUnconnectedLowerEnd,
            ModelTerminalEndPoint = modelTerminalEnd,
            ScreenAnchorPoint = screenAnchor,
            ScreenTerminalEndPoint = screenTerminalEnd,
            AlternativeScreenAnchors = altAnchors,
            ScreenLineStart = screenStart,
            ScreenLineEnd = screenEnd,
            VisibleLengthMm = visibleLengthMm,
            ScreenBoundingBox = screenBox,
            Parameters = paramDict,
            ExistingTagFamiliesOnView = existingTags
        };
    }

    private static List<BuiltInCategory> ResolveTargetBuiltInCategories(List<TaggingRule> rules)
    {
        var result = new HashSet<BuiltInCategory>();
        foreach (var rule in rules)
        {
            if (string.Equals(rule.Category, "MultiCategory", StringComparison.OrdinalIgnoreCase))
            {
                if (rule.MultiCategories.Count == 0)
                {
                    // MultiCategory with empty explicit list -> allow all categories by returning empty filter list
                    return new List<BuiltInCategory>();
                }
                foreach (var cat in rule.MultiCategories)
                {
                    if (RevitConverters.TryParseBuiltInCategory(cat, out var bic))
                    {
                        result.Add(bic);
                    }
                }
            }
            else if (RevitConverters.TryParseBuiltInCategory(rule.Category, out var bic))
            {
                result.Add(bic);
            }
        }
        return result.ToList();
    }

    private static HashSet<string> CollectAllReferencedParameterNames(List<TaggingRule> rules)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Имя системы",
            "Сокращение для системы",
            "Размер",
            "Внешний диаметр",
            "Толщина стенки",
            "ADSK_Номер стояка",
            "ADSK_Марка",
            "WM_Марка",
            "ADSK_Позиция",
            "ADSK_Наименование",
            "ADSK_Наименование краткое"
        };

        foreach (var rule in rules)
        {
            foreach (var r in rule.FilterConditions.RequiredParameters)
            {
                AddSplitParameterNames(names, r.ParameterName);
            }
            foreach (var f in rule.FilterConditions.ParameterFilters)
            {
                AddSplitParameterNames(names, f.ParameterName);
            }
            foreach (var p in rule.TextPreviewParameters)
            {
                AddSplitParameterNames(names, p);
            }
            AddSplitParameterNames(names, rule.GroupingParameterName);
            if (rule.TagTypeName?.Contains("Выпуск_на отметке", StringComparison.OrdinalIgnoreCase) == true)
                AddSplitParameterNames(names, "Отметка низа|Отметка в конце|Смещение в конце");
        }

        return names;
    }

    private static void AddSplitParameterNames(HashSet<string> target, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        foreach (var part in raw.Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!string.IsNullOrWhiteSpace(part))
            {
                target.Add(part);
            }
        }
    }
}
