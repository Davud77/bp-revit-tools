using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;

namespace Ac2Revit;

internal static class RoomTagStage
{
    public static Report Run(Document doc, Manifest manifest)
    {
        string project = manifest.Source.ProjectId;
        var report = new Report { ProjectId = project, Mode = "roomTags" };
        var index = Storage.Index(doc, project);
        var rooms = manifest.Elements.Where(e => e.Kind == "Zone")
            .Select(e => (Source: e, Room: index.GetValueOrDefault(e.SourceGuid) as Room))
            .Where(e => e.Room is { Area: > 0, Location: LocationPoint }).ToList();
        if (rooms.Count == 0) return report;
        var types = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_RoomTags)
            .WhereElementIsElementType().OfType<RoomTagType>().ToList();
        var defaultId = doc.GetDefaultFamilyTypeId(new ElementId(BuiltInCategory.OST_RoomTags));
        var tagType = types.FirstOrDefault(t => t.FamilyName == "ADSK_Марка_Помещение_Сводная" && t.Name == "Номер Имя Площадь Объём")
            ?? types.FirstOrDefault(t => t.Id == defaultId) ?? (types.Count == 1 ? types[0] : null);
        if (tagType == null)
        {
            report.Add("room-tags", "RoomTag", "blocked", "В проекте нет однозначного типа марки помещения.");
            return report;
        }
        var plans = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
            .Where(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan && v.Name.StartsWith("AC Plan ", StringComparison.Ordinal))
            .ToLookup(v => v.GenLevel?.Id);
        var existingTags = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_RoomTags)
            .WhereElementIsNotElementType().OfType<RoomTag>().Where(t => !t.IsTaggingLink && t.Room != null)
            .Select(t => (t.OwnerViewId, t.Room!.Id)).ToHashSet();
        foreach (var level in rooms.GroupBy(e => e.Room!.LevelId))
        {
            var candidates = plans[level.Key].ToArray();
            if (candidates.Length != 1)
            {
                foreach (var item in level) report.Add(item.Source.SourceGuid, "RoomTag", "blocked", "Нет единственного импортного плана уровня.");
                continue;
            }
            var plan = candidates[0];
            var untagged = level.Where(item => !existingTags.Contains((plan.Id, item.Room!.Id))).ToArray();
            if (untagged.Length == 0) continue;
            using var tx = new Transaction(doc, "Марки импортированных помещений");
            try
            {
                tx.Start();
                NativeGeometry.Configure(tx, report, plan.UniqueId, "RoomTag");
                var created = new List<(string Key, Room Room, RoomTag Tag)>();
                foreach (var item in untagged)
                {
                    var room = item.Room!;
                    var point = ((LocationPoint)room.Location).Point;
                    var tag = doc.Create.NewRoomTag(new LinkElementId(room.Id), new UV(point.X, point.Y), plan.Id)
                        ?? throw new InvalidOperationException("Revit не создал марку помещения.");
                    tag.RoomTagType = tagType;
                    tag.HasLeader = false;
                    created.Add((item.Source.SourceGuid, room, tag));
                }
                doc.Regenerate();
                if (created.Any(item => item.Tag.OwnerViewId != plan.Id || item.Tag.Room?.Id != item.Room.Id))
                    throw new InvalidOperationException("Revit не подтвердил вид или помещение для марки.");
                if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit отклонил марки плана.");
                foreach (var item in created)
                    report.Add(item.Key, "RoomTag", "created", tagType.FamilyName + " — " + tagType.Name, item.Tag.UniqueId);
            }
            catch (Exception error)
            {
                if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack();
                foreach (var item in untagged) report.Add(item.Source.SourceGuid, "RoomTag", "blocked", error.Message);
            }
        }
        return report;
    }
}
