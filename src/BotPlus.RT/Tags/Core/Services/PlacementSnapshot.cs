using System.Text.Json;
using BotPlus.RT.Tags.Core.Models;

namespace BotPlus.RT.Tags.Core.Services;

// A value snapshot is required because the WPF editors mutate their models in place.
internal sealed class PlacementSnapshot
{
    private readonly Dictionary<string, string> _rules = new(StringComparer.Ordinal);

    internal PlacementSnapshot(TaggingProfile profile, ViewCategoryKind kind, string? viewBounds = null, string? sectionBounds = null)
    {
        var g = profile.Geometry;
        var shared = JsonSerializer.SerializeToNode(g)!.AsObject();
        shared.Remove(nameof(g.ElbowLengthSheetMm));
        shared.Remove(nameof(g.PlanLeaderAngleDegrees));
        shared.Remove(nameof(g.PlanLeaderLengthSheetMm));
        shared.Remove(nameof(g.AxoLeaderAngleDegrees));
        shared.Remove(nameof(g.AxoLeaderLengthSheetMm));
        if (kind != ViewCategoryKind.Axonometric3D) shared.Remove(nameof(g.AxoLadderStepSheetMm));
        shared.Remove(nameof(g.CollisionBufferSheetMm));
        shared.Remove(nameof(g.ExtensionStepSheetMm));
        shared.Remove(nameof(g.MaxExtensionIterations));
        shared.Remove(nameof(g.SectionVerticalStepSheetMm));

        foreach (var rule in profile.Rules.Where(r => r.IsEnabled))
        {
            var settings = JsonSerializer.SerializeToNode(rule)!.AsObject();
            settings.Remove(nameof(rule.Name));
            settings[nameof(rule.CollisionBufferSheetMm)] = rule.CollisionBufferSheetMm ?? g.CollisionBufferSheetMm;
            settings[nameof(rule.ExtensionStepSheetMm)] = rule.ExtensionStepSheetMm ?? g.ExtensionStepSheetMm;
            settings[nameof(rule.MaxExtensionIterations)] = rule.MaxExtensionIterations ?? g.MaxExtensionIterations;
            settings[nameof(rule.SectionVerticalStepSheetMm)] = rule.SectionVerticalStepSheetMm ?? g.SectionVerticalStepSheetMm;
            if (kind != ViewCategoryKind.SectionOrDetail) settings.Remove(nameof(rule.SectionVerticalStepSheetMm));
            if (kind != ViewCategoryKind.Axonometric3D) settings.Remove(nameof(rule.RespectSectionBox));
            settings[nameof(rule.ElbowLengthSheetMm)] = rule.HasLeader ? rule.ResolveElbowLength(g) : null;
            if (rule.HasLeader && kind != ViewCategoryKind.SectionOrDetail)
            {
                var axo = kind == ViewCategoryKind.Axonometric3D;
                settings[nameof(rule.LeaderAngleDegrees)] = rule.LeaderAngleDegrees ??
                    (axo ? g.AxoLeaderAngleDegrees : g.PlanLeaderAngleDegrees);
                settings[nameof(rule.LeaderLengthSheetMm)] = rule.LeaderLengthSheetMm ??
                    (axo ? g.AxoLeaderLengthSheetMm : g.PlanLeaderLengthSheetMm);
            }
            _rules.Add(rule.Id, JsonSerializer.Serialize(new
            {
                kind, viewBounds, section = rule.RespectSectionBox ? sectionBounds : null, shared, settings, profile.IncludeLinkedElements, profile.SkipAlreadyTaggedByAnyFamily,
                profile.SkipAlreadyTaggedBySameFamily, profile.CollisionHighlightColor
            }));
        }
    }

    internal HashSet<string> ChangesSince(PlacementSnapshot? previous)
    {
        var changed = new HashSet<string>(_rules.Keys);
        if (previous == null) return changed;
        changed.UnionWith(previous._rules.Keys);
        changed.RemoveWhere(id => previous._rules.TryGetValue(id, out var before)
            && _rules.TryGetValue(id, out var after) && before == after);
        return changed;
    }
}
