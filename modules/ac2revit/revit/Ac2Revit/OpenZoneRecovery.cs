using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using System.Text.Json;

namespace Ac2Revit;

/// <summary>Attempts to close an open manual zone using its source contour where no wall owns the edge.</summary>
internal static class OpenZoneRecovery
{
    public static Report Run(Document doc, Manifest source, ImportConfig config, Report spatial)
    {
        string project = source.Source.ProjectId;
        var report = new Report { ProjectId = project, Mode = "openZoneRecovery" };
        if (!config.AllowPartial || config.ZoneMode != "room") return report;
        var openKeys = spatial.ZoneAreas.Where(a => a.Status == "notEnclosed")
            .Select(a => a.SourceGuid).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (openKeys.Count == 0) return report;
        var index = Storage.Index(doc, project);
        var geometry = new Geometry(doc, source.Coordinates.Transform);
        var views = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
            .Where(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan && v.Name.StartsWith("AC Plan ", StringComparison.Ordinal))
            .ToLookup(v => v.GenLevel?.Id);
        var connect = config.ConnectWalls;
        config.ConnectWalls = false;
        try
        {
            foreach (var zone in source.Elements.Where(e => openKeys.Contains(e.SourceGuid) && !index.ContainsKey(e.SourceGuid)))
            {
                if (index.GetValueOrDefault(zone.LevelKey) is not Level level || views[level.Id].ToArray() is not [var view]) continue;
                TryRecover(doc, source, config, report, zone, level, view, geometry);
            }
        }
        finally { config.ConnectWalls = connect; }
        return report;
    }

    static void TryRecover(Document doc, Manifest source, ImportConfig config, Report report,
        ElementRecord zone, Level level, ViewPlan view, Geometry geometry)
    {
        var edges = SourcePlanarGeometry.UnownedManualZoneEdges(zone);
        if (edges.Count == 0) return;
        string project = source.Source.ProjectId;
        var before = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().OfType<Room>()
            .Where(r => r.Area > 0).ToDictionary(r => r.Id, State);
        var acceptedSeparators = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_RoomSeparationLines)
            .WhereElementIsNotElementType().OfType<ModelCurve>().Select(c => c.GeometryCurve).OfType<Line>().ToList();
        using var group = new TransactionGroup(doc, "Закрытие открытой зоны по контуру Archicad");
        group.Start();
        try
        {
            using (var tx = new Transaction(doc, "Разделители по контуру зоны"))
            {
                tx.Start();
                NativeGeometry.Configure(tx, report, zone.SourceGuid, "ZoneRecovery");
                SketchPlane? plane = null;
                foreach (var (edge, edgeIndex) in edges)
                {
                    var line = geometry.Curve(edge, level.Elevation);
                    if (acceptedSeparators.Any(existing => SameSegment(existing, line))) continue;
                    plane ??= SketchPlane.Create(doc, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, new XYZ(0, 0, level.Elevation)));
                    using var curves = new CurveArray();
                    curves.Append(line);
                    var made = doc.Create.NewRoomBoundaryLines(plane, curves, view);
                    if (made.Size != 1) throw new InvalidOperationException("Revit не вернул единственный разделитель.");
                    string key = $"derived-zone-boundary:{zone.SourceGuid}:{edgeIndex}";
                    Storage.Tag(made.get_Item(0), project, key, Json.Hash(edge), JsonSerializer.Serialize(new { zone.SourceGuid, edgeIndex }, Json.Options));
                }
                if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit отклонил разделители зоны.");
            }
            var single = new Manifest { Source = source.Source, Coordinates = source.Coordinates, Levels = source.Levels, Elements = [zone] };
            var attempt = new Importer(doc, single, config).Run(new HashSet<string> { "Zone" }, false, false);
            if (attempt.Items.SingleOrDefault(i => i.SourceKey == zone.SourceGuid && i.Status == "created") is not { } created)
                throw new InvalidOperationException("Повторная проверка не подтвердила площадь или замыкание зоны.");
            if (attempt.ZoneVerticals.Any(v => !v.Accepted)) throw new InvalidOperationException("Не подтверждены высотные ограничения помещения.");
            foreach (var (id, expected) in before)
                if (doc.GetElement(id) is not Room room || !Matches(expected, State(room)))
                    throw new InvalidOperationException("Разделители изменили ранее принятое помещение.");
            if (group.Assimilate() != TransactionStatus.Committed) throw new InvalidOperationException("Revit отклонил восстановление зоны.");
            report.Items.AddRange(attempt.Items);
            report.ZoneAreas.AddRange(attempt.ZoneAreas);
            report.ZoneVerticals.AddRange(attempt.ZoneVerticals);
            report.Add(zone.SourceGuid, "ZoneRecovery", "created", "Помещение закрыто по исходным рёбрам зоны без владельца-стены.", created.RevitUniqueId);
        }
        catch (Exception error)
        {
            if (group.GetStatus() == TransactionStatus.Started) group.RollBack();
            report.Add(zone.SourceGuid, "ZoneRecovery", "retained", error.Message);
        }
    }

    static bool SameSegment(Line existing, Curve candidate)
    {
        var a = candidate.GetEndPoint(0);
        var b = candidate.GetEndPoint(1);
        var start = existing.GetEndPoint(0);
        var end = existing.GetEndPoint(1);
        var tolerance = Geometry.Feet(0.0001);
        return (a.DistanceTo(start) <= tolerance && b.DistanceTo(end) <= tolerance)
            || (a.DistanceTo(end) <= tolerance && b.DistanceTo(start) <= tolerance);
    }

    static (double Area, double Perimeter, double Volume) State(Room room) => (room.Area, room.Perimeter, room.Volume);
    static bool Matches((double Area, double Perimeter, double Volume) a, (double Area, double Perimeter, double Volume) b) =>
        Math.Abs(a.Area - b.Area) <= 0.001 && Math.Abs(a.Perimeter - b.Perimeter) <= 0.001 && Math.Abs(a.Volume - b.Volume) <= 0.001;
}
