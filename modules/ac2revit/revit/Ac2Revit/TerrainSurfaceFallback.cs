using Autodesk.Revit.DB;

namespace Ac2Revit;

/// <summary>Retains the verified top surface of a Mesh whose native or IFC representation could not be created.</summary>
internal static class TerrainSurfaceFallback
{
    public static Report Run(Document doc, Manifest manifest, ImportConfig config)
    {
        string project = manifest.Source.ProjectId;
        var report = new Report { ProjectId = project, Mode = "terrainSurfaceFallback" };
        var index = Storage.Index(doc, project);
        var geometry = new Geometry(doc, manifest.Coordinates.Transform);
        var missing = manifest.Elements.Where(e => e.Kind == "Mesh" && e.Status == "ready" && !index.ContainsKey(e.SourceGuid));
        foreach (var source in missing)
        {
            using var transaction = new Transaction(doc, "Сохранение поверхности рельефа Archicad");
            try
            {
                transaction.Start();
                NativeGeometry.Configure(transaction, report, source.SourceGuid, "MeshSurface");
                var objects = new List<GeometryObject>();
                double deviation = 0;
                foreach (var part in source.Payload.GetProperty("parts").EnumerateArray())
                {
                    var surface = SurfaceMaterials.Find(manifest, part.S("surfaceGuid"))
                        ?? throw new InvalidDataException("Исходное покрытие поверхности рельефа отсутствует.");
                    var material = SurfaceMaterials.GetOrCreate(doc, surface);
                    var points = part.GetProperty("vertices").Read<List<Point>>().Select(geometry.Xyz).ToList();
                    var faces = part.GetProperty("faces").Read<List<List<int>>>();
                    var checkedMesh = ReferenceFallback.BuildCheckedMesh(points, faces, (_, _) => material);
                    objects.AddRange(checkedMesh.Objects);
                    deviation = Math.Max(deviation, checkedMesh.VertexDeviation);
                }
                if (objects.Count == 0) throw new InvalidDataException("Исходная поверхность рельефа пуста.");
                var shape = DirectShape.CreateElement(doc, new ElementId(BuiltInCategory.OST_GenericModel));
                shape.ApplicationId = "Ac2Revit.TerrainSurface";
                shape.ApplicationDataId = source.SourceGuid;
                shape.Name = SourceLabel.Format(source.Mark) + " — поверхность рельефа";
                shape.SetShape(objects);
                SourceMark.Set(shape, source.Mark);
                shape.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(
                    "НЕПОЛНОЦЕННЫЙ РЕЛЬЕФ: сохранена верхняя поверхность Archicad. Нативное топотело и объём грунта отсутствуют.");
                Storage.Tag(shape, project, source.SourceGuid,
                    Importer.ElementHash(source, manifest.Coordinates.Transform, config), source.Raw.GetRawText());
                if (transaction.Commit() != TransactionStatus.Committed) throw new InvalidDataException("Revit отменил создание поверхности рельефа.");
                var mm = UnitUtils.ConvertFromInternalUnits(deviation, UnitTypeId.Millimeters);
                report.Add(source.SourceGuid, "MeshSurface", "retained",
                    $"Верхняя поверхность Archicad сохранена как DirectShape. Треугольники проверены, наибольшее отклонение вершины {mm:G5} мм.", shape.UniqueId);
            }
            catch (Exception error)
            {
                if (transaction.GetStatus() == TransactionStatus.Started) transaction.RollBack();
                report.Add(source.SourceGuid, "MeshSurface", "blocked", error.Message);
            }
        }
        return report;
    }
}
