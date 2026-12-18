using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using System.Text.Json;

namespace Ac2Revit;

/// <summary>Resolve join settings and end lengths against explicit, measured source sections without replacing wall hosts.</summary>
internal static class WallJunctionRepair
{
    const double ScoreTolerance = 0.00025;
    const double NeighborTolerance = 0.000025;
    const double MaximumEndChange = 0.60;
    const double MaximumRoomAreaChange = 0.25;

    sealed record Interval(double Start, double End);
    sealed record Probe(Line Line, double WeightMeters, Interval[] Expected);
    sealed record Target(string Key, Wall Wall, XYZ Start, XYZ Direction, double ExpectedStart, double ExpectedEnd,
        Probe[] Probes, string[] Neighbors);
    sealed record Choice(int End, JoinType? Type, bool Extend)
    {
        public string Description => Extend ? $"end {End}: source extent" : $"end {End}: {Type?.ToString() ?? "isolated"}";
    }

    public static object Run(Document doc, string input, string output, Action<int, int>? progress = null, int limit = 0,
        IReadOnlySet<long>? selectedWallIds = null)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(input));
        var root = json.RootElement;
        if (root.S("format") != "ac2r.wall-junction-probes/1")
            throw new InvalidDataException("Unknown wall probe format");
        using var references = new VerifiedReferenceScope();
        if (root.S("referenceRvtPath").Length > 0)
            VerifiedReferenceScope.Verify(root.S("referenceRvtPath"), root.S("referenceRvtHash"));
        else
            VerifiedReferenceScope.Verify(root.S("ifcPath"), root.S("ifcHash"));
        string project = root.S("projectId");
        var index = Storage.Index(doc, project);
        var inputRows = root.GetProperty("walls").EnumerateArray().ToArray();
        var targets = inputRows
            .Where(r => index.GetValueOrDefault(r.S("key")) is Wall { Location: LocationCurve })
            .Select(r => Read(r, (Wall)index[r.S("key")]))
            .ToDictionary(r => r.Key, StringComparer.OrdinalIgnoreCase);
        var keysById = targets.Values.ToDictionary(t => t.Wall.Id, t => t.Key);
        var spatialNeighbors = BuildSpatialNeighbors(targets.Values);
        var roomAreas = RoomAreas(doc);
        var initialWarnings = WarningKeys(doc);
        var report = new Report { ProjectId = project, Mode = "wallJunctionRepair" };
        var before = targets.Values.ToDictionary(t => t.Key, Score, StringComparer.OrdinalIgnoreCase);
        var scores = before.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
        var chosen = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var eligible = targets.Values.Where(t => double.IsFinite(scores[t.Key]) && scores[t.Key] > ScoreTolerance &&
                (selectedWallIds == null || selectedWallIds.Contains(t.Wall.Id.Value)))
            .OrderByDescending(t => scores[t.Key]).ThenBy(t => t.Key).ToArray();
        if (limit > 0) eligible = eligible.Take(limit).ToArray();

        int completed = 0;
        foreach (var target in eligible)
        {
            progress?.Invoke(completed++, eligible.Length);
            var wall = target.Wall;
            if (wall.Pinned || wall.GroupId != ElementId.InvalidElementId || wall.Location is not LocationCurve lc || lc.Curve is not Line)
                continue;
            var hosted = HostedPoints(doc, wall);
            for (int end = 0; end < 2 && scores[target.Key] > ScoreTolerance; ++end)
            {
                var neighbors = target.Neighbors.Concat(spatialNeighbors[target.Key]).Append(target.Key)
                    .Where(targets.ContainsKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var unscoredNeighbors = new HashSet<ElementId>();
                if (!AddNativeNeighbors(lc, keysById, neighbors, unscoredNeighbors) || unscoredNeighbors.Count != 0)
                    continue;
                var choices = new List<Choice> { new(end, null, false), new(end, JoinType.Abut, false),
                    new(end, JoinType.Miter, false), new(end, JoinType.SquareOff, false) };
                if (wall.SketchId == ElementId.InvalidElementId)
                    choices.Add(new(end, null, true));

                Choice? best = null;
                double bestScore = scores[target.Key];
                foreach (var choice in choices)
                {
                    using var trial = new Transaction(doc, "Test source wall junction");
                    trial.Start();
                    var trialOptions = trial.GetFailureHandlingOptions();
                    trialOptions.SetClearAfterRollback(true);
                    trial.SetFailureHandlingOptions(trialOptions);
                    try
                    {
                        if (!Apply(doc, target, choice) || !SameHostedPoints(doc, wall, hosted)) continue;
                        double trialScore = Score(target);
                        if (trialScore >= bestScore - ScoreTolerance) continue;
                        var actualNeighbors = neighbors.ToHashSet(StringComparer.OrdinalIgnoreCase);
                        var trialUnknown = new HashSet<ElementId>();
                        if (!AddNativeNeighbors(lc, keysById, actualNeighbors, trialUnknown) || trialUnknown.Count != 0)
                            continue;
                        if (actualNeighbors.Any(key => key != target.Key &&
                            Score(targets[key]) > Math.Min(scores[key], before[key]) + NeighborTolerance))
                            continue;
                        if (!RoomsProtected(doc, roomAreas)) continue;
                        bestScore = trialScore;
                        best = choice;
                    }
                    catch (Autodesk.Revit.Exceptions.ApplicationException) { }
                    finally { if (trial.GetStatus() == TransactionStatus.Started) trial.RollBack(trialOptions); }
                }
                if (best == null) continue;

                using var group = new TransactionGroup(doc, "Restore source wall junction");
                group.Start();
                try
                {
                    using (var edit = new Transaction(doc, "Set verified wall end"))
                    {
                        edit.Start();
                        var options = edit.GetFailureHandlingOptions();
                        options.SetFailuresPreprocessor(new RepairFailures(report, target.Key, initialWarnings));
                        options.SetClearAfterRollback(true);
                        edit.SetFailureHandlingOptions(options);
                        if (!Apply(doc, target, best) || edit.Commit() != TransactionStatus.Committed)
                            throw new InvalidOperationException("Revit declined the tested end change");
                    }
                    if (!SameHostedPoints(doc, wall, hosted))
                        throw new InvalidOperationException("An insert changed its identity or position");
                    if (!RoomsProtected(doc, roomAreas))
                        throw new InvalidOperationException("An existing room no longer meets the area protection limit");
                    if (!WarningKeys(doc).IsSubsetOf(initialWarnings))
                        throw new InvalidOperationException("Revit reported a new warning after changing the wall end");
                    if (!AddNativeNeighbors(lc, keysById, neighbors, unscoredNeighbors) || unscoredNeighbors.Count != 0)
                        throw new InvalidOperationException("The change involves a wall unavailable for comparison");
                    var readback = neighbors.ToDictionary(key => key, key => Score(targets[key]), StringComparer.OrdinalIgnoreCase);
                    if (readback[target.Key] >= scores[target.Key] - ScoreTolerance ||
                        readback.Any(kv => kv.Key != target.Key && kv.Value > Math.Min(scores[kv.Key], before[kv.Key]) + NeighborTolerance))
                        throw new InvalidOperationException("Committed geometry did not pass the source comparison");
                    if (group.Assimilate() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit rolled back the tested change");
                    foreach (var (key, score) in readback) scores[key] = score;
                    if (!chosen.TryGetValue(target.Key, out var list)) chosen[target.Key] = list = [];
                    list.Add(best.Description);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Autodesk.Revit.Exceptions.ApplicationException)
                {
                    if (group.GetStatus() == TransactionStatus.Started) group.RollBack();
                    report.Add(target.Key, "WallJunction", "rolledBack", ex.Message);
                }
            }
        }
        var rows = targets.Values.Select(target =>
        {
            double initial = before[target.Key];
            double final = Score(target);
            string status = !double.IsFinite(initial) || !double.IsFinite(final) ? "noNativeGeometry"
                : final <= ScoreTolerance ? (initial <= ScoreTolerance ? "withinTolerance" : "corrected")
                : final < initial - ScoreTolerance ? "improved" : final > initial + NeighborTolerance ? "regressed" : "unresolved";
            return new { sourceGuid = target.Key, id = target.Wall.Id.Value,
                beforeSquareMeters = double.IsFinite(initial) ? initial : (double?)null,
                afterSquareMeters = double.IsFinite(final) ? final : (double?)null,
                status, operations = chosen.GetValueOrDefault(target.Key) ?? [] };
        }).ToArray();
        var skipped = root.GetProperty("skipped").Read<List<Skipped>>();
        skipped.AddRange(inputRows.Where(r => !targets.ContainsKey(r.S("key")))
            .Select(r => new Skipped(r.S("key"), "Native wall with a location curve unavailable")));
        var result = new { initial = before.Count, outcomes = rows.GroupBy(r => r.status).ToDictionary(g => g.Key, g => g.Count()),
            acceptedWallEdits = chosen.Count, scoreToleranceSquareMeters = ScoreTolerance, walls = rows,
            protectedRooms = roomAreas.Count, maximumRoomAreaChangeSquareMeters = MaximumRoomAreaChange,
            skipped, warnings = report.Items };
        File.WriteAllText(output, JsonSerializer.Serialize(result, Json.Options));
        return new { result.initial, result.outcomes, result.acceptedWallEdits };
    }

    sealed record Skipped(string Key, string Reason);

    static string WarningKey(FailureDefinitionId failure, IEnumerable<ElementId> primary, IEnumerable<ElementId> additional) =>
        failure.Guid + ":" + string.Join(",", primary.Concat(additional).Select(id => id.Value).Distinct().Order());

    internal static HashSet<string> WarningKeys(Document doc) => doc.GetWarnings().Select(w =>
        WarningKey(w.GetFailureDefinitionId(), w.GetFailingElements(), w.GetAdditionalElements())).ToHashSet(StringComparer.Ordinal);

    sealed class RepairFailures(Report report, string key, IReadOnlySet<string> initialWarnings) : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            bool reject = false;
            foreach (var failure in accessor.GetFailureMessages())
            {
                bool warning = failure.GetSeverity() == FailureSeverity.Warning;
                var signature = WarningKey(failure.GetFailureDefinitionId(), failure.GetFailingElementIds(), failure.GetAdditionalElementIds());
                if (warning && initialWarnings.Contains(signature))
                    accessor.DeleteWarning(failure);
                else
                {
                    reject = true;
                    report.Add(key, "WallJunction", warning ? "newWarning" : "revitError",
                        failure.GetDescriptionText() + " [" + signature + "]");
                }
            }
            return reject ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
        }
    }

    static double AreaMeters(Room room) => UnitUtils.ConvertFromInternalUnits(room.Area, UnitTypeId.SquareMeters);

    internal static Dictionary<ElementId, double> RoomAreas(Document doc) =>
        new FilteredElementCollector(doc).OfClass(typeof(SpatialElement)).Cast<SpatialElement>()
            .OfType<Room>().Where(room => room.Area > 0)
            .ToDictionary(room => room.Id, AreaMeters);

    internal static bool RoomsProtected(Document doc, IReadOnlyDictionary<ElementId, double> baseline) =>
        baseline.All(pair => doc.GetElement(pair.Key) is Room room &&
            room.Area > 0 && Math.Abs(AreaMeters(room) - pair.Value) <= MaximumRoomAreaChange);

    static Dictionary<string, List<string>> BuildSpatialNeighbors(IEnumerable<Target> targets)
    {
        var walls = targets.Select(t => (t.Key, Box: t.Wall.get_BoundingBox(null))).ToArray();
        var result = walls.ToDictionary(w => w.Key, _ => new List<string>(), StringComparer.OrdinalIgnoreCase);
        double radius = Geometry.Feet(0.9);
        double verticalTolerance = Geometry.Feet(0.02);
        for (int i = 0; i < walls.Length; ++i)
        {
            var a = walls[i].Box;
            if (a == null) continue;
            for (int j = i + 1; j < walls.Length; ++j)
            {
                var b = walls[j].Box;
                // Join cleanup can affect a short wall ending at the next story.
                if (b == null || Math.Max(b.Min.Z - a.Max.Z, a.Min.Z - b.Max.Z) > verticalTolerance) continue;
                double dx = Math.Max(0, Math.Max(b.Min.X - a.Max.X, a.Min.X - b.Max.X));
                double dy = Math.Max(0, Math.Max(b.Min.Y - a.Max.Y, a.Min.Y - b.Max.Y));
                if (dx * dx + dy * dy > radius * radius) continue;
                result[walls[i].Key].Add(walls[j].Key);
                result[walls[j].Key].Add(walls[i].Key);
            }
        }
        return result;
    }

    static Target Read(JsonElement row, Wall wall)
    {
        var axis = row.GetProperty("axis").EnumerateArray().ToArray();
        XYZ Pos(JsonElement xy) => new(Geometry.Feet(xy[0].GetDouble()), Geometry.Feet(xy[1].GetDouble()), 0);
        var start = Pos(axis[0]);
        XYZ direction = (Pos(axis[1]) - start).Normalize();
        var span = row.GetProperty("targetSpan");
        var probes = row.GetProperty("probes").EnumerateArray().Select(p =>
        {
            double z = Geometry.Feet(p[2].GetDouble());
            var a = new XYZ(Geometry.Feet(p[0].GetDouble()), Geometry.Feet(p[1].GetDouble()), z);
            var b = new XYZ(Geometry.Feet(p[3].GetDouble()), Geometry.Feet(p[4].GetDouble()), z);
            var expected = p[6].EnumerateArray().Select(v => new Interval(Geometry.Feet(v[0].GetDouble()), Geometry.Feet(v[1].GetDouble()))).ToArray();
            return new Probe(Line.CreateBound(a, b), p[5].GetDouble(), Merge(expected));
        }).ToArray();
        return new(row.S("key"), wall, start, direction, Geometry.Feet(span[0].GetDouble()), Geometry.Feet(span[1].GetDouble()),
            probes, row.GetProperty("neighbors").Read<string[]>());
    }

    static bool AddNativeNeighbors(LocationCurve curve, IReadOnlyDictionary<ElementId, string> keys, HashSet<string> results, HashSet<ElementId> unknown)
    {
        try
        {
            for (int end = 0; end < 2; ++end)
                foreach (Element element in curve.get_ElementsAtJoin(end))
                    if (element is Wall && keys.TryGetValue(element.Id, out var key)) results.Add(key);
                    else if (element is Wall) unknown.Add(element.Id);
            return true;
        }
        catch (Autodesk.Revit.Exceptions.ApplicationException) { return false; }
    }

    static bool Apply(Document doc, Target target, Choice choice)
    {
        var wall = target.Wall;
        var location = (LocationCurve)wall.Location;
        if (choice.Type.HasValue)
        {
            WallUtils.AllowWallJoinAtEnd(wall, choice.End);
            doc.Regenerate();
            var participants = location.get_ElementsAtJoin(choice.End);
            if (participants.Cast<Element>().Count(p => p.Id != wall.Id) == 0) return false;
            if (location.get_JoinType(choice.End) != choice.Type.Value)
                location.set_JoinType(choice.End, choice.Type.Value);
        }
        else
        {
            WallUtils.DisallowWallJoinAtEnd(wall, choice.End);
            doc.Regenerate();
            if (choice.Extend)
            {
                if (location.Curve is not Line line) return false;
                var points = new[] { line.GetEndPoint(0), line.GetEndPoint(1) };
                var tangent = line.Direction;
                double alignment = tangent.DotProduct(target.Direction);
                if (Math.Abs(alignment) < 0.99999) return false;
                var endpoint = points[choice.End];
                bool increasing = (choice.End == 1) == (alignment > 0);
                double goal = increasing ? target.ExpectedEnd : target.ExpectedStart;
                double change = goal - (endpoint - target.Start).DotProduct(target.Direction);
                if (Math.Abs(change) > Geometry.Feet(MaximumEndChange) || Math.Abs(change) < Geometry.Feet(0.005))
                    return false;
                points[choice.End] += tangent.Multiply(change / alignment);
                if (points[0].DistanceTo(points[1]) < Geometry.Feet(0.06)) return false;
                location.Curve = Line.CreateBound(points[0], points[1]);
            }
        }
        doc.Regenerate();
        return true;
    }

    static Dictionary<ElementId, XYZ?> HostedPoints(Document doc, Wall wall) =>
        wall.FindInserts(true, false, true, true).ToDictionary(id => id, id => (doc.GetElement(id)?.Location as LocationPoint)?.Point);

    static bool SameHostedPoints(Document doc, Wall wall, IReadOnlyDictionary<ElementId, XYZ?> initial)
    {
        var current = HostedPoints(doc, wall);
        return current.Count == initial.Count && initial.All(pair => current.TryGetValue(pair.Key, out var point)
            && (pair.Value == null ? point == null : point != null && point.DistanceTo(pair.Value) <= Geometry.Feet(0.0005)));
    }

    static Interval[] Merge(IEnumerable<Interval> items)
    {
        var result = new List<Interval>();
        foreach (var item in items.OrderBy(item => item.Start))
        {
            if (result.Count > 0 && item.Start <= result[^1].End + 1e-7)
            {
                var last = result[^1];
                result[^1] = new(last.Start, Math.Max(last.End, item.End));
            }
            else result.Add(item);
        }
        return result.ToArray();
    }

    static double Score(Target target)
    {
        var solids = NativeGeometry.Solids(target.Wall);
        try
        {
            if (solids.Count == 0) return double.PositiveInfinity;
            using var options = new SolidCurveIntersectionOptions();
            double sum = 0;
            foreach (var probe in target.Probes)
            {
                var parts = new List<Interval>();
                var origin = probe.Line.GetEndPoint(0);
                var direction = probe.Line.Direction;
                foreach (var solid in solids)
                {
                    using var intersection = solid.IntersectWithCurve(probe.Line, options);
                    for (int i = 0; i < intersection.SegmentCount; ++i)
                    {
                        using var curve = intersection.GetCurveSegment(i);
                        double a = (curve.GetEndPoint(0) - origin).DotProduct(direction);
                        double b = (curve.GetEndPoint(1) - origin).DotProduct(direction);
                        parts.Add(new(Math.Min(a, b), Math.Max(a, b)));
                    }
                }
                var actual = Merge(parts);
                double different = actual.Sum(r => r.End - r.Start) + probe.Expected.Sum(r => r.End - r.Start);
                foreach (var r in actual)
                    foreach (var e in probe.Expected)
                        different -= 2 * Math.Max(0, Math.Min(r.End, e.End) - Math.Max(r.Start, e.Start));
                sum += UnitUtils.ConvertFromInternalUnits(Math.Max(0, different), UnitTypeId.Meters) * probe.WeightMeters;
            }
            return sum;
        }
        finally { foreach (var solid in solids) solid.Dispose(); }
    }
}

