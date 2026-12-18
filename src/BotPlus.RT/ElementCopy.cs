using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;

namespace BotPlus.RT;

internal static class ElementCopy
{
    const double PositionTolerance = 1.0 / 304.8; // 1 mm in internal units.
    internal sealed record Outcome(int Requested, int Created, bool DuplicateTypes);

    internal static IEnumerable<Element> Collect(Document doc) =>
        new FilteredElementCollector(doc).WhereElementIsNotElementType().Where(CanOffer);

    internal static bool CanOffer(Element? element) => element is { ViewSpecific: false, Category: { } category } &&
        (element is Level or Grid or MultiSegmentGrid or Room { Location: LocationPoint } ||
         category.Id.Value == (long)BuiltInCategory.OST_RoomSeparationLines ||
         category.CategoryType == CategoryType.Model && element is (HostObject or MEPCurve or FamilyInstance { SuperComponent: null }));

    internal static Outcome Transfer(CopySource source, Document target, ICollection<ElementId> ids)
    {
        if (source.Document.Equals(target) || target.IsReadOnly || target.IsLinked)
            throw new InvalidOperationException("Выберите другой проект назначения с правом записи.");
        var selected = ids.Select(source.Document.GetElement).ToArray();
        if (selected.Length == 0 || selected.Any(element => !CanOffer(element)))
            throw new InvalidOperationException("Выберите доступные элементы исходного проекта.");

        var transform = source.Link?.GetTotalTransform() ?? Transform.Identity;
        var modelIds = selected.Where(element => element is not Room).Select(element => element.Id).ToArray();
        var duplicates = new DuplicateTypes();
        using var options = new CopyPasteOptions();
        options.SetDuplicateTypeNamesHandler(duplicates);
        using var transaction = new Transaction(target, "BotPlus — копирование элементов");
        if (transaction.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Не удалось начать копирование в проект назначения.");
        transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions().SetClearAfterRollback(true).SetForcedModalHandling(true));

        var created = new HashSet<ElementId>();
        if (modelIds.Length > 0)
            created.UnionWith(ElementTransformUtils.CopyElements(source.Document, modelIds, target, transform, options));
        if (selected.OfType<Room>().ToArray() is { Length: > 0 } rooms)
        {
            target.Regenerate();
            CopyRooms(source, target, transform, rooms, options, created);
        }

        if (created.Count == 0 || transaction.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit отклонил копирование выбранных элементов.");
        return new Outcome(ids.Count, created.Count, duplicates.Used);
    }

    static void CopyRooms(CopySource source, Document target, Transform transform, Room[] rooms,
        CopyPasteOptions options, HashSet<ElementId> created)
    {
        if (!transform.BasisZ.IsAlmostEqualTo(XYZ.BasisZ))
            throw new InvalidOperationException("Для переноса помещений уровни связи должны быть горизонтальными.");
        var sourcePlans = FloorPlans(source.Document);
        var targetPlans = FloorPlans(target);
        var temporaryPlans = new Dictionary<(ElementId Level, ElementId Phase), ViewPlan>();
        var targetLevels = new FilteredElementCollector(target).OfClass(typeof(Level)).Cast<Level>().ToArray();
        var phaseMap = source.Link == null ? null : ((RevitLinkType)target.GetElement(source.Link.GetTypeId())).GetPhaseMap();
        foreach (var group in rooms.GroupBy(room => (Level: room.LevelId, Phase: RoomPhase(room))))
        {
            var representative = group.First();
            var label = $"Помещение «{representative.Number} {representative.Name}»";
            var sourceLevel = (Level)source.Document.GetElement(group.Key.Level);
            var phaseName = source.Document.GetElement(group.Key.Phase)?.Name;
            var phases = target.Phases.Cast<Phase>().Where(phase => phaseMap == null
                ? phase.Name == phaseName : phaseMap.TryGetValue(phase.Id, out var linkedPhase) && linkedPhase == group.Key.Phase).ToArray();
            var matchingPhase = phases.FirstOrDefault(phase => phase.Name == phaseName) ??
                (phases.Length == 1 ? phases[0] : null);
            var elevation = transform.OfPoint(new XYZ(0, 0, sourceLevel.ProjectElevation)).Z;
            var levels = targetLevels.Where(level => Math.Abs(level.ProjectElevation - elevation) <= PositionTolerance).ToArray();
            var matchingLevel = levels.FirstOrDefault(level => level.Name == sourceLevel.Name) ??
                (levels.Length == 1 ? levels[0] : null);
            var fromPlan = sourcePlans.FirstOrDefault(plan => plan.GenLevel.Id == sourceLevel.Id && ViewPhase(plan) == group.Key.Phase);
            if (fromPlan == null || matchingLevel == null || matchingPhase == null)
                throw new InvalidOperationException($"{label}. Нужен исходный план этажа и соответствующие уровень и стадия в проекте назначения.");
            var toPlan = targetPlans.FirstOrDefault(plan => plan.GenLevel.Id == matchingLevel.Id && ViewPhase(plan) == matchingPhase.Id);
            if (toPlan == null)
            {
                var key = (matchingLevel.Id, matchingPhase.Id);
                if (!temporaryPlans.TryGetValue(key, out toPlan))
                {
                    var type = new FilteredElementCollector(target).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                        .FirstOrDefault(item => item.ViewFamily == ViewFamily.FloorPlan)
                        ?? throw new InvalidOperationException("В проекте назначения нет типа плана этажа.");
                    toPlan = ViewPlan.Create(target, type.Id, matchingLevel.Id);
                    if (toPlan.ViewTemplateId != ElementId.InvalidElementId) toPlan.ViewTemplateId = ElementId.InvalidElementId;
                    var phase = toPlan.get_Parameter(BuiltInParameter.VIEW_PHASE);
                    if (phase.AsElementId() != matchingPhase.Id && !phase.Set(matchingPhase.Id))
                        throw new InvalidOperationException("Не удалось установить стадию временного плана.");
                    target.Regenerate();
                    temporaryPlans.Add(key, toPlan);
                }
            }

            var viewTransform = ElementTransformUtils.GetTransformFromViewToView(fromPlan, toPlan);
            var adjustment = transform.Multiply(viewTransform.Inverse);
            adjustment.Origin = new XYZ(adjustment.Origin.X, adjustment.Origin.Y, 0);
            var newIds = ElementTransformUtils.CopyElements(fromPlan, group.Select(room => room.Id).ToArray(), toPlan, adjustment, options);
            target.Regenerate();
            var newRooms = newIds.Select(target.GetElement).OfType<Room>().ToList();
            foreach (var original in group)
            {
                var expected = transform.OfPoint(((LocationPoint)original.Location).Point);
                var match = newRooms.FindIndex(room => room.LevelId == matchingLevel.Id && RoomPhase(room) == matchingPhase.Id &&
                    room.Location is LocationPoint location &&
                    new UV(location.Point.X - expected.X, location.Point.Y - expected.Y).GetLength() <= PositionTolerance);
                if (match < 0)
                    throw new InvalidOperationException($"Revit не сохранил положение, уровень или стадию помещения «{original.Number}».");
                newRooms.RemoveAt(match);
            }
            if (newRooms.Count > 0)
                throw new InvalidOperationException("Revit создал дополнительные помещения. Копирование отменено.");
            created.UnionWith(newIds);
        }
        if (temporaryPlans.Count > 0)
        {
            var removed = target.Delete(temporaryPlans.Values.Select(plan => plan.Id).ToArray());
            if (removed.Any(created.Contains))
                throw new InvalidOperationException("Копия помещения зависит от временного плана. Перенос отменён.");
        }
    }

    static ElementId RoomPhase(Room room) => room.get_Parameter(BuiltInParameter.ROOM_PHASE).AsElementId();
    static ElementId ViewPhase(ViewPlan plan) => plan.get_Parameter(BuiltInParameter.VIEW_PHASE).AsElementId();

    static ViewPlan[] FloorPlans(Document doc) =>
        new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
            .Where(view => !view.IsTemplate && view.ViewType == ViewType.FloorPlan && view.GenLevel != null).ToArray();

    sealed class DuplicateTypes : IDuplicateTypeNamesHandler
    {
        public bool Used { get; private set; }

        public DuplicateTypeAction OnDuplicateTypeNamesFound(DuplicateTypeNamesHandlerArgs args)
        {
            Used = true;
            return DuplicateTypeAction.UseDestinationTypes;
        }
    }
}
