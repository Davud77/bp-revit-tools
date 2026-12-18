using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;

namespace BotPlus.Eom;

/// <summary>Помещение проекта или связи АР. Transform переводит координаты связи в проект.</summary>
internal sealed record RoomRef(Room Room, Transform Transform, string Source, RevitLinkInstance? Link = null)
{
    /// <summary>Ключ хранения светотехнических свойств.</summary>
    public string Key => Link == null ? Room.UniqueId : $"{Link.UniqueId}|{Room.UniqueId}";
    public ElementId? LinkId => Link?.Id;
    internal RoomLight? Stored(IReadOnlyDictionary<string, RoomLight> stored) =>
        stored.GetValueOrDefault(Key) ?? stored.GetValueOrDefault(Room.UniqueId);
    public string Number => Room.Number ?? "";
    public string Name => Room.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString() ?? Room.Name;
    public double AreaM2 => UnitUtils.ConvertFromInternalUnits(Room.Area, UnitTypeId.SquareMeters);
    public double PerimeterM => UnitUtils.ConvertFromInternalUnits(Room.Perimeter, UnitTypeId.Meters);
    public double HeightM => UnitUtils.ConvertFromInternalUnits(Room.UnboundedHeight, UnitTypeId.Meters);

    /// <summary>Площадь, периметр, габарит по осям X/Y (в координатах файла помещения) и высота.</summary>
    public RoomGeometry Geometry()
    {
        var box = Room.get_BoundingBox(null);
        double M(double feet) => UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Meters);
        double x = box == null ? Math.Sqrt(AreaM2) : M(box.Max.X - box.Min.X), y = box == null ? Math.Sqrt(AreaM2) : M(box.Max.Y - box.Min.Y);
        return new(AreaM2, PerimeterM, x, y, HeightM > 0 ? HeightM : 3);
    }
}

internal static class Rooms
{
    internal static void ShowOnPlan(UIDocument ui, RoomRef room)
    {
        var doc = ui.Document;
        var linked = room.LinkId != null ? doc.GetElement(room.LinkId) as RevitLinkInstance : null;
        if (room.LinkId != null && linked?.GetLinkDocument() == null)
            throw new InvalidOperationException("Связь помещения недоступна.");
        var level = room.Room.Level ?? throw new InvalidOperationException("У помещения нет уровня.");
        var elevation = room.Transform.OfPoint(new XYZ(0, 0, level.ProjectElevation)).Z;
        var plans = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
            .Where(plan => !plan.IsTemplate && plan.ViewType == ViewType.FloorPlan && plan.GenLevel != null &&
                (linked != null || plan.GenLevel.Id == level.Id))
            .OrderBy(plan => plan.Id != ui.ActiveView.Id)
            .ThenBy(plan => Math.Abs(plan.GenLevel.ProjectElevation - elevation));
        var plan = plans.FirstOrDefault(candidate =>
        {
            using var visible = linked == null ? new FilteredElementCollector(doc, candidate.Id) :
                new FilteredElementCollector(doc, candidate.Id, linked.Id);
            return visible.OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().ToElementIds().Contains(room.Room.Id);
        }) ?? throw new InvalidOperationException("Помещение не видно ни на одном плане этажа.");

        var box = room.Room.get_BoundingBox(null) ?? throw new InvalidOperationException("У помещения нет габаритов.");
        var corners = (from x in new[] { box.Min.X, box.Max.X }
                       from y in new[] { box.Min.Y, box.Max.Y }
                       from z in new[] { box.Min.Z, box.Max.Z }
                       select room.Transform.OfPoint(box.Transform.OfPoint(new XYZ(x, y, z)))).ToArray();
        var reference = new Reference(room.Room);
        if (linked != null) reference = reference.CreateLinkReference(linked);
        if (ui.ActiveView.Id != plan.Id) ui.ActiveView = plan;
        ui.Selection.SetReferences([reference]);
        var view = ui.GetOpenUIViews().FirstOrDefault(item => item.ViewId == plan.Id);
        double pad = UnitUtils.ConvertToInternalUnits(0.5, UnitTypeId.Meters);
        double minX = corners.Min(point => point.DotProduct(plan.RightDirection)) - pad;
        double maxX = corners.Max(point => point.DotProduct(plan.RightDirection)) + pad;
        double minY = corners.Min(point => point.DotProduct(plan.UpDirection)) - pad;
        double maxY = corners.Max(point => point.DotProduct(plan.UpDirection)) + pad;
        var origin = plan.ViewDirection * corners[0].DotProduct(plan.ViewDirection);
        view?.ZoomAndCenterRectangle(origin + plan.RightDirection * minX + plan.UpDirection * minY,
            origin + plan.RightDirection * maxX + plan.UpDirection * maxY);
    }

    /// <summary>Размещённые помещения проекта и всех загруженных связей.</summary>
    internal static List<RoomRef> Collect(Document doc)
    {
        var result = new List<RoomRef>();
        void Add(Document source, Transform t, string name, RevitLinkInstance? instance = null)
        {
            foreach (var room in new FilteredElementCollector(source).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().OfType<Room>())
                if (room.Area > 0 && room.Location != null) result.Add(new(room, t, name, instance));
        }
        Add(doc, Transform.Identity, "Проект");
        foreach (var link in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
            if (link.GetLinkDocument() is { } linked) Add(linked, link.GetTotalTransform(), link.Name, link);
        return result.OrderBy(r => r.Source != "Проект").ThenBy(r => r.Number, NaturalComparer.Instance).ToList();
    }

    /// <summary>
    /// Расставляет светильники сеткой rows × cols в габарите помещения с отступом от стен в половину шага (как «Поместить» nanoCAD).
    /// Если контур заметно отличается от прямоугольника (Г-образный и т. п.), сетка уплотняется, точки вне помещения
    /// отбрасываются (Room.IsPointInRoom), пока не наберётся count. Возвращает UniqueId созданных экземпляров. Требует транзакции.
    /// </summary>
    internal static List<string> Place(Document doc, RoomRef room, FamilySymbol symbol, int rows, int cols, int count, double mountM)
    {
        var box = room.Room.get_BoundingBox(null);
        if (box == null || count <= 0) return [];
        double probeZ = ProbeZ(box);
        double boxArea = UnitUtils.ConvertFromInternalUnits((box.Max.X - box.Min.X) * (box.Max.Y - box.Min.Y), UnitTypeId.SquareMeters);
        double fill = Math.Clamp(room.AreaM2 / Math.Max(boxArea, 1e-6), 0.05, 1);
        List<XYZ> Inside(List<(double X, double Y)> grid) => grid.Select(p => new XYZ(p.X, p.Y, probeZ)).Where(room.Room.IsPointInRoom).ToList();

        List<XYZ> points = fill >= 0.95 && rows > 0 && cols > 0 ? Inside(Lighting.Grid(box.Min.X, box.Min.Y, box.Max.X, box.Max.Y, rows, cols)) : [];
        for (int target = count, attempt = 0; attempt < 6 && points.Count < count; attempt++, target = (int)Math.Ceiling(target * 1.25))
            points = Inside(Lighting.Grid(box.Min.X, box.Min.Y, box.Max.X, box.Max.Y, (int)Math.Ceiling(target / fill)));
        if (points.Count > count) points = points.Take(count).ToList();
        return PlacePoints(doc, room, symbol, box.Min.Z, points, mountM);
    }

    internal static double ProbeZ(BoundingBoxXYZ box) => box.Min.Z + Math.Min((box.Max.Z - box.Min.Z) / 2,
        UnitUtils.ConvertToInternalUnits(0.5, UnitTypeId.Meters));

    internal static List<XYZ> SpacedPoints(RoomRef room, double stepXM, double stepYM)
    {
        var box = room.Room.get_BoundingBox(null) ?? throw new InvalidOperationException("Не определены габариты помещения.");
        double F(double m) => UnitUtils.ConvertToInternalUnits(m, UnitTypeId.Meters);
        return Lighting.SpacedGrid(box.Min.X, box.Min.Y, box.Max.X, box.Max.Y, F(stepXM), F(stepYM))
            .Select(p => new XYZ(p.X, p.Y, ProbeZ(box))).Where(room.Room.IsPointInRoom).ToList();
    }

    internal static List<string> PlacePoints(Document doc, RoomRef room, FamilySymbol symbol, double floor, IReadOnlyList<XYZ> points, double mountM)
    {
        if (points.Count == 0) return [];
        if (!CanPlace(symbol)) throw new InvalidOperationException("Выберите семейство светильника на уровне без основы.");
        if (!double.IsFinite(mountM) || mountM <= 0) throw new InvalidOperationException("Высота установки должна быть больше нуля.");
        if (room.Transform.BasisZ.DotProduct(XYZ.BasisZ) < 0.999999)
            throw new InvalidOperationException("Помещения в наклонённых связях не поддерживаются.");

        if (!symbol.IsActive) symbol.Activate();
        var level = HostLevel(doc, room.Transform.OfPoint(new XYZ(0, 0, floor)).Z);
        double offset = UnitUtils.ConvertToInternalUnits(mountM, UnitTypeId.Meters);
        var placed = new List<(FamilyInstance Instance, double Z)>();
        foreach (var p in points)
        {
            var host = room.Transform.OfPoint(new XYZ(p.X, p.Y, floor + offset));
            var instance = doc.Create.NewFamilyInstance(host, symbol, level, StructuralType.NonStructural);
            var elevation = instance.get_Parameter(BuiltInParameter.INSTANCE_ELEVATION_PARAM);
            if (elevation is { IsReadOnly: false }) elevation.Set(host.Z - level.ProjectElevation);
            placed.Add((instance, host.Z));
        }
        doc.Regenerate();
        if (placed.Any(p => Math.Abs(p.Instance.GetTransform().Origin.Z - p.Z) > 0.0033))
            throw new InvalidOperationException("Семейство не удалось поставить на заданную высоту с точностью 1 мм.");
        return placed.Select(p => p.Instance.UniqueId).ToList();
    }

    internal static bool CanPlace(FamilySymbol symbol) => symbol.Family.FamilyPlacementType == FamilyPlacementType.OneLevelBased;

    internal static IReadOnlyList<ElementId> ExistingLights(UIDocument ui, IReadOnlyList<RoomRef> rooms)
    {
        var doc = ui.Document;
        var fixtures = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_LightingFixtures)
            .OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>().Where(fixture => fixture.SuperComponent == null).ToArray();
        if (fixtures.Length == 0) return [];
        var ids = new HashSet<ElementId>();
        double ceilingTolerance = UnitUtils.ConvertToInternalUnits(0.1, UnitTypeId.Meters);
        foreach (var room in rooms)
        {
            var phaseId = room.Room.get_Parameter(BuiltInParameter.ROOM_PHASE).AsElementId();
            if (room.Link is { } link)
            {
                var map = ((RevitLinkType)doc.GetElement(link.GetTypeId())).GetPhaseMap();
                var viewPhase = ui.ActiveView.get_Parameter(BuiltInParameter.VIEW_PHASE)?.AsElementId();
                var matching = map.Where(pair => pair.Value == phaseId).Select(pair => pair.Key).ToArray();
                phaseId = viewPhase != null && matching.Contains(viewPhase) ? viewPhase : matching.Length == 1 ? matching[0] :
                    throw new InvalidOperationException($"Откройте план со стадией, соответствующей помещению «{room.Number} {room.Name}» в связи.");
            }
            var phase = doc.GetElement(phaseId) as Phase ?? throw new InvalidOperationException("Не удалось определить стадию помещения.");
            var box = room.Room.get_BoundingBox(null) ?? throw new InvalidOperationException("Не определены габариты помещения.");
            var inverse = room.Transform.Inverse;
            foreach (var fixture in fixtures)
            {
                if (fixture.GetPhaseStatus(phase.Id) is not (ElementOnPhaseStatus.New or ElementOnPhaseStatus.Existing)) continue;
                if (room.Link == null && fixture.get_Room(phase) is { } associated)
                {
                    if (associated.Id == room.Room.Id) ids.Add(fixture.Id);
                    continue;
                }
                var point = inverse.OfPoint(fixture.GetTransform().Origin);
                if (point.Z >= box.Min.Z && point.Z <= box.Max.Z + ceilingTolerance &&
                    room.Room.IsPointInRoom(new XYZ(point.X, point.Y, ProbeZ(box))))
                    ids.Add(fixture.Id);
            }
        }
        return ids.ToArray();
    }

    static Level HostLevel(Document doc, double elevation) =>
        new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().MinBy(l => Math.Abs(l.ProjectElevation - elevation))
        ?? throw new InvalidOperationException("В проекте нет уровней.");
}
