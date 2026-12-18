using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System.Security.Cryptography;
using System.Text.Json;

namespace Ac2Revit;

/// <summary>Read the original Ac2Revit model and Graphisoft RVT export without creating or saving a project file.</summary>
internal static class ArchicadRvtAudit
{
    static readonly BuiltInCategory[] Categories =
    [
        BuiltInCategory.OST_Walls, BuiltInCategory.OST_Floors, BuiltInCategory.OST_GenericModel,
        BuiltInCategory.OST_Toposolid, BuiltInCategory.OST_Topography, BuiltInCategory.OST_Railings,
        BuiltInCategory.OST_StairsRailing, BuiltInCategory.OST_Furniture, BuiltInCategory.OST_SpecialityEquipment
    ];

    internal static object Run(UIApplication ui, string importedPath, string referencePath, string reportPath)
    {
        importedPath = LocalProjectPath(importedPath);
        referencePath = LocalProjectPath(referencePath);
        if (string.Equals(importedPath, referencePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The imported and reference RVT files must be different.");
        string folder = Path.GetDirectoryName(reportPath)!;
        Directory.CreateDirectory(folder);
        var reference = ReadProject(ui, referencePath, Path.Combine(folder, "archicad-walls.jsonl"));
        var imported = ReadProject(ui, importedPath, Path.Combine(folder, "ac2revit-walls.jsonl"));
        File.WriteAllText(reportPath, JsonSerializer.Serialize(new { reference, imported }, Json.Options));
        return new { reportPath, referenceElements = reference.Elements.Length, importedElements = imported.Elements.Length };
    }

    internal static string LocalProjectPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            !Path.GetExtension(path).Equals(".rvt", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new InvalidDataException("An existing local RVT path is required.");
        return Path.GetFullPath(path);
    }

    internal static Document? FindOpen(UIApplication ui, string path) =>
        ui.Application.Documents.Cast<Document>()
            .SingleOrDefault(d => string.Equals(d.PathName, path, StringComparison.OrdinalIgnoreCase));

    internal static object TransferObject(UIApplication ui, string importedPath, string referencePath,
        Manifest manifest, long referenceId, long anchorId, string sourceGuid, string anchorGuid, string expectedPreview)
    {
        importedPath = LocalProjectPath(importedPath);
        referencePath = LocalProjectPath(referencePath);
        var destination = FindOpen(ui, importedPath) ?? throw new InvalidOperationException("Open the target RVT in Revit first.");
        var openReference = FindOpen(ui, referencePath);
        if (string.Equals(importedPath, referencePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The imported and reference RVT files must be different.");
        var reference = openReference ?? ui.Application.OpenDocumentFile(referencePath);
        try
        {
            string project = manifest.Source.ProjectId;
            var source = UniqueObject(manifest, sourceGuid);
            var anchorSource = UniqueObject(manifest, anchorGuid);
            var sourceShape = GetShape(reference, referenceId, source.Mark);
            var referenceAnchor = GetShape(reference, anchorId, anchorSource.Mark);
            var index = Storage.Index(destination, project);
            if (index.ContainsKey(source.SourceGuid))
                throw new InvalidDataException("The source object is already represented.");
            var destinationAnchor = index.GetValueOrDefault(anchorSource.SourceGuid) as DirectShape
                ?? throw new InvalidDataException("The existing companion object was not found in the target.");
            if (BoxDeviation(referenceAnchor, destinationAnchor) > Geometry.Feet(0.025))
                throw new InvalidDataException("The companion object's geometry or coordinates differ by more than 25 mm.");
            var existing = new FilteredElementCollector(destination).OfClass(typeof(DirectShape)).Cast<DirectShape>();
            string ifcGuid = sourceShape.get_Parameter(BuiltInParameter.IFC_GUID)?.AsString() ?? "";
            if (existing.Any(e => e.Name == source.Mark ||
                e.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() == source.Mark ||
                (ifcGuid.Length > 0 && e.get_Parameter(BuiltInParameter.IFC_GUID)?.AsString() == ifcGuid)))
                throw new InvalidDataException("An object with the source mark or export IFC GUID already exists.");

            string preview = Json.Hash(new
            {
                importedPath, referencePath, project, source.SourceGuid, source.ContentHash, sourceShape.UniqueId,
                sourceShape.VersionGuid, anchor = destinationAnchor.UniqueId, anchorVersion = destinationAnchor.VersionGuid
            });
            bool apply = expectedPreview.Length > 0;
            if (apply && !string.Equals(preview, expectedPreview, StringComparison.Ordinal))
                throw new InvalidDataException("The source or the target changed after preview.");
            var report = new Report { ProjectId = project, Mode = "archicadRvtObject" };
            using var group = new TransactionGroup(destination, "Restore Archicad object");
            group.Start();
            try
            {
                ElementId copiedId;
                using (var transaction = new Transaction(destination, "Copy Archicad DirectShape"))
                {
                    transaction.Start();
                    NativeGeometry.Configure(transaction, report, source.SourceGuid, "ArchicadRvtObject");
                    using var options = new CopyPasteOptions();
                    options.SetDuplicateTypeNamesHandler(new RejectDuplicateTypes());
                    var shapes = ElementTransformUtils.CopyElements(reference, [sourceShape.Id], destination, Transform.Identity, options)
                        .Select(destination.GetElement).OfType<DirectShape>().ToArray();
                    if (shapes.Length != 1)
                        throw new InvalidDataException("Revit did not return a single copied DirectShape.");
                    var copied = shapes[0];
                    copiedId = copied.Id;
                    copied.ApplicationId = "Ac2Revit.ArchicadRvt";
                    copied.ApplicationDataId = source.SourceGuid;
                    SourceMark.Set(copied, source.Mark);
                    Storage.Tag(copied, project, source.SourceGuid, source.ContentHash, source.Raw.GetRawText());
                    if (transaction.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException(string.Join(" | ", report.Items.Select(i => i.Message)));
                }
                var readback = (DirectShape)destination.GetElement(copiedId);
                double deviation = UnitUtils.ConvertFromInternalUnits(BoxDeviation(sourceShape, readback), UnitTypeId.Millimeters);
                if (deviation > 1 || Storage.Read(readback)?.Key != source.SourceGuid)
                    throw new InvalidDataException("The copied shape did not retain its bounds or source identity.");
                if (apply)
                {
                    if (group.Assimilate() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit rejected the reference object transfer.");
                    destination.Save();
                }
                else group.RollBack();
                return new { status = apply ? "applied" : "preview", preview, mark = source.Mark, sourceGuid,
                    referenceId, elementId = apply ? copiedId.Value : (long?)null, boundsDeviationMillimeters = deviation };
            }
            finally
            {
                if (group.GetStatus() == TransactionStatus.Started) group.RollBack();
            }
        }
        finally
        {
            if (openReference == null) reference.Close(false);
        }
    }

    static ElementRecord UniqueObject(Manifest manifest, string guid)
    {
        var element = manifest.Elements.Single(e => e.SourceGuid.Equals(guid, StringComparison.OrdinalIgnoreCase) && e.Kind == "Object");
        if (string.IsNullOrWhiteSpace(element.Mark) ||
            manifest.Elements.Count(e => e.Kind == "Object" && e.Mark == element.Mark) != 1)
            throw new InvalidDataException("A unique Archicad object mark is required to associate the RVT shape.");
        return element;
    }

    static DirectShape GetShape(Document doc, long id, string expectedMark) =>
        doc.GetElement(new ElementId(id)) is DirectShape shape && shape.Name == expectedMark
            ? shape : throw new InvalidDataException("The reference RVT element does not have the expected object mark.");

    static double BoxDeviation(Element expected, Element actual)
    {
        var a = expected.get_BoundingBox(null) ?? throw new InvalidDataException("Reference element has no bounds.");
        var b = actual.get_BoundingBox(null) ?? throw new InvalidDataException("Target element has no bounds.");
        return Math.Max(a.Min.DistanceTo(b.Min), a.Max.DistanceTo(b.Max));
    }

    sealed class RejectDuplicateTypes : IDuplicateTypeNamesHandler
    {
        public DuplicateTypeAction OnDuplicateTypeNamesFound(DuplicateTypeNamesHandlerArgs args) => DuplicateTypeAction.Abort;
    }

    internal static object TransferTerrain(UIApplication ui, string importedPath, string referencePath,
        Manifest manifest, string capturePath, string expectedPreview)
    {
        importedPath = LocalProjectPath(importedPath);
        referencePath = LocalProjectPath(referencePath);
        if (string.Equals(importedPath, referencePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The imported and reference RVT files must be different.");
        var destination = FindOpen(ui, importedPath) ?? throw new InvalidOperationException("Open the target RVT in Revit first.");
        var opened = FindOpen(ui, referencePath);
        var reference = opened ?? ui.Application.OpenDocumentFile(referencePath);
        try
        {
            string project = manifest.Source.ProjectId;
            var known = Storage.Index(destination, project);
            if (known.Count == 0) throw new InvalidDataException("The target does not contain the Archicad project.");
            var meshes = manifest.Elements.Where(e => e.Kind == "Mesh").ToArray();
            var bytes = File.ReadAllBytes(capturePath);
            string hash = Convert.ToHexString(SHA256.HashData(bytes));
            using var snapshot = JsonDocument.Parse(bytes);
            var captured = snapshot.RootElement.GetProperty("response").GetProperty("result")
                .GetProperty("addOnCommandResponse").GetProperty("geometries3D");
            var candidates = new FilteredElementCollector(reference).OfClass(typeof(DirectShape)).Cast<DirectShape>()
                .Where(e => e.Category?.Id.Value == (long)BuiltInCategory.OST_GenericModel).ToLookup(e => e.Name);
            var geometry = new Geometry(destination, manifest.Coordinates.Transform);
            var matched = new HashSet<ElementId>();
            var plan = new List<(ElementRecord Source, DirectShape Shape)>();
            foreach (var source in meshes)
            {
                var pointer = source.Raw.GetProperty("meshGeometryReference");
                const string prefix = "/response/result/addOnCommandResponse/geometries3D/";
                string path = pointer.S("jsonPointer");
                if (pointer.S("format") != "ac2r.raw-json/1" || pointer.S("coordinateSystem") != "ArchicadWorldMetres" ||
                    !hash.Equals(pointer.S("sha256"), StringComparison.OrdinalIgnoreCase) ||
                    !source.SourceGuid.Equals(pointer.S("sourceGuid"), StringComparison.OrdinalIgnoreCase) ||
                    !path.StartsWith(prefix, StringComparison.Ordinal) ||
                    !int.TryParse(path[prefix.Length..], out int i) || i < 0 || i >= captured.GetArrayLength())
                    throw new InvalidDataException("Terrain capture identity or checksum mismatch.");
                var points = captured[i].GetProperty("bodies").EnumerateArray()
                    .SelectMany(b => b.GetProperty("vertices").Read<Point[]>()).Select(geometry.Xyz).ToArray();
                var min = new XYZ(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z));
                var max = new XYZ(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z));
                var shapes = candidates[source.Mark].Where(e => e.get_BoundingBox(null) is BoundingBoxXYZ box &&
                    box.Min.DistanceTo(min) <= Geometry.Feet(0.002) && box.Max.DistanceTo(max) <= Geometry.Feet(0.002)).ToArray();
                if (shapes.Length != 1 || !matched.Add(shapes[0].Id))
                    throw new InvalidDataException("A unique matching reference mesh was not found for " + source.SourceGuid);
                if (!known.ContainsKey(source.SourceGuid)) plan.Add((source, shapes[0]));
            }
            if (plan.Count == 0) return new { status = "noMissingTerrain" };
            var copiedIfcGuids = new FilteredElementCollector(destination).OfClass(typeof(DirectShape))
                .Select(e => e.get_Parameter(BuiltInParameter.IFC_GUID)?.AsString())
                .Where(value => !string.IsNullOrEmpty(value)).ToHashSet(StringComparer.Ordinal);
            foreach (var (_, shape) in plan)
                if (copiedIfcGuids.Contains(shape.get_Parameter(BuiltInParameter.IFC_GUID)?.AsString()))
                    throw new InvalidDataException("A reference terrain shape already exists under another identity.");
            string preview = Json.Hash(new { importedPath, referencePath, project, hash, items = plan.Select(p =>
                new { p.Source.SourceGuid, p.Source.ContentHash, p.Shape.UniqueId, p.Shape.VersionGuid }).ToArray() });
            bool apply = expectedPreview.Length > 0;
            if (apply && preview != expectedPreview)
                throw new InvalidDataException("The terrain plan changed after preview.");
            var report = new Report { ProjectId = project, Mode = "archicadRvtTerrain" };
            var results = new List<object>();
            using var group = new TransactionGroup(destination, "Restore evaluated Archicad terrain");
            group.Start();
            try
            {
                var checks = new List<(ElementRecord Source, DirectShape Shape, ElementId Copied)>();
                using (var transaction = new Transaction(destination, "Copy evaluated terrain"))
                {
                    transaction.Start();
                    NativeGeometry.Configure(transaction, report, project, "ArchicadRvtTerrain");
                    using var options = new CopyPasteOptions();
                    options.SetDuplicateTypeNamesHandler(new CheckReusedTypesAfterCopy());
                    var copies = ElementTransformUtils.CopyElements(reference, plan.Select(p => p.Shape.Id).ToList(),
                            destination, Transform.Identity, options)
                        .Select(destination.GetElement).OfType<DirectShape>().ToArray();
                    if (copies.Length != plan.Count) throw new InvalidDataException("Revit returned an unexpected number of terrain shapes.");
                    var used = new HashSet<ElementId>();
                    foreach (var (source, shape) in plan)
                    {
                        var copied = copies.Single(e => BoxDeviation(shape, e) <= Geometry.Feet(0.001));
                        if (!used.Add(copied.Id)) throw new InvalidDataException("A copied terrain shape matched more than once.");
                        copied.ApplicationId = "Ac2Revit.ArchicadRvt";
                        copied.ApplicationDataId = source.SourceGuid;
                        SourceMark.Set(copied, source.Mark);
                        Storage.Tag(copied, project, source.SourceGuid, source.ContentHash, source.Raw.GetRawText());
                        checks.Add((source, shape, copied.Id));
                    }
                    if (transaction.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException(string.Join(" | ", report.Items.Select(i => i.Message)));
                }
                foreach (var (source, shape, copiedId) in checks)
                {
                    var copied = destination.GetElement(copiedId);
                    double deviation = UnitUtils.ConvertFromInternalUnits(BoxDeviation(shape, copied), UnitTypeId.Millimeters);
                    var materials = MaterialColors(shape);
                    if (deviation > 1 || Storage.Read(copied)?.Key != source.SourceGuid ||
                        materials.Length == 0 || !materials.SequenceEqual(MaterialColors(copied)) ||
                        !SurfaceTriangles(shape).SequenceEqual(SurfaceTriangles(copied)))
                        throw new InvalidDataException("Copied terrain did not retain bounds, surface triangles, and materials.");
                    results.Add(new { source.SourceGuid, referenceId = shape.Id.Value, elementId = apply ? copiedId.Value : (long?)null,
                        boundsDeviationMillimeters = deviation, materials });
                }
                if (apply)
                {
                    if (group.Assimilate() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit rejected the terrain transfer.");
                    destination.Save();
                }
                else group.RollBack();
                return new { status = apply ? "applied" : "preview", preview, elements = results };
            }
            finally
            {
                if (group.GetStatus() == TransactionStatus.Started) group.RollBack();
            }
        }
        finally
        {
            if (opened == null) reference.Close(false);
        }
    }

    static string[] MaterialColors(Element element) => element.GetMaterialIds(false)
        .Select(id => element.Document.GetElement(id)).OfType<Material>()
        .Select(MaterialColor)
        .Order(StringComparer.Ordinal).ToArray();

    static string MaterialColor(Material m) =>
        $"{m.Name}: {m.Color.Red:X2}{m.Color.Green:X2}{m.Color.Blue:X2} ({m.Transparency}%)";

    sealed class CheckReusedTypesAfterCopy : IDuplicateTypeNamesHandler
    {
        public DuplicateTypeAction OnDuplicateTypeNamesFound(DuplicateTypeNamesHandlerArgs args) => DuplicateTypeAction.UseDestinationTypes;
    }

    static string[] SurfaceTriangles(Element element)
    {
        var signatures = new List<string>();
        var names = new Dictionary<ElementId, string>();
        double quantum = Geometry.Feet(0.0001);
        using var options = new Options { DetailLevel = ViewDetailLevel.Fine };
        void Add(Mesh mesh, ElementId materialId)
        {
            if (!names.TryGetValue(materialId, out var material))
            {
                material = element.Document.GetElement(materialId) is Material m ? MaterialColor(m) : "";
                names[materialId] = material;
            }
            for (int i = 0; i < mesh.NumTriangles; i++)
            {
                var triangle = mesh.get_Triangle(i);
                var points = Enumerable.Range(0, 3).Select(k =>
                {
                    var p = triangle.get_Vertex(k);
                    return System.FormattableString.Invariant($"{Math.Round(p.X / quantum)},{Math.Round(p.Y / quantum)},{Math.Round(p.Z / quantum)}");
                });
                signatures.Add(material + "|" + string.Join("|", points.Order(StringComparer.Ordinal)));
            }
        }
        void Read(GeometryElement geometry)
        {
            foreach (var item in geometry)
                if (item is GeometryInstance instance) Read(instance.GetInstanceGeometry());
                else if (item is Solid solid)
                    foreach (Face face in solid.Faces) Add(face.Triangulate(), face.MaterialElementId);
                else if (item is Mesh mesh) Add(mesh, mesh.MaterialElementId);
        }
        Read(element.get_Geometry(options) ?? throw new InvalidDataException("Terrain has no readable geometry."));
        if (signatures.Count == 0) throw new InvalidDataException("Terrain geometry has no triangles.");
        return signatures.Order(StringComparer.Ordinal).ToArray();
    }

    internal static object RepairWalls(UIApplication ui, string importedPath, string probePath, string reportPath,
        IReadOnlyCollection<long> wallIds, string expectedPreview, Action<int, int>? progress)
    {
        importedPath = LocalProjectPath(importedPath);
        var target = FindOpen(ui, importedPath) ?? throw new InvalidOperationException("Open the target RVT in Revit first.");
        if (wallIds.Count == 0 || wallIds.Any(id => target.GetElement(new ElementId(id)) is not Wall))
            throw new InvalidDataException("The job requires explicit native wall IDs.");
        using var probes = JsonDocument.Parse(File.ReadAllBytes(probePath));
        string referencePath = LocalProjectPath(probes.RootElement.S("referenceRvtPath"));
        if (string.Equals(importedPath, referencePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The wall reference and target RVTs must be different.");
        var warningsBefore = WallJunctionRepair.WarningKeys(target);
        using var group = new TransactionGroup(target, "Repair measured Archicad wall junctions");
        group.Start();
        try
        {
            var repair = WallJunctionRepair.Run(target, probePath, reportPath, progress, selectedWallIds: wallIds.ToHashSet());
            using var completed = JsonDocument.Parse(File.ReadAllBytes(reportPath));
            var result = completed.RootElement;
            var accepted = result.GetProperty("acceptedWallEdits").GetInt32();
            bool regressed = result.GetProperty("walls").EnumerateArray().Any(w => w.S("status") == "regressed");
            var newWarnings = WallJunctionRepair.WarningKeys(target).Except(warningsBefore).Order().ToArray();
            if (newWarnings.Length > 0)
                return new { status = "rejectedNewWarnings", repair, reportPath, newWarnings };
            if (accepted == 0 || regressed)
                return new { status = regressed ? "rejectedRegression" : "noVerifiedEdits", repair, reportPath };
            string preview = Json.Hash(new { importedPath, referencePath, walls = wallIds.Order().ToArray(),
                repaired = result.GetProperty("walls"), referenceHash = probes.RootElement.S("referenceRvtHash") });
            bool apply = expectedPreview.Length > 0;
            if (apply)
            {
                if (preview != expectedPreview) throw new InvalidDataException("The rechecked wall repair differs from its preview.");
                if (group.Assimilate() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit rejected the wall repair.");
                target.Save();
            }
            else group.RollBack();
            return new { status = apply ? "applied" : "preview", preview, repair, reportPath };
        }
        finally
        {
            if (group.GetStatus() == TransactionStatus.Started) group.RollBack();
        }
    }

    sealed record Snapshot(string Path, object Walls, object[] Elements);

    static Snapshot ReadProject(UIApplication ui, string path, string wallOutput)
    {
        var alreadyOpen = FindOpen(ui, path);
        var doc = alreadyOpen ?? ui.Application.OpenDocumentFile(path);
        try
        {
            var walls = GeometryAudit.Write(doc, wallOutput, meshKeys: null);
            var filter = new ElementMulticategoryFilter(Categories);
            var elements = new FilteredElementCollector(doc).WherePasses(filter).WhereElementIsNotElementType()
                .Where(e => !e.ViewSpecific).ToList();
            var materialCache = new Dictionary<ElementId, object>();
            return new(doc.PathName, walls, elements.Select(e => ReadElement(doc, e, materialCache)).ToArray());
        }
        finally
        {
            if (alreadyOpen == null) doc.Close(false);
        }
    }

    static object ReadElement(Document doc, Element element, Dictionary<ElementId, object> materialCache)
    {
        var tag = Storage.Read(element);
        var box = element.get_BoundingBox(null);
        var materials = new List<object>();
        string? materialError = null;
        try
        {
            foreach (bool paint in new[] { false, true })
            foreach (var id in element.GetMaterialIds(paint))
            {
                if (!materialCache.TryGetValue(id, out var info))
                {
                    if (doc.GetElement(id) is not Material m) continue;
                    var color = m.Color;
                    info = new { m.Name, rgb = color.IsValid ? new[] { (int)color.Red, color.Green, color.Blue } : null, m.Transparency };
                    materialCache[id] = info;
                }
                materials.Add(new { paint, material = info });
            }
        }
        catch (Autodesk.Revit.Exceptions.ApplicationException error)
        {
            materialError = error.Message;
        }
        double[]? Meters(XYZ? p) => p == null ? null :
            new[] { p.X, p.Y, p.Z }.Select(v => UnitUtils.ConvertFromInternalUnits(v, UnitTypeId.Meters)).ToArray();
        return new
        {
            id = element.Id.Value, element.Name, elementClass = element.GetType().Name, category = element.Category?.Name,
            mark = element.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString(),
            ifcGuid = element.get_Parameter(BuiltInParameter.IFC_GUID)?.AsString(),
            sourceGuid = tag?.Key, project = tag?.Project,
            minMeters = Meters(box?.Min), maxMeters = Meters(box?.Max), materials, materialError
        };
    }
}
