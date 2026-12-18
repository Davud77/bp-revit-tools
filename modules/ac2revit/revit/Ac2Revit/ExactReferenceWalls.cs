using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using System.Text.Json;

namespace Ac2Revit;

internal static class ExactReferenceWalls
{
    const double VolumeToleranceM3 = 0.000001;
    const double BoundToleranceMeters = 0.0001;

    sealed record Pair(long ImportedId, long ReferenceId, string SourceGuid, string Mark);
    sealed record WallResult(long ImportedId, long? ReferenceId, string SourceGuid, string Status,
        double? MissingM3 = null, double? ExcessM3 = null, double? BoundsDifferenceM = null, string? Error = null);

    internal static object Audit(UIApplication ui, string targetPath, string referencePath, string pairingPath,
        string reportPath, Action<int, int>? progress, string? template = null,
        IReadOnlySet<long>? selection = null, string expectedPreview = "")
    {
        targetPath = ArchicadRvtAudit.LocalProjectPath(targetPath);
        referencePath = ArchicadRvtAudit.LocalProjectPath(referencePath);
        if (targetPath.Equals(referencePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Use two different original project files.");

        using var data = JsonDocument.Parse(File.ReadAllBytes(pairingPath));
        var pairs = data.RootElement.GetProperty("walls").EnumerateArray()
            .Where(w => w.TryGetProperty("referenceId", out _))
            .Select(w => new Pair(w.GetProperty("importedId").GetInt64(), w.GetProperty("referenceId").GetInt64(),
                w.S("sourceGuid"), w.S("mark"))).ToDictionary(w => w.ImportedId);
        if (pairs.Values.Select(p => p.ReferenceId).Distinct().Count() != pairs.Count)
            throw new InvalidDataException("The wall matching is not one-to-one.");
        var openTarget = ArchicadRvtAudit.FindOpen(ui, targetPath);
        var target = openTarget ?? ui.Application.OpenDocumentFile(targetPath);
        try
        {
            var openReference = ArchicadRvtAudit.FindOpen(ui, referencePath);
            var reference = openReference ?? ui.Application.OpenDocumentFile(referencePath);
            try
            {
                var walls = new FilteredElementCollector(target).OfClass(typeof(Wall)).Cast<Wall>()
                    .OrderBy(w => w.Id.Value).ToArray();
                var rows = ReadWalls(reference, walls, pairs, progress);
                if (template != null)
                    return Trim(target, reference, walls, pairs, rows, template, reportPath, selection, expectedPreview, progress);
                var warningIds = WallJunctionRepair.WarningKeys(target).Order().ToArray();
                var summary = rows.GroupBy(row => row.Status).ToDictionary(g => g.Key, g => g.Count());
                Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
                File.WriteAllText(reportPath, JsonSerializer.Serialize(new
                {
                    targetPath, referencePath, summary, walls = rows, warningIds,
                    tolerances = new { volumeM3 = VolumeToleranceM3, boundsMeters = BoundToleranceMeters },
                    materialsAndLayerInterfacesVerified = false
                }, Json.Options));
                return new { status = "complete", reportPath, summary, warnings = warningIds.Length };
            }
            finally { if (openReference == null) reference.Close(false); }
        }
        finally { if (openTarget == null) target.Close(false); }
    }

    static WallResult[] ReadWalls(Document reference, Wall[] walls, Dictionary<long, Pair> pairs, Action<int, int>? progress)
    {
        var rows = new WallResult[walls.Length];
        for (int i = 0; i < walls.Length; ++i)
        {
            if (i % 10 == 0) progress?.Invoke(i, walls.Length);
            rows[i] = Compare(reference, walls[i], pairs.GetValueOrDefault(walls[i].Id.Value));
        }
        return rows;
    }

    static object Trim(Document target, Document reference, Wall[] walls, Dictionary<long, Pair> pairs, WallResult[] before,
        string template, string reportPath, IReadOnlySet<long>? selection, string expectedPreview, Action<int, int>? progress)
    {
        bool apply = expectedPreview.Length > 0;
        var candidates = before.Where(r => selection == null || selection.Count == 0
            ? r.Status == "excessOnly"
            : selection.Contains(r.ImportedId) && r.Status is "excessOnly" or "missingOnly" or "missingAndExcess").ToArray();
        var warnings = WallJunctionRepair.WarningKeys(target);
        var rooms = WallJunctionRepair.RoomAreas(target);
        string folder = Path.Combine(Path.GetDirectoryName(reportPath)!, "voids-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var report = new Report { Mode = "exactReferenceWallTrim" };
        var accepted = new List<long>();
        using var group = new TransactionGroup(target, "Match wall solid to Archicad");
        group.Start();
        try
        {
            for (int i = 0; i < candidates.Length; ++i)
            {
                var row = candidates[i];
                progress?.Invoke(i, candidates.Length);
                var wall = (Wall)target.GetElement(new ElementId(row.ImportedId));
                var pair = pairs[row.ImportedId];
                var source = reference.GetElement(new ElementId(pair.ReferenceId));
                var result = row.Status == "excessOnly"
                    ? TryTrim(target, reference, wall, source, pair, template, folder, warnings, rooms, report)
                    : TryEnvelope(target, reference, wall, source, pair, template, folder, warnings, rooms, report);
                if (result) accepted.Add(row.ImportedId);
            }
            var after = ReadWalls(reference, walls, pairs, null);
            for (int i = 0; i < after.Length; ++i)
                if (accepted.Contains(after[i].ImportedId))
                    after[i] = Compare(reference, walls[i], pairs[after[i].ImportedId], folder);
            var regressions = before.Zip(after).Where(p => Regressed(p.First, p.Second)).Select(p => p.First.ImportedId).ToArray();
            bool permitted = accepted.Count > 0 && regressions.Length == 0 && WallJunctionRepair.WarningKeys(target).IsSubsetOf(warnings)
                && accepted.All(id => after.Single(r => r.ImportedId == id).Status == "bodyMatches");
            string preview = Json.Hash(new
            {
                target = target.PathName, reference = reference.PathName,
                accepted = accepted.Select(id => new { id, source = reference.GetElement(new ElementId(pairs[id].ReferenceId)).VersionGuid }),
                before, after
            });
            var summary = after.GroupBy(row => row.Status).ToDictionary(g => g.Key, g => g.Count());
            string status = permitted ? (apply ? "applied" : "preview") : "noApprovedExactEdits";
            if (permitted && apply && preview != expectedPreview)
                throw new InvalidDataException("The exact trim results changed since preview.");
            File.WriteAllText(reportPath, JsonSerializer.Serialize(new
            {
                status, preview, accepted, regressions, before, after, summary, rooms = rooms.Count,
                materialsAndLayerInterfacesVerified = false, attempts = report.Items
            }, Json.Options));
            if (permitted && apply)
            {
                if (group.Assimilate() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit rejected the verified exact trim.");
                target.Save();
            }
            else group.RollBack();
            return new { status, preview, accepted, regressions, summary, reportPath };
        }
        finally { if (group.GetStatus() == TransactionStatus.Started) group.RollBack(); }
    }

    static bool Regressed(WallResult before, WallResult after)
    {
        if (before.Status == "bodyMatches") return after.Status != "bodyMatches";
        if (before.MissingM3 == null) return false;
        return after.MissingM3 == null || after.MissingM3 > before.MissingM3 + VolumeToleranceM3 ||
            after.ExcessM3 > before.ExcessM3 + VolumeToleranceM3;
    }

    static bool TryEnvelope(Document target, Document reference, Wall wall, Element source, Pair pair, string template,
        string folder, HashSet<string> warnings, IReadOnlyDictionary<ElementId, double> rooms, Report report)
    {
        if (wall.Pinned || wall.GroupId != ElementId.InvalidElementId || wall.Location is not LocationCurve { Curve: Line } ||
            wall.SketchId != ElementId.InvalidElementId)
            return false;
        var inserts = InsertBounds(target, wall);
        var referenceSolids = NativeGeometry.Solids(source);
        var referenceBounds = GetBounds(referenceSolids);
        var candidates = new (int Ends, bool Extend, bool Vertical, bool RemoveFloorCuts)[]
        {
            (1, false, false, false), (2, false, false, false), (3, false, false, false),
            (1, true, false, false), (2, true, false, false), (3, true, false, false),
            (0, false, false, true), (3, true, false, true),
            (0, false, true, false), (3, true, true, false), (3, true, true, true)
        };
        try
        {
            foreach (var (ends, extend, vertical, removeFloorCuts) in candidates)
            {
                using var group = new TransactionGroup(target, "Test native wall end geometry");
                group.Start();
                try
                {
                    using (var transaction = new Transaction(target, "Evaluate wall envelope"))
                    {
                        transaction.Start();
                        var options = transaction.GetFailureHandlingOptions();
                        options.SetFailuresPreprocessor(new RollBackOnFailure());
                        options.SetClearAfterRollback(true);
                        transaction.SetFailureHandlingOptions(options);
                        for (int end = 0; end < 2; ++end)
                            if ((ends & (1 << end)) != 0)
                                WallUtils.DisallowWallJoinAtEnd(wall, end);
                        if (removeFloorCuts)
                        {
                            var floors = JoinGeometryUtils.GetJoinedElements(target, wall).Select(target.GetElement).OfType<Floor>().ToArray();
                            if (floors.Length == 0) continue;
                            foreach (var floor in floors) JoinGeometryUtils.UnjoinGeometry(target, wall, floor);
                        }
                        target.Regenerate();
                        if (vertical)
                        {
                            var current = NativeGeometry.Solids(wall);
                            try { if (!ExpandVertical(wall, GetBounds(current), referenceBounds)) continue; }
                            finally { foreach (var solid in current) solid.Dispose(); }
                            target.Regenerate();
                        }
                        if (extend)
                        {
                            var location = (LocationCurve)wall.Location;
                            var line = (Line)location.Curve;
                            var start = line.GetEndPoint(0);
                            var finish = line.GetEndPoint(1);
                            var direction = (finish - start).Normalize();
                            var projected = referenceSolids.SelectMany(s => s.Edges.Cast<Autodesk.Revit.DB.Edge>())
                                .SelectMany(e => e.Tessellate()).Select(p => (p - start).DotProduct(direction)).ToArray();
                            double startExtension = (ends & 1) != 0 ? Math.Min(0, projected.Min()) : 0;
                            double endExtension = (ends & 2) != 0 ? Math.Max(0, projected.Max() - line.Length) : 0;
                            double longest = Math.Max(-startExtension, endExtension);
                            if (longest > Geometry.Feet(0.6001)) continue;
                            if (longest >= Geometry.Feet(0.001))
                            {
                                location.Curve = Line.CreateBound(start + direction * startExtension, finish + direction * endExtension);
                                target.Regenerate();
                            }
                            else if (!vertical && !removeFloorCuts) continue;
                        }
                        if (transaction.Commit() != TransactionStatus.Committed) continue;
                    }
                    if (!inserts.SequenceEqual(InsertBounds(target, wall)) || !WallJunctionRepair.RoomsProtected(target, rooms) ||
                        !WallJunctionRepair.WarningKeys(target).IsSubsetOf(warnings)) continue;
                    string attemptFolder = Path.Combine(folder, $"envelope-{wall.Id.Value}-{extend}-{ends}-{vertical}-{removeFloorCuts}");
                    Directory.CreateDirectory(attemptFolder);
                    var measured = Compare(reference, wall, pair, attemptFolder);
                    if (measured.Status == "excessOnly")
                    {
                        if (!TryTrim(target, reference, wall, source, pair, template, attemptFolder, warnings, rooms, report))
                            continue;
                    }
                    else if (measured.Status != "bodyMatches") continue;
                    if (group.Assimilate() != TransactionStatus.Committed) continue;
                    report.Add(pair.SourceGuid, "WallEnvelope", "exactBody",
                        $"End flags {ends}. Extend {extend}. Vertical {vertical}. Remove floor cut {removeFloorCuts}.", wall.UniqueId);
                    return true;
                }
                catch (Exception error) when (error is Autodesk.Revit.Exceptions.ApplicationException or InvalidDataException)
                {
                    report.Add(pair.SourceGuid, "WallEnvelope", "rejected", error.Message, wall.UniqueId);
                }
                finally { if (group.GetStatus() == TransactionStatus.Started) group.RollBack(); }
            }
            report.Add(pair.SourceGuid, "WallEnvelope", "unresolved", "The tested native envelopes do not reproduce the reference.", wall.UniqueId);
            return false;
        }
        finally { foreach (var solid in referenceSolids) solid.Dispose(); }
    }

    static bool ExpandVertical(Wall wall, (XYZ Min, XYZ Max) current, (XYZ Min, XYZ Max) reference)
    {
        double lower = Math.Min(0, reference.Min.Z - current.Min.Z);
        double raise = Math.Max(0, reference.Max.Z - current.Max.Z);
        double change = Math.Max(-lower, raise);
        if (change < Geometry.Feet(0.001) || change > Geometry.Feet(0.3))
            return false;
        void SetOffset(BuiltInParameter id, double delta)
        {
            var p = wall.get_Parameter(id);
            if (p == null || p.IsReadOnly || !p.Set(p.AsDouble() + delta))
                throw new InvalidDataException("An attached or constrained wall offset is not editable.");
        }
        if (lower < 0) SetOffset(BuiltInParameter.WALL_BASE_OFFSET, lower);
        if (wall.get_Parameter(BuiltInParameter.WALL_HEIGHT_TYPE)?.AsElementId() == ElementId.InvalidElementId)
            SetOffset(BuiltInParameter.WALL_USER_HEIGHT_PARAM, raise - lower);
        else if (raise > 0) SetOffset(BuiltInParameter.WALL_TOP_OFFSET, raise);
        return true;
    }

    static bool TryTrim(Document target, Document reference, Wall wall, Element source, Pair pair, string template, string folder,
        HashSet<string> warnings, IReadOnlyDictionary<ElementId, double> rooms, Report report)
    {
        var key = pair.SourceGuid;
        var tag = Storage.Read(wall);
        if (wall.Pinned || wall.GroupId != ElementId.InvalidElementId || tag == null) return false;
        var type = wall.GetTypeId();
        var inserts = InsertBounds(target, wall);
        using var group = new TransactionGroup(target, "Trim excess wall solid");
        List<Solid> actual = [], expected = [], cuts = [];
        try
        {
            actual = NativeGeometry.Solids(wall);
            expected = NativeGeometry.Solids(source);
            var box = wall.get_BoundingBox(null) ?? throw new InvalidDataException("Wall bounds unavailable");
            var origin = (box.Min + box.Max) / 2;
            var transform = Transform.CreateTranslation(origin.Negate());
            foreach (var solid in actual)
            {
                var excess = SolidUtils.CreateTransformed(solid, Transform.Identity);
                try
                {
                    foreach (var subtract in expected)
                    {
                        if (excess.Volume < 1e-12) break;
                        var difference = BooleanOperationsUtils.ExecuteBooleanOperation(excess, subtract, BooleanOperationsType.Difference);
                        excess.Dispose();
                        excess = difference;
                    }
                    if (excess.Volume > 1e-12) cuts.Add(SolidUtils.CreateTransformed(excess, transform));
                }
                finally { excess.Dispose(); }
            }
            if (cuts.Count == 0) throw new InvalidDataException("No sound excess solid.");
            string file = Path.Combine(folder, "AC2R_ReferenceTrim_" + wall.Id.Value + ".rfa");
            CutBeamReplacer.BuildVoid(target.Application, template, file, cuts, report, key);
            group.Start();
            ElementId cutterId;
            using (var transaction = new Transaction(target, "Apply exact wall void"))
            {
                transaction.Start();
                var options = transaction.GetFailureHandlingOptions();
                options.SetFailuresPreprocessor(new RollBackOnFailure());
                options.SetClearAfterRollback(true);
                transaction.SetFailureHandlingOptions(options);
                if (!target.LoadFamily(file, out var family) || family == null)
                    throw new InvalidDataException("Could not load the void family.");
                var symbol = (FamilySymbol)target.GetElement(family.GetFamilySymbolIds().Single());
                if (!symbol.IsActive) symbol.Activate();
                target.Regenerate();
                var cutter = target.Create.NewFamilyInstance(origin, symbol, StructuralType.NonStructural);
                cutterId = cutter.Id;
                target.Regenerate();
                InstanceVoidCutUtils.AddInstanceVoidCut(target, wall, cutter);
                Storage.Tag(cutter, tag.Value.Project, "reference-trim:" + key, source.VersionGuid.ToString());
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidDataException("Revit rejected the trim or raised a warning.");
            }
            var proof = Compare(reference, wall, pair, folder);
            if (proof.Status != "bodyMatches")
                throw new InvalidDataException("The trimmed wall does not match the reference: " + proof.Status);
            // Revit reports the newly attached void itself in FindInserts.
            if (wall.GetTypeId() != type || !inserts.SequenceEqual(InsertBounds(target, wall, cutterId)))
                throw new InvalidDataException("Wall type or insert positions changed.");
            if (!WallJunctionRepair.RoomsProtected(target, rooms))
                throw new InvalidDataException("An existing room was no longer within its area tolerance.");
            if (!WallJunctionRepair.WarningKeys(target).IsSubsetOf(warnings))
                throw new InvalidDataException("Revit reported a new warning.");
            if (group.Assimilate() != TransactionStatus.Committed)
                throw new InvalidOperationException("Revit rolled back the candidate.");
            report.Add(key, "WallTrim", "exactBody", "BRep difference checked in both directions.", wall.UniqueId);
            return true;
        }
        catch (Exception error) when (error is Autodesk.Revit.Exceptions.ApplicationException or InvalidOperationException or InvalidDataException)
        {
            if (group.GetStatus() == TransactionStatus.Started) group.RollBack();
            report.Add(key, "WallTrim", "rejected", error.Message, wall.UniqueId);
            return false;
        }
        finally { foreach (var solid in actual.Concat(expected).Concat(cuts)) solid.Dispose(); }
    }

    internal static string[] InsertBounds(Document doc, Wall wall, ElementId? newCutter = null) => wall.FindInserts(true, false, true, true)
        .Where(id => id != newCutter).OrderBy(id => id.Value)
        .Select(id =>
        {
            using var box = doc.GetElement(id)?.get_BoundingBox(null);
            static string Point(XYZ p) => FormattableString.Invariant($"{p.X:F7},{p.Y:F7},{p.Z:F7}");
            return box == null ? id.Value.ToString() : $"{id.Value}:{Point(box.Min)}:{Point(box.Max)}";
        }).ToArray();

    internal sealed class RollBackOnFailure : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor) =>
            accessor.GetFailureMessages().Count == 0 ? FailureProcessingResult.Continue : FailureProcessingResult.ProceedWithRollBack;
    }

    static WallResult Compare(Document reference, Wall wall, Pair? pair, string? planarProofFolder = null)
    {
        long id = wall.Id.Value;
        string guid = Storage.Read(wall)?.Key ?? "";
        if (pair == null) return new(id, null, guid, "unmatched");
        if (!guid.Equals(pair.SourceGuid, StringComparison.OrdinalIgnoreCase) ||
            reference.GetElement(new ElementId(pair.ReferenceId)) is not DirectShape expected ||
            expected.Category?.Id.Value != (long)BuiltInCategory.OST_Walls || expected.Name != pair.Mark)
            return new(id, pair.ReferenceId, guid, "identityMismatch");
        List<Solid> actualSolids = [], expectedSolids = [];
        try
        {
            actualSolids = NativeGeometry.Solids(wall);
            expectedSolids = NativeGeometry.Solids(expected);
            if (actualSolids.Count == 0 || expectedSolids.Count == 0)
                return new(id, pair.ReferenceId, guid, "solidUnavailable");
            var actualBounds = GetBounds(actualSolids);
            var expectedBounds = GetBounds(expectedSolids);
            double bounds = UnitUtils.ConvertFromInternalUnits(Math.Max(
                actualBounds.Min.DistanceTo(expectedBounds.Min), actualBounds.Max.DistanceTo(expectedBounds.Max)), UnitTypeId.Meters);
            double missing, excess;
            try
            {
                missing = NativeGeometry.DifferenceVolume(expectedSolids, actualSolids);
                excess = NativeGeometry.DifferenceVolume(actualSolids, expectedSolids);
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException) when (planarProofFolder != null && bounds <= BoundToleranceMeters)
            {
                PlanarSolidVerification.Verify(actualSolids, expectedSolids, planarProofFolder, guid);
                return new(id, pair.ReferenceId, guid, "bodyMatches", 0, 0, bounds);
            }
            string status;
            if (missing <= VolumeToleranceM3 && excess <= VolumeToleranceM3)
                status = bounds <= BoundToleranceMeters ? "bodyMatches" : "boundsMismatch";
            else if (missing <= VolumeToleranceM3)
                status = "excessOnly";
            else
                status = excess <= VolumeToleranceM3 ? "missingOnly" : "missingAndExcess";
            if (status == "bodyMatches" && planarProofFolder != null &&
                actualSolids.Concat(expectedSolids).All(s => s.Faces.Cast<Face>().All(f => f is PlanarFace)))
            {
                try { PlanarSolidVerification.Verify(actualSolids, expectedSolids, planarProofFolder, guid); }
                catch (InvalidDataException error) { return new(id, pair.ReferenceId, guid, "surfaceMismatch", missing, excess, bounds, error.Message); }
            }
            return new(id, pair.ReferenceId, guid, status, missing, excess, bounds);
        }
        catch (Autodesk.Revit.Exceptions.ApplicationException error)
        {
            return new(id, pair.ReferenceId, guid, "booleanUnavailable", Error: error.Message);
        }
        finally
        {
            foreach (var s in actualSolids.Concat(expectedSolids)) s.Dispose();
        }
    }

    internal static (XYZ Min, XYZ Max) GetBounds(IEnumerable<Solid> solids)
    {
        var points = new List<XYZ>();
        foreach (var solid in solids)
        {
            using var box = solid.GetBoundingBox();
            for (int i = 0; i < 8; ++i)
                points.Add(box.Transform.OfPoint(new XYZ(
                    (i & 1) == 0 ? box.Min.X : box.Max.X,
                    (i & 2) == 0 ? box.Min.Y : box.Max.Y,
                    (i & 4) == 0 ? box.Min.Z : box.Max.Z)));
        }
        return (new XYZ(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z)),
                new XYZ(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z)));
    }
}
