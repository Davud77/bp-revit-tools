using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using System.Text.Json;

namespace Ac2Revit;

internal static class EvaluatedWallStage
{
    const double VolumeToleranceM3 = 0.000001;
    const double BoundsToleranceM = 0.0001;

    sealed record Comparison(string Status, double? MissingM3 = null, double? ExcessM3 = null, double? BoundsDeltaM = null, string Reason = "");
    sealed record Row(string SourceGuid, string Mark, long? RevitId, string Representation, Comparison Geometry, bool JoinAdjusted);

    internal static Report Run(Document doc, Manifest manifest, string manifestPath, string folder, bool adjustJoins, string voidTemplate,
        Action<string, int, int>? progress)
    {
        Directory.CreateDirectory(folder);
        var project = manifest.Source.ProjectId;
        var report = new Report { ProjectId = project, Mode = "evaluatedWallGeometry" };
        var walls = manifest.Elements.Where(e => e.Kind == "Wall").ToArray();
        var index = Storage.Index(doc, project);
        var rows = new List<Row>();
        string bodyPath = Path.Combine(folder, "captured-bodies.json");
        var bodies = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        var unavailable = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string sourceError = "Экспорт не содержит захваченных тел стен Archicad.";
        if (walls.Any(e => e.Raw.TryGetProperty("wallGeometryReference", out _)))
        {
            progress?.Invoke("evaluatedWallPreparation", 0, walls.Length);
            try
            {
                ExchangeServices.Run("prepare_evaluated_wall_bodies.py", ["--manifest", manifestPath, "--out", bodyPath]);
                using var document = JsonDocument.Parse(File.ReadAllText(bodyPath));
                var root = document.RootElement;
                if (root.S("format") != "ac2r.evaluated-wall-bodies/1" || root.S("projectId") != project)
                    throw new InvalidDataException("Несовпадение снимка тел стен с проектом импорта.");
                bodies = root.GetProperty("elements").EnumerateArray().ToDictionary(e => e.S("sourceGuid"), e => e.Clone(), StringComparer.OrdinalIgnoreCase);
                unavailable = root.GetProperty("unavailable").EnumerateArray().ToDictionary(e => e.S("sourceGuid"), e => e.S("error"), StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or JsonException or InvalidOperationException or ArgumentException)
            {
                bodies.Clear();
                sourceError = error.Message;
            }
        }
        var transform = manifest.Coordinates.Transform;
        var sourceToWorld = Transform.CreateTranslation(NativeGeometry.At(transform.Translation))
            .Multiply(Transform.CreateRotation(XYZ.BasisZ, transform.RotationRadians));

        void ReadWalls(bool repair)
        {
            rows.Clear();
            foreach (var source in walls)
            {
                if (rows.Count % 32 == 0) progress?.Invoke("evaluatedWallGeometry", rows.Count, walls.Length);
                var element = index.GetValueOrDefault(source.SourceGuid);
                Comparison geometry;
                bool adjusted = false;
                if (element is not (Wall or DirectShape)) geometry = new("missingInRevit");
                else if (!bodies.TryGetValue(source.SourceGuid, out var captured))
                    geometry = new("referenceUnavailable", Reason: unavailable.GetValueOrDefault(source.SourceGuid, sourceError));
                else
                {
                    var references = new List<Solid>();
                    try
                    {
                        using var box = element.get_BoundingBox(null);
                        if (box == null) throw new InvalidDataException("У элемента Revit отсутствуют габариты.");
                        var local = Transform.CreateTranslation(((box.Min + box.Max) / 2).Negate());
                        foreach (var body in captured.GetProperty("bodies").EnumerateArray())
                            references.AddRange(NativeGeometry.MeshSolids(body, local.Multiply(sourceToWorld)));
                        geometry = ReadGeometry(element, references, local, folder, source.SourceGuid);
                        if (repair && geometry.Status == "different" && element is Wall wall && wall.Location is LocationCurve lc && lc.Curve is Line)
                        {
                            bool onlyExcess = geometry.MissingM3 <= VolumeToleranceM3 && geometry.ExcessM3 > VolumeToleranceM3;
                            adjusted = TryNativeCandidates(doc, wall, lc, references, local, folder, source.SourceGuid,
                                onlyExcess && !index.ContainsKey("wall-net-trim:" + source.SourceGuid), voidTemplate, report);
                            if (adjusted) geometry = ReadGeometry(element, references, local, folder, source.SourceGuid);
                        }
                    }
                    catch (Exception error) when (GeometryError(error)) { geometry = new("comparisonUnavailable", Reason: error.Message); }
                    finally { Dispose(references); }
                }
                rows.Add(new(source.SourceGuid, source.Mark, element?.Id.Value, element?.GetType().Name ?? "", geometry, adjusted));
            }
            progress?.Invoke("evaluatedWallGeometry", rows.Count, walls.Length);
        }

        ReadWalls(adjustJoins);
        var adjustedKeys = rows.Where(r => r.JoinAdjusted).Select(r => r.SourceGuid).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (adjustedKeys.Count > 0) ReadWalls(false);
        int matches = rows.Count(r => r.Geometry.Status == "matchesCapturedBody");
        foreach (var row in rows.Where(r => r.Geometry.Status != "matchesCapturedBody"))
            report.Add(row.SourceGuid, "EvaluatedWallGeometry", row.Geometry.Status,
                FormattableString.Invariant($"{row.Mark}: недостающий объём {row.Geometry.MissingM3:G6} м³, избыточный {row.Geometry.ExcessM3:G6} м³, отклонение габаритов {row.Geometry.BoundsDeltaM:G6} м. {row.Geometry.Reason}"));
        report.Add("evaluated-wall-coverage", "EvaluatedWallGeometry", matches == walls.Length ? "verified" : "partial",
            $"Форма совпала с захваченным телом Archicad у {matches} из {walls.Length} стен. Нативных сопряжений исправлено: {adjustedKeys.Count}. Подробности в wall-geometry/audit.json.");
        File.WriteAllText(Path.Combine(folder, "audit.json"), JsonSerializer.Serialize(new
        {
            projectId = project, source = "Archicad Get3DGeometryOfElements", volumeToleranceM3 = VolumeToleranceM3,
            boundsToleranceMeters = BoundsToleranceM, matches, adjusted = adjustedKeys.Count,
            walls = rows.Select(r => r with { JoinAdjusted = adjustedKeys.Contains(r.SourceGuid) })
        }, Json.Options));
        return report;
    }

    static Comparison ReadGeometry(Element actual, List<Solid> reference, Transform local, string? folder = null, string key = "")
    {
        var model = NativeGeometry.Solids(actual);
        var shifted = new List<Solid>();
        try
        {
            foreach (var solid in model) shifted.Add(SolidUtils.CreateTransformed(solid, local));
            return Compare(shifted, reference, folder, key);
        }
        finally { Dispose(shifted); Dispose(model); }
    }

    static Comparison Compare(List<Solid> actual, List<Solid> reference, string? folder, string key)
    {
        if (actual.Count == 0 || reference.Count == 0) return new("solidUnavailable");
        var a = ExactReferenceWalls.GetBounds(actual);
        var b = ExactReferenceWalls.GetBounds(reference);
        double bounds = UnitUtils.ConvertFromInternalUnits(Math.Max(a.Min.DistanceTo(b.Min), a.Max.DistanceTo(b.Max)), UnitTypeId.Meters);
        try
        {
            double missing = NativeGeometry.DifferenceVolume(reference, actual);
            double excess = NativeGeometry.DifferenceVolume(actual, reference);
            return new(bounds <= BoundsToleranceM && missing <= VolumeToleranceM3 && excess <= VolumeToleranceM3
                ? "matchesCapturedBody" : "different", missing, excess, bounds);
        }
        catch (Autodesk.Revit.Exceptions.ApplicationException error) when (folder != null)
        {
            if (bounds > BoundsToleranceM) return new("different", BoundsDeltaM: bounds, Reason: error.Message);
            try
            {
                PlanarSolidVerification.Verify(actual, reference, folder, key);
                return new("matchesCapturedBody", BoundsDeltaM: bounds, Reason: "Совпадение подтверждено покрытием плоских граней.");
            }
            catch (Exception proofError) when (GeometryError(proofError))
            { return new("comparisonUnavailable", BoundsDeltaM: bounds, Reason: proofError.Message); }
        }
    }

    static ElementId[] Participants(LocationCurve location, int end) => location.get_ElementsAtJoin(end).Cast<Element>()
        .Select(e => e.Id).OrderBy(id => id.Value).ToArray();

    static bool TryNativeCandidates(Document doc, Wall wall, LocationCurve location, List<Solid> expected, Transform local,
        string folder, string key, bool tryCut, string voidTemplate, Report report)
    {
        if (wall.Pinned || wall.GroupId != ElementId.InvalidElementId || expected.Any(s => s.Faces.Cast<Face>().Any(f => f is not PlanarFace))) return false;
        var joins = new[] { Participants(location, 0), Participants(location, 1) };
        var candidates = CandidateEdits(wall, (Line)location.Curve, joins, expected, local).ToList();
        bool canCut = tryCut && File.Exists(voidTemplate) && InstanceVoidCutUtils.CanBeCutWithVoid(wall);
        if (candidates.Count == 0 && !canCut) return false;
        var joined = JoinGeometryUtils.GetJoinedElements(doc, wall).OrderBy(id => id.Value).ToArray();
        var neighbors = joins.SelectMany(ids => ids).Concat(joined).Distinct().Where(id => id != wall.Id).Select(doc.GetElement).ToArray();
        var baseline = new List<(Element Element, List<Solid> Solids)>();
        try
        {
            foreach (var neighbor in neighbors)
            {
                if (neighbor == null) return false;
                var solids = NativeGeometry.Solids(neighbor);
                baseline.Add((neighbor, solids));
                if (solids.Count == 0) return false;
            }
            var inserts = neighbors.OfType<Wall>().Append(wall).ToDictionary(w => w, w => ExactReferenceWalls.InsertBounds(doc, w));
            var rooms = WallJunctionRepair.RoomAreas(doc);
            var warnings = WallJunctionRepair.WarningKeys(doc);
            foreach (var edit in candidates.Cast<Action<LocationCurve>?>().Concat(canCut ? [null] : []))
            {
                using var group = new TransactionGroup(doc, "Проверка сопряжения по телу Archicad");
                try
                {
                    string? familyPath = edit == null ? BuildExcessCutter(wall, expected, local, folder, key, voidTemplate, report) : null;
                    ElementId? cutterId = null;
                    group.Start();
                    using (var tx = new Transaction(doc, "Настройка сопряжения стены"))
                    {
                        tx.Start();
                        var options = tx.GetFailureHandlingOptions();
                        options.SetFailuresPreprocessor(new ExactReferenceWalls.RollBackOnFailure());
                        options.SetClearAfterRollback(true);
                        tx.SetFailureHandlingOptions(options);
                        if (familyPath != null)
                        {
                            if (!doc.LoadFamily(familyPath, out var family) || family == null)
                                throw new InvalidDataException("Не загружено семейство подрезки стены.");
                            var symbol = (FamilySymbol)doc.GetElement(family.GetFamilySymbolIds().Single());
                            if (!symbol.IsActive) symbol.Activate();
                            doc.Regenerate();
                            var cutter = doc.Create.NewFamilyInstance(local.Inverse.OfPoint(XYZ.Zero), symbol, StructuralType.NonStructural);
                            cutterId = cutter.Id;
                            doc.Regenerate();
                            InstanceVoidCutUtils.AddInstanceVoidCut(doc, wall, cutter);
                            Storage.Tag(cutter, report.ProjectId, "wall-net-trim:" + key, "evaluated-wall-void");
                        }
                        else edit!((LocationCurve)wall.Location);
                        if (tx.Commit() != TransactionStatus.Committed)
                        {
                            if (edit == null) report.Add(key, "WallTrim", "rejected", "Revit откатил транзакцию подрезки.");
                            continue;
                        }
                    }
                    var after = (LocationCurve)wall.Location;
                    if (!joins[0].SequenceEqual(Participants(after, 0)) || !joins[1].SequenceEqual(Participants(after, 1)) ||
                        !joined.SequenceEqual(JoinGeometryUtils.GetJoinedElements(doc, wall).OrderBy(id => id.Value)) ||
                        ReadGeometry(wall, expected, local, folder, key).Status != "matchesCapturedBody" ||
                        baseline.Any(n => ReadGeometry(n.Element, n.Solids, Transform.Identity).Status != "matchesCapturedBody") ||
                        inserts.Any(n => !n.Value.SequenceEqual(ExactReferenceWalls.InsertBounds(doc, n.Key, cutterId))) ||
                        !WallJunctionRepair.RoomsProtected(doc, rooms) || !WallJunctionRepair.WarningKeys(doc).IsSubsetOf(warnings))
                    {
                        if (edit == null) report.Add(key, "WallTrim", "rejected", "Подрезка не прошла контроль тела, связей или предупреждений Revit.");
                        continue;
                    }
                    var actual = NativeGeometry.Solids(wall);
                    var shifted = new List<Solid>();
                    try
                    {
                        foreach (var solid in actual) shifted.Add(SolidUtils.CreateTransformed(solid, local));
                        PlanarSolidVerification.Verify(shifted, expected, folder, key);
                    }
                    finally { Dispose(shifted); Dispose(actual); }
                    if (group.Assimilate() == TransactionStatus.Committed) return true;
                }
                catch (Exception error) when (GeometryError(error))
                { if (edit == null) report.Add(key, "WallTrim", "rejected", error.Message); }
                finally { if (group.GetStatus() == TransactionStatus.Started) group.RollBack(); }
            }
            return false;
        }
        finally { foreach (var entry in baseline) Dispose(entry.Solids); }
    }

    static string BuildExcessCutter(Wall wall, List<Solid> expected, Transform local, string folder, string key, string template, Report report)
    {
        var actual = NativeGeometry.Solids(wall);
        var cuts = new List<Solid>();
        try
        {
            foreach (var solid in actual)
            {
                var excess = SolidUtils.CreateTransformed(solid, local);
                try
                {
                    foreach (var source in expected)
                    {
                        if (excess.Volume < 1e-12) break;
                        var rest = BooleanOperationsUtils.ExecuteBooleanOperation(excess, source, BooleanOperationsType.Difference);
                        excess.Dispose();
                        excess = rest;
                    }
                    if (excess.Volume > 1e-12) cuts.Add(SolidUtils.CreateTransformed(excess, Transform.Identity));
                }
                finally { excess.Dispose(); }
            }
            if (cuts.Count == 0) throw new InvalidDataException("Revit не построил тело избыточной части стены.");
            string file = Path.Combine(folder, "wall-cut-" + Guid.NewGuid().ToString("N")[..12] + ".rfa");
            return CutBeamReplacer.BuildVoid(wall.Document.Application, template, file, cuts, report, key);
        }
        finally { Dispose(cuts); Dispose(actual); }
    }

    static IEnumerable<Action<LocationCurve>> CandidateEdits(Wall wall, Line line, ElementId[][] joins, List<Solid> expected, Transform local)
    {
        var axis = line.Direction;
        var source = expected.SelectMany(s => s.Edges.Cast<Autodesk.Revit.DB.Edge>()).SelectMany(e => e.Tessellate())
            .Select(axis.DotProduct).ToArray();
        var extents = new[] { source.Min(), source.Max() };
        for (int end = 0; end < joins.Length; end++)
        {
            int index = end;
            if (joins[end].Any(id => id != wall.Id))
            {
                if (!WallUtils.IsWallJoinAllowedAtEnd(wall, end)) continue;
                var original = ((LocationCurve)wall.Location).get_JoinType(end);
                foreach (var type in new[] { JoinType.Abut, JoinType.Miter, JoinType.SquareOff }.Where(t => t != original))
                    yield return curve => curve.set_JoinType(index, type);
                continue;
            }
            var endpoint = line.GetEndPoint(end);
            double delta = extents[end] - axis.DotProduct(local.OfPoint(endpoint));
            if (Math.Abs(delta) <= Geometry.Feet(BoundsToleranceM) || Math.Abs(delta) > Geometry.Feet(0.3)) continue;
            var target = endpoint + axis * delta;
            var opposite = line.GetEndPoint(1 - end);
            if (target.DistanceTo(opposite) <= wall.Document.Application.ShortCurveTolerance ||
                (target - opposite).DotProduct(axis) * (end == 0 ? -1 : 1) <= 0) continue;
            yield return curve => curve.Curve = Line.CreateBound(index == 0 ? target : opposite, index == 0 ? opposite : target);
        }
    }

    static bool GeometryError(Exception error) => error is Autodesk.Revit.Exceptions.ApplicationException or InvalidDataException
        or InvalidOperationException or ArgumentException or AggregateException or IOException;

    static void Dispose(IEnumerable<Solid> solids) { foreach (var solid in solids) solid.Dispose(); }
}
