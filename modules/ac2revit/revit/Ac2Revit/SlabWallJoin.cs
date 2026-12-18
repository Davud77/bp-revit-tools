using Autodesk.Revit.DB;

namespace Ac2Revit;

/// <summary>
/// Archicad resolves overlapping elements by priority, so a wall that runs up into a slab, or around a column or
/// beam, is simply not drawn inside it. Revit keeps both solids: shared volume shows as stripes and coplanar faces.
/// Revit's own answer is Join Geometry with the structure cutting the wall: it removes only the volume the two
/// share, so walls that end below the slab, or continue above it (parapets), keep their shape. Priority: slab, column
/// and beam cut walls; a column cuts the beam that runs into it.
/// </summary>
public static class SlabWallJoin
{
    public static void Run(Document doc, IReadOnlyDictionary<string, Element> imported, double tolerance, Report report, Manifest manifest, Action<string, int, int>? progress = null)
    {
        var floors = imported.Where(p => p.Value is Floor).OrderBy(p => p.Key, StringComparer.Ordinal).ToList();
        var walls = imported.Where(p => p.Value is Wall).ToList();
        var priorities=new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase);
        foreach(var material in manifest.Materials)
            if(material.TryGetProperty("attributeId",out var attr) && attr.S("guid") is {Length:>0} key &&
                material.TryGetProperty("connPriority",out var value) && value.ValueKind==System.Text.Json.JsonValueKind.Number)
                priorities[key]=value.GetDouble();
        var types=manifest.Types.ToDictionary(t=>t.Key,t=>t.Layers);
        var layers=new Dictionary<string,List<LayerRecord>>(StringComparer.OrdinalIgnoreCase);
        foreach(var source in manifest.Elements.Where(e=>e.Kind is "Slab" or "Wall"))
            if(source.Payload.ValueKind==System.Text.Json.JsonValueKind.Object && types.TryGetValue(source.Payload.S("typeKey"),out var list))
                layers[source.SourceGuid]=list;
        bool Reverse(string floorKey,string wallKey,BoundingBoxXYZ slab,BoundingBoxXYZ wall)=>
            layers.TryGetValue(floorKey,out var floorLayers) && layers.TryGetValue(wallKey,out var wallLayers)
            && SourcePlanarGeometry.WallCutsFloor(floorLayers,wallLayers,priorities,(slab.Max.Z-slab.Min.Z)*.3048,
                (slab.Max.Z-wall.Max.Z)*.3048,(slab.Max.Z-wall.Min.Z)*.3048);
        Join(doc, floors, walls, tolerance, report, progress, "slabWallJoins", "Slab/wall material priority",reverse:Reverse);
        JoinStructure(doc,imported,report,progress);
    }

    internal static void JoinStructure(Document doc,IReadOnlyDictionary<string,Element> imported,Report report,
        Action<string,int,int>? progress=null,ISet<ElementId>? selected=null)
    {
        // The framing and column bodies are net IFC solids. The floor, however,
        // comes from a gross sketch. Remove the common volume from the sketch
        // member, not a second time from the already trimmed IFC member.
        var owned=imported.Where(p=>Guid.TryParse(p.Key,out _) && p.Value.IsValidObject)
            .ToDictionary(p=>p.Key,p=>p.Value,StringComparer.OrdinalIgnoreCase);
        var columns=Structure(owned,BuiltInCategory.OST_StructuralColumns,BuiltInCategory.OST_Columns);
        var beams=Structure(owned,BuiltInCategory.OST_StructuralFraming);
        var floors=owned.Where(p=>p.Value is Floor).ToList();
        var walls=owned.Where(p=>p.Value is Wall).ToList();
        void Connect(List<KeyValuePair<string,Element>> left,List<KeyValuePair<string,Element>> right,string key,string title)
            =>Join(doc,left,right,0,report,progress,key,title,true,selected:selected);
        Connect(columns,beams,"columnBeamJoins","Колонны и ригели");
        Connect(columns,floors,"columnFloorJoins","Колонны и перекрытия");
        Connect(beams,floors,"beamFloorJoins","Ригели и перекрытия");
        Connect(columns,walls,"columnWallJoins","Колонны и стены");
        Connect(beams,walls,"beamWallJoins","Ригели и стены");
    }

    static List<KeyValuePair<string, Element>> Structure(IReadOnlyDictionary<string,Element> imported, params BuiltInCategory[] categories) =>
        imported.Where(p=>p.Value is FamilyInstance { IsValidObject:true } instance && categories.Any(c=>instance.Category?.Id.Value==(long)c))
            .OrderBy(p => p.Key, StringComparer.Ordinal).ToList();

    static void Join(Document doc, List<KeyValuePair<string, Element>> cutters, List<KeyValuePair<string, Element>> targets, double tolerance,
        Report report, Action<string, int, int>? progress, string stage, string summary, bool includeContact=false,
        Func<string,string,BoundingBoxXYZ,BoundingBoxXYZ,bool>? reverse=null,ISet<ElementId>? selected=null)
    {
        var boxes = targets.Select(p => (p.Key, Element: p.Value, Box: p.Value.get_BoundingBox(null))).Where(w => w.Box != null).ToList();
        int joined = 0, already = 0, skipped = 0, candidates = 0, done = 0;
        foreach (var (cutterKey, cutter) in cutters)
        {
            progress?.Invoke(stage, done++, cutters.Count);
            var cutterBox = cutter.get_BoundingBox(null);
            if (cutterBox == null) continue;
            var near = boxes.Where(w => w.Element.Id != cutter.Id &&
                (selected==null || selected.Contains(cutter.Id) || selected.Contains(w.Element.Id)) &&
                Overlap(w.Box!, cutterBox, includeContact ? -Geometry.Feet(1e-6) : tolerance)).ToList();
            if (near.Count == 0) continue;
            var cutterSolids = NativeGeometry.Solids(cutter);
            try
            {
                var hits = new List<(string Key, Element Target)>();
                var reverseKeys=new HashSet<string>();
                var initialVolume=cutterSolids.Sum(s=>s.Volume);
                foreach (var (key, target, targetBox) in near)
                {
                    if(includeContact && JoinGeometryUtils.AreElementsJoined(doc,cutter,target))
                    {
                        if(JoinGeometryUtils.IsCuttingElementInJoin(doc,cutter,target)){already++;continue;}
                        hits.Add((key,target));
                        continue;
                    }
                    var targetSolids = NativeGeometry.Solids(target);
                    try
                    {
                        if(!Shares(cutterSolids,targetSolids,includeContact))continue;
                        hits.Add((key,target));
                        if(reverse?.Invoke(cutterKey,key,cutterBox,targetBox!)==true)reverseKeys.Add(key);
                    }
                    finally { foreach (var s in targetSolids) try { s.Dispose(); } catch (Exception) { } }
                }
                if (hits.Count == 0) continue;
                candidates += hits.Count;
                // A refused join rolls the whole transaction back; halve the group until the offending element stands alone.
                void Apply(List<(string Key, Element Target)> group)
                {
                    using var transaction = new Transaction(doc, summary);
                    transaction.Start();
                    var options = transaction.GetFailureHandlingOptions();
                    options.SetFailuresPreprocessor(new DropWarnings(includeContact));
                    options.SetClearAfterRollback(true);
                    transaction.SetFailureHandlingOptions(options);
                    int before = joined, beforeAlready = already, beforeSkipped=skipped;
                    var failures=new List<(string Key,string Reason)>();
                    foreach (var (key, target) in group)
                    {
                        try
                        {
                            bool exists=JoinGeometryUtils.AreElementsJoined(doc, cutter, target);
                            if (!exists) JoinGeometryUtils.JoinGeometry(doc, cutter, target);
                            if (JoinGeometryUtils.IsCuttingElementInJoin(doc, cutter, target)==reverseKeys.Contains(key))
                                JoinGeometryUtils.SwitchJoinOrder(doc, cutter, target);
                            joined++;
                        }
                        catch (Exception ex) { failures.Add((key,ex.Message)); }
                    }
                    if(includeContact && failures.Count==0)
                    {
                        doc.Regenerate();
                        foreach(var (key,target) in group)
                        {
                            try
                            {
                                if(!JoinGeometryUtils.AreElementsJoined(doc,cutter,target) ||
                                   !JoinGeometryUtils.IsCuttingElementInJoin(doc,cutter,target))
                                    throw new InvalidDataException("Порядок подрезки не подтверждён.");
                                VerifyJoin(cutter,target,initialVolume);
                            }
                            catch(Exception ex){failures.Add((key,ex.Message));}
                        }
                    }
                    if(failures.Count>0)transaction.RollBack();
                    else if (transaction.Commit() == TransactionStatus.Committed) return;
                    joined = before; already = beforeAlready; skipped=beforeSkipped;
                    if (group.Count > 1) { Apply(group.Take(group.Count / 2).ToList()); Apply(group.Skip(group.Count / 2).ToList()); }
                    else { skipped++; report.Add(group[0].Key, "SlabWallJoin", "skipped", stage + " " + cutterKey + ": " + (failures.Count>0?failures[0].Reason:"Revit rolled back this join")); }
                }
                Apply(hits);
            }
            finally { foreach (var s in cutterSolids) try { s.Dispose(); } catch (Exception) { } }
        }
        progress?.Invoke(stage, cutters.Count, cutters.Count);
        report.Add(stage, "SlabWallJoin", "joined",
            $"{summary} — выполнено {joined}, уже соединено {already}, отклонено {skipped}.");
    }

    static void VerifyJoin(Element cutter,Element target,double initialVolume)
    {
        var a=NativeGeometry.Solids(cutter);
        try
        {
            var b=NativeGeometry.Solids(target);
            try
            {
                if(a.Count==0 || b.Count==0)throw new InvalidDataException("После соединения исчезло тело.");
                if(Math.Abs(a.Sum(s=>s.Volume)-initialVolume)>1e-6/.0283168466)
                    throw new InvalidDataException("Изменился объём подрезающего элемента.");
                foreach(var first in a)
                    foreach(var second in b)
                    {
                        using var residual=BooleanOperationsUtils.ExecuteBooleanOperation(first,second,BooleanOperationsType.Intersect);
                        if(residual!=null && residual.Volume>1e-6/.0283168466)
                            throw new InvalidDataException("После соединения сохранилось пересечение.");
                    }
            }
            finally{foreach(var solid in b)solid.Dispose();}
        }
        finally{foreach(var solid in a)solid.Dispose();}
    }

    static bool Overlap(BoundingBoxXYZ a, BoundingBoxXYZ b, double tolerance) =>
        a.Min.X < b.Max.X - tolerance && a.Max.X > b.Min.X + tolerance &&
        a.Min.Y < b.Max.Y - tolerance && a.Max.Y > b.Min.Y + tolerance &&
        a.Min.Z < b.Max.Z - tolerance && a.Max.Z > b.Min.Z + tolerance;

    internal static bool Shares(IReadOnlyList<Solid> cutter, IReadOnlyList<Solid> target,bool includeContact)
    {
        foreach (var f in cutter)
            foreach (var w in target)
            {
                Solid? common = null;
                try
                {
                    common = BooleanOperationsUtils.ExecuteBooleanOperation(f, w, BooleanOperationsType.Intersect);
                    // 0.1 litre: above geometric noise, far below any real overlap of structure and a wall.
                    if (common != null && common.Volume > 1e-4 / 0.0283168466) return true;
                    if(includeContact && (common?.Volume>1e-6/0.0283168466 || Touches(f,w)))return true;
                }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
                catch (Autodesk.Revit.Exceptions.InternalException) { }
                finally { common?.Dispose(); }
            }
        return false;
    }

    // Archicad may already have cut the ends. Probe only opposing coplanar
    // faces on a temporary solid, never extend the actual framing member.
    static bool Touches(Solid a,Solid b)
    {
        foreach(var face in a.Faces.OfType<PlanarFace>())
        {
            var n=face.FaceNormal;
            if(!b.Faces.OfType<PlanarFace>().Any(f=>f.FaceNormal.DotProduct(n)<-0.99999999
                && Math.Abs((f.Origin-face.Origin).DotProduct(n))<=Geometry.Feet(1e-6)))continue;
            using var moved=SolidUtils.CreateTransformed(a,Transform.CreateTranslation(n*Geometry.Feet(0.0001)));
            using var overlap=BooleanOperationsUtils.ExecuteBooleanOperation(moved,b,BooleanOperationsType.Intersect);
            if(overlap!=null && overlap.Volume>1e-7/0.0283168466)return true;
        }
        return false;
    }

    sealed class DropWarnings(bool strict) : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            bool error = false;
            foreach (var message in accessor.GetFailureMessages())
                if (!strict && message.GetSeverity() == FailureSeverity.Warning) accessor.DeleteWarning(message); else error = true;
            return error ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
        }
    }
}
