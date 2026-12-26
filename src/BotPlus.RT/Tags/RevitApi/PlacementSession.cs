using Autodesk.Revit.DB;
using BotPlus.RT.Tags.Core.Models;
using BotPlus.RT.Tags.Core.Services;

namespace BotPlus.RT.Tags.RevitApi;

// The window owns this session. No search by family or host is used to claim existing tags.
internal sealed class PlacementSession
{
    internal sealed record OwnedTag(string RuleId, string UniqueId, Guid Version, string? Geometry);

    // VersionGuid alone can miss edits made between saves in the same Revit session.
    private static string? ReadGeometry(IndependentTag tag)
    {
        static string Point(XYZ p) => FormattableString.Invariant($"{p.X:R},{p.Y:R},{p.Z:R}");
        try
        {
            var parts = new List<string>
            {
                tag.GetTypeId().Value.ToString(), Point(tag.TagHeadPosition), tag.TagOrientation.ToString(),
                tag.RotationAngle.ToString("R", System.Globalization.CultureInfo.InvariantCulture), tag.HasLeader.ToString()
            };
            foreach (var reference in tag.GetTaggedReferences())
            {
                parts.Add($"{reference.ElementId.Value}/{reference.LinkedElementId.Value}");
                if (!tag.HasLeader || !tag.IsLeaderVisible(reference)) continue;
                parts.Add(tag.LeaderEndCondition.ToString());
                if (tag.HasLeaderElbow(reference)) parts.Add("E" + Point(tag.GetLeaderElbow(reference)));
                if (tag.LeaderEndCondition == LeaderEndCondition.Free) parts.Add("F" + Point(tag.GetLeaderEnd(reference)));
            }
            return string.Join("|", parts);
        }
        catch (Autodesk.Revit.Exceptions.ApplicationException)
        {
            // Preserve a tag whose geometry cannot be verified.
            return null;
        }
    }

    internal sealed record Plan(PlacementSnapshot Settings, HashSet<string> Changed, List<OwnedTag> Previous)
    {
        internal void RemoveChanged(Document doc, View view)
        {
            var ids = new HashSet<ElementId>();
            foreach (var saved in Previous.Where(t => Changed.Contains(t.RuleId)))
            {
                if (doc.GetElement(saved.UniqueId) is not IndependentTag tag) continue;
                if (tag.OwnerViewId != view.Id || tag.VersionGuid != saved.Version || tag.Pinned ||
                    tag.GroupId != ElementId.InvalidElementId || saved.Geometry == null || ReadGeometry(tag) != saved.Geometry)
                    throw new InvalidOperationException($"Марка {tag.Id.Value} изменена, закреплена или недоступна для проверки. Обновление вида отменено.");
                ids.Add(tag.Id);
            }
            if (ids.Count == 0) return;
            var removed = doc.Delete(ids.ToList());
            if (!ids.SetEquals(removed))
                throw new InvalidOperationException("Обновление затронуло бы зависимые элементы. Изменения вида отменены.");
            doc.Regenerate();
        }
    }

    private readonly Dictionary<(string Profile, string View), (PlacementSnapshot Settings, List<OwnedTag> Tags)> _runs = new();

    private static (string? View, string? Section) ViewBounds(View view)
    {
        if (view is not View3D three) return default;
        static string Point(XYZ p) => FormattableString.Invariant($"{p.X:R},{p.Y:R},{p.Z:R}");
        static string Box(BoundingBoxXYZ box)
        {
            using (box)
            {
                var tf = box.Transform;
                return string.Join(";", Point(box.Min), Point(box.Max), Point(tf.Origin),
                    Point(tf.BasisX), Point(tf.BasisY), Point(tf.BasisZ));
            }
        }
        var section = three.IsSectionBoxActive ? Box(three.GetSectionBox()) : "";
        var crop = three.CropBoxActive ? Box(three.CropBox) : "";
        return ($"{crop}|{Point(view.RightDirection)}|{Point(view.UpDirection)}|{view.Scale}", section);
    }

    internal Plan Prepare(TaggingProfile profile, View view)
    {
        var kind = RevitViewAdapter.ClassifyView(view).Kind ?? profile.TargetViewKind;
        var bounds = ViewBounds(view);
        var settings = new PlacementSnapshot(profile, kind, bounds.View, bounds.Section);
        _runs.TryGetValue((profile.Id, view.UniqueId), out var prior);
        return new Plan(settings, settings.ChangesSince(prior.Settings), prior.Tags ?? []);
    }

    internal void Remember(Document doc, string profileId, View view, Plan plan, IEnumerable<CreatedTagInfo> created)
    {
        var tags = plan.Previous.Where(t => !plan.Changed.Contains(t.RuleId)).ToList();
        foreach (var info in created.Where(t => t.ViewId == view.Id.Value))
            if (doc.GetElement(new ElementId(info.TagId)) is IndependentTag tag)
                tags.Add(new OwnedTag(info.RuleId, tag.UniqueId, tag.VersionGuid, ReadGeometry(tag)));
        _runs[(profileId, view.UniqueId)] = (plan.Settings, tags);
    }
}
