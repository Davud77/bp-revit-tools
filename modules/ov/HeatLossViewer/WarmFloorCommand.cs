using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using TaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace HeatLossViewer;

public sealed class WarmFloorAvailable : IExternalCommandAvailability
{
    public bool IsCommandAvailable(UIApplication app, CategorySet selectedCategories) =>
        app.ActiveUIDocument is { Document.IsFamilyDocument: false, Document.IsReadOnly: false,
            ActiveView: ViewPlan { ViewType: ViewType.FloorPlan or ViewType.EngineeringPlan, GenLevel: not null } };
}

[Transaction(TransactionMode.Manual)]
public sealed class WarmFloorCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        var app = data.Application;
        if (!new WarmFloorAvailable().IsCommandAvailable(app, new CategorySet())) return Result.Cancelled;
        var ui = app.ActiveUIDocument;
        var doc = ui.Document;
        var plan = (ViewPlan)ui.ActiveView;
        var level = plan.GenLevel;

        try
        {
            var types = new FilteredElementCollector(doc).OfClass(typeof(PipeType)).Cast<PipeType>()
                .Select(type => new WarmFloorPipeType(type, Diameters(doc, type))).Where(item => item.Diameters.Count > 0)
                .OrderBy(item => item.Type.Name).ToArray();
            var systems = new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<PipingSystemType>()
                .Where(type => type.SystemClassification is MEPSystemClassification.SupplyHydronic or MEPSystemClassification.ReturnHydronic)
                .OrderBy(type => type.Name).ToArray();
            if (types.Length == 0 || systems.Length == 0)
                throw new InvalidOperationException("В проекте нужны тип трубы с отводами и тип трубопроводной системы отопления.");

            UV OnPlan(XYZ point) => new(point.DotProduct(plan.RightDirection), point.DotProduct(plan.UpDirection));
            XYZ Model(UV point, double z) => plan.RightDirection * point.U + plan.UpDirection * point.V + XYZ.BasisZ * z;
            var area = new TaskDialog("Тёплый пол") { MainInstruction = "Выберите область контура", CommonButtons = TaskDialogCommonButtons.Cancel };
            area.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Помещение на плане");
            area.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Прямоугольная зона");
            var choice = area.Show();
            WarmFloorArea geometry;
            if (choice == TaskDialogResult.CommandLink1)
            {
                var reference = ui.Selection.PickObject(ObjectType.Element, new RoomFilter(), "Укажите размещённое помещение на плане.");
                var room = (Room)doc.GetElement(reference);
                if (room.LevelId != level.Id) throw new InvalidOperationException("Откройте план уровня выбранного помещения.");
                var loops = room.GetBoundarySegments(new SpatialElementBoundaryOptions()) ??
                    throw new InvalidOperationException("Не удалось прочитать границы помещения.");
                geometry = WarmFloorArea.FromRoom(loops.Select(loop => loop.Select(segment => segment.GetCurve()).ToArray()).ToArray(), OnPlan, Model);
            }
            else if (choice == TaskDialogResult.CommandLink2)
            {
                var box = ui.Selection.PickBox(PickBoxStyle.Enclosing, "Укажите два противоположных угла прямоугольной зоны.");
                geometry = WarmFloorArea.FromBox(OnPlan(box.Min), OnPlan(box.Max));
            }
            else return Result.Cancelled;

            var request = WarmFloorWindow.Show(app.MainWindowHandle, geometry, level.Name, types, systems,
                Math.Max(doc.Application.ShortCurveTolerance, Inches(0.1)));
            if (request == null) return Result.Cancelled;
            var points = request.Route.Select(point => Model(point, level.ProjectElevation + request.Elevation)).ToArray();
            var placed = Install(doc, level, request, points);
            ui.Selection.SetElementIds(placed.Ids);
            TaskDialog.Show("Тёплый пол",
                $"Создано труб: {placed.Pipes}, отводов: {placed.Elbows}. Прямые участки: {Meters(placed.PipeLength):0.00} м.\n"
                + $"Длина осевой раскладки до установки отводов: {Meters(request.Length):0.00} м. Два конца свободны для подключения.");
            return Result.Succeeded;
        }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
        catch (Exception error)
        {
            message = error.GetBaseException().Message;
            return Result.Failed;
        }
    }

    static IReadOnlyList<double> Diameters(Document doc, PipeType type)
    {
        var preferences = type.RoutingPreferenceManager;
        const RoutingPreferenceRuleGroupType segments = RoutingPreferenceRuleGroupType.Segments;
        return Enumerable.Range(0, preferences.GetNumberOfRules(segments))
            .Select(index => doc.GetElement(preferences.GetRule(segments, index).MEPPartId)).OfType<PipeSegment>()
            .SelectMany(segment => segment.GetSizes()).Where(size => size.UsedInSizeLists)
            .Select(size => size.NominalDiameter).Distinct().Order().Where(diameter =>
            {
                using var conditions = new RoutingConditions(RoutingPreferenceErrorLevel.None);
                conditions.AppendCondition(new RoutingCondition(diameter));
                return preferences.GetMEPPartId(segments, conditions) != ElementId.InvalidElementId &&
                    preferences.GetMEPPartId(RoutingPreferenceRuleGroupType.Elbows, conditions) != ElementId.InvalidElementId;
            }).ToArray();
    }

    static (ElementId[] Ids, int Pipes, int Elbows, double PipeLength) Install(
        Document doc, Level level, WarmFloorRequest request, XYZ[] points)
    {
        using var group = new TransactionGroup(doc, "BotPlus — контур тёплого пола");
        if (group.Start() != TransactionStatus.Started) throw new InvalidOperationException("Не удалось начать создание контура.");
        using var transaction = new Transaction(doc, "Трубы и отводы");
        if (transaction.Start() != TransactionStatus.Started) throw new InvalidOperationException("Не удалось начать создание труб.");
        transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions().SetClearAfterRollback(true).SetForcedModalHandling(true));
        var pipes = new ElementId[points.Length - 1];
        var elbows = new ElementId[pipes.Length - 1];
        for (int i = 0; i < pipes.Length; i++)
        {
            var pipe = Pipe.Create(doc, request.System.Id, request.Type.Id, level.Id, points[i], points[i + 1]);
            var diameter = pipe.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
            if (Math.Abs(diameter.AsDouble() - request.Diameter) > 1e-6 && !diameter.Set(request.Diameter))
                throw new InvalidOperationException("Revit не принял выбранный диаметр трубы.");
            pipes[i] = pipe.Id;
        }
        doc.Regenerate();
        for (int i = 0; i < elbows.Length; i++)
        {
            var first = Ends(doc, pipes[i]).MinBy(port => port.Origin.DistanceTo(points[i + 1]))!;
            var second = Ends(doc, pipes[i + 1]).MinBy(port => port.Origin.DistanceTo(points[i + 1]))!;
            elbows[i] = doc.Create.NewElbowFitting(first, second).Id;
            doc.Regenerate();
        }
        if (transaction.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit отменил создание контура.");

        double length = 0;
        int free = 0;
        for (int i = 0; i < pipes.Length; i++)
        {
            var pipe = (Pipe)doc.GetElement(pipes[i]);
            var ends = Ends(doc, pipes[i]);
            var expectedPeers = new[] { i > 0 ? elbows[i - 1] : null, i < elbows.Length ? elbows[i] : null };
            var actualPeers = ends.SelectMany(port => port.AllRefs.Cast<Connector>()
                .Where(peer => peer.ConnectorType == ConnectorType.End && port.IsConnectedTo(peer)).Select(peer => peer.Owner.Id)).ToHashSet();
            if (ends.Length != 2 || !actualPeers.SetEquals(expectedPeers.OfType<ElementId>()) || Math.Abs(pipe.Diameter - request.Diameter) > 1e-6)
                throw new InvalidOperationException("После создания изменились соединения или диаметр контура.");
            free += ends.Count(port => !port.IsConnected);
            length += ((LocationCurve)pipe.Location).Curve.Length;
        }
        if (free != 2 || !double.IsFinite(length) || length <= 0 || length > request.Length + 1e-6)
            throw new InvalidOperationException("После создания не подтверждены два свободных конца или длина контура.");
        if (group.Assimilate() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit отменил создание контура.");
        return ([.. pipes, .. elbows], pipes.Length, elbows.Length, length);
    }

    static Connector[] Ends(Document doc, ElementId id) =>
        ((Pipe)doc.GetElement(id)).ConnectorManager.Connectors.Cast<Connector>().Where(port => port.ConnectorType == ConnectorType.End).ToArray();

    internal static double Mm(double value) => UnitUtils.ConvertToInternalUnits(value, UnitTypeId.Millimeters);
    internal static double ToMm(double value) => UnitUtils.ConvertFromInternalUnits(value, UnitTypeId.Millimeters);
    internal static double Meters(double value) => UnitUtils.ConvertFromInternalUnits(value, UnitTypeId.Meters);
    static double Inches(double value) => UnitUtils.ConvertToInternalUnits(value, UnitTypeId.Inches);

    sealed class RoomFilter : ISelectionFilter
    {
        public bool AllowElement(Element element) => element is Room { Area: > 0 };
        public bool AllowReference(Reference reference, XYZ position) => false;
    }
}
