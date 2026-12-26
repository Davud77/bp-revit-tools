using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using B = Autodesk.Revit.DB.BuiltInCategory;

namespace BotPlus.RT;

internal sealed class SystemFilterIndex
{
    static readonly B[] Categories = [
        B.OST_DuctCurves, B.OST_FlexDuctCurves, B.OST_DuctFitting, B.OST_DuctAccessory,
        B.OST_DuctTerminal, B.OST_DuctInsulations, B.OST_DuctLinings, B.OST_PipeCurves,
        B.OST_FlexPipeCurves, B.OST_PipeFitting, B.OST_PipeAccessory, B.OST_PipeInsulations,
        B.OST_MechanicalEquipment, B.OST_PlumbingFixtures, B.OST_Sprinklers
    ];
    internal record Segment(XYZ A, XYZ B, bool Straight, double Width=0);
    internal readonly Dictionary<long,Segment> Geometry = [];
    internal readonly SystemFilterModel Initial;

    internal bool Scanned { get; private set; }

    // Only collect elements that Revit would draw on this specific view after unhide.
    // No overrides or permanent visibility changes survive this read.
    internal static SystemFilterIndex Discover(View view,bool ownPreview)
    {
        var doc=view.Document;
        using var filter=new ElementMulticategoryFilter(Categories);
        var hidden=new FilteredElementCollector(doc).WhereElementIsNotElementType().WherePasses(filter)
            .Where(e=>e.IsHidden(view) && e.CanBeHidden(view)).Select(e=>e.Id).ToList();
        if (hidden.Count==0 && !ownPreview) return new(view,[]);
        using var tx=new Transaction(doc,"BotPlus RT · Поиск скрытых систем");
        tx.Start();
        try
        {
            if (ownPreview) view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
            if (hidden.Count>0) view.UnhideElements(hidden);
            doc.Regenerate();
            return new(view,hidden.Select(id=>id.Value).ToHashSet());
        }
        finally { tx.RollBack(); }
    }

    internal SystemFilterIndex(View view,HashSet<long>? hidden=null)
    {
        Scanned=hidden!=null;
        var doc = view.Document;
        var systems = new FilteredElementCollector(doc).OfClass(typeof(MEPSystem))
            .Cast<MEPSystem>().Where(s => s is MechanicalSystem or PipingSystem)
            .ToDictionary(s => s.Id.Value, s => new SystemKey(doc.GetElement(s.GetTypeId())?.Name ?? "Без типа", s.Name));
        var names = systems.Values.ToLookup(k => k.Name, StringComparer.OrdinalIgnoreCase);
        var cache = new Dictionary<long,SystemKey[]>();
        SystemKey[] Read(Element e)
        {
            if (cache.TryGetValue(e.Id.Value, out var saved)) return saved;
            HashSet<SystemKey> keys = [];
            void Add(MEPSystem? sys)
            {
                if (sys != null && systems.TryGetValue(sys.Id.Value, out var key)) keys.Add(key);
            }
            if (e is MEPCurve run) Add(run.MEPSystem);
            if (e is FamilyInstance fi && fi.MEPModel?.ConnectorManager is { } manager)
                foreach (Connector c in manager.Connectors)
                    if (c.Domain is Domain.DomainHvac or Domain.DomainPiping)
                    {
                        try { Add(c.MEPSystem); }
                        catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
                    }
            var name = e.get_Parameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM)?.AsString()?.Trim();
            if (!string.IsNullOrEmpty(name))
            {
                string[] parts = names.Contains(name) ? [name] : name.Split([',',';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                foreach (var part in parts)
                    if (!keys.Any(k => k.Name.Equals(part,StringComparison.OrdinalIgnoreCase)) && names[part].Count() == 1)
                        keys.Add(names[part].Single());
                if (keys.Count == 0)
                {
                    var type = e.get_Parameter(BuiltInParameter.RBS_DUCT_SYSTEM_TYPE_PARAM)
                        ?? e.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM);
                    keys.Add(new(type?.AsValueString() ?? "Без типа", name));
                }
            }
            return cache[e.Id.Value] = [..keys];
        }

        List<SystemMember> members = [];
        using var filter = new ElementMulticategoryFilter(Categories);
        foreach (var e in new FilteredElementCollector(doc,view.Id).WhereElementIsNotElementType().WherePasses(filter))
        {
            var host = e is InsulationLiningBase layer ? doc.GetElement(layer.HostElementId) ?? e : e;
            var keys = Read(host);
            bool wasHidden=hidden?.Contains(e.Id.Value)==true;
            if (wasHidden && keys.Length==0) continue;
            members.Add(new(e.Id.Value,keys,host.Category?.Id.Value == (long)B.OST_MechanicalEquipment,host != e,wasHidden));
            if (keys.Length == 0) continue;
            if (host.Location is LocationCurve loc && loc.Curve is { IsBound:true } curve)
            {
                double width=host.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM)?.AsDouble()
                    ?? host.get_Parameter(BuiltInParameter.RBS_CURVE_DIAMETER_PARAM)?.AsDouble()
                    ?? host.get_Parameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM)?.AsDouble() ?? 0;
                Geometry[e.Id.Value] = new(curve.GetEndPoint(0),curve.GetEndPoint(1),curve is Line,width);
            }
            else if ((host.get_BoundingBox(view) ?? host.get_BoundingBox(null)) is { } box)
            {
                var center = (box.Min + box.Max)*0.5;
                var d=box.Max-box.Min;
                Geometry[e.Id.Value] = new(center,center,false,Math.Min(d.X,d.Y));
            }
        }
        Initial = new(members);
    }
}
