namespace BotPlus.RT.Tags.Core.Models;

public sealed class SkippedElementInfo
{
    public string RuleId { get; set; } = string.Empty;
    public long ViewId { get; set; }
    public string ViewName { get; set; } = string.Empty;
    public long ElementId { get; set; }
    public long? LinkInstanceId { get; set; }
    public string ElementCategory { get; set; } = string.Empty;
    public string ElementName { get; set; } = string.Empty;
    public string RuleName { get; set; } = string.Empty;
    public SkipReason Reason { get; set; }
    public string Details { get; set; } = string.Empty;
}

public sealed class CollisionIssueInfo
{
    public long ViewId { get; set; }
    public string ViewName { get; set; } = string.Empty;
    public long TagId { get; set; }
    public long TaggedElementId { get; set; }
    public List<long> TaggedElementIds { get; set; } = new();
    public long? LinkInstanceId { get; set; }
    public string RuleId { get; set; } = string.Empty;
    public string RuleName { get; set; } = string.Empty;
    public string TagFamilyAndType { get; set; } = string.Empty;
    public string PreviewText { get; set; } = string.Empty;
    public string Sector { get; set; } = string.Empty;
    public SheetRectMm? HeadBoxSheetMm { get; set; }
    public double OverlapAreaSheetMm2 { get; set; }
    public string CollidingWithSummary { get; set; } = string.Empty;
}

public sealed class SheetPointMm
{
    public double X { get; set; }
    public double Y { get; set; }
}

public sealed class SheetRectMm
{
    public double MinX { get; set; }
    public double MinY { get; set; }
    public double MaxX { get; set; }
    public double MaxY { get; set; }
}

public sealed class CreatedTagInfo
{
    public long ViewId { get; set; }
    public string ViewName { get; set; } = string.Empty;
    public long TagId { get; set; }
    public List<long> ElementIds { get; set; } = new();
    public long? LinkInstanceId { get; set; }
    public string RuleId { get; set; } = string.Empty;
    public string RuleName { get; set; } = string.Empty;
    public string TagFamilyName { get; set; } = string.Empty;
    public string TagTypeName { get; set; } = string.Empty;
    public string PreviewText { get; set; } = string.Empty;
    public string Sector { get; set; } = string.Empty;
    public double LeaderLengthSheetMm { get; set; }
    public bool HasLeader { get; set; }
    public bool IsAutoCreatedShelfType { get; set; }
    public SheetPointMm? AnchorSheetMm { get; set; }
    public SheetPointMm? ElbowSheetMm { get; set; }
    public SheetPointMm? HeadSheetMm { get; set; }
    public SheetRectMm? HeadBoxSheetMm { get; set; }
    public bool HasUnresolvedCollision { get; set; }
    public string? CollisionSummary { get; set; }
}

public sealed class RuleExecutionSummary
{
    public string RuleId { get; set; } = string.Empty;
    public string RuleName { get; set; } = string.Empty;
    public int Priority { get; set; }
    public int MatchedElements { get; set; }
    public int GroupsBuilt { get; set; }
    public int TagsCreated { get; set; }
    public int MultiLeaderCreated { get; set; }
    public int UnresolvedCollisions { get; set; }
    public int SkippedAlreadyTagged { get; set; }
    public int SkippedMissingOrEmptyParams { get; set; }
    public int SkippedTooShort { get; set; }
    public int SkippedFilteredOut { get; set; }
}

public sealed class ViewProcessingResult
{
    public long ViewId { get; set; }
    public string ViewName { get; set; } = string.Empty;
    public ViewCategoryKind? ViewKind { get; set; }
    public int ViewScale { get; set; }
    public bool WasSkipped { get; set; }
    public ViewSkipReason? SkipReason { get; set; }
    public string? SkipDetails { get; set; }

    public int TagsCreated { get; set; }
    public int MultiLeaderTagsCreated { get; set; }
    public int ElementsSkippedAlreadyTagged { get; set; }
    public int ElementsSkippedMissingOrEmptyParams { get; set; }
    public int ElementsSkippedOther { get; set; }
    public int FilteredOutChecksCount { get; set; }
    public int UnresolvedCollisions { get; set; }
}

public sealed class TaggingRunReport
{
    public string PluginVersion { get; set; } = typeof(TaggingRunReport).Assembly.GetName().Version!.ToString(3);
    public DateTime StartedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime FinishedAtUtc { get; set; }
    public string ProfileName { get; set; } = string.Empty;
    public bool WasCancelled { get; set; }

    public List<ViewProcessingResult> ViewResults { get; } = new();
    public List<RuleExecutionSummary> RuleSummaries { get; } = new();
    public List<CreatedTagInfo> CreatedTags { get; } = new();
    public List<string> AutoCreatedTagTypes { get; } = new();
    public List<SkippedElementInfo> SkippedElements { get; } = new();
    public List<CollisionIssueInfo> UnresolvedCollisions { get; } = new();

    public int ProcessedViewsCount => ViewResults.Count(v => !v.WasSkipped);
    public int SkippedViewsCount => ViewResults.Count(v => v.WasSkipped);
    public int TotalTagsCreated => ViewResults.Sum(v => v.TagsCreated);
    public int TotalSkippedAlreadyTagged => ViewResults.Sum(v => v.ElementsSkippedAlreadyTagged);
    public int TotalSkippedEmptyParams => ViewResults.Sum(v => v.ElementsSkippedMissingOrEmptyParams);
    public int TotalSkippedOther => ViewResults.Sum(v => v.ElementsSkippedOther);
    public int TotalUnresolvedCollisions => UnresolvedCollisions.Count;

    // Only publish IDs and counters once Revit has committed the view.
    internal void IncludeCommittedView(TaggingRunReport view)
    {
        CreatedTags.AddRange(view.CreatedTags);
        UnresolvedCollisions.AddRange(view.UnresolvedCollisions);
        SkippedElements.AddRange(view.SkippedElements);
        foreach (var type in view.AutoCreatedTagTypes)
            if (!AutoCreatedTagTypes.Contains(type, StringComparer.OrdinalIgnoreCase))
                AutoCreatedTagTypes.Add(type);

        foreach (var rule in view.RuleSummaries)
        {
            var total = RuleSummaries.FirstOrDefault(x => string.Equals(x.RuleId, rule.RuleId, StringComparison.OrdinalIgnoreCase));
            if (total == null)
            {
                RuleSummaries.Add(rule);
                continue;
            }
            total.MatchedElements += rule.MatchedElements;
            total.GroupsBuilt += rule.GroupsBuilt;
            total.TagsCreated += rule.TagsCreated;
            total.MultiLeaderCreated += rule.MultiLeaderCreated;
            total.UnresolvedCollisions += rule.UnresolvedCollisions;
            total.SkippedAlreadyTagged += rule.SkippedAlreadyTagged;
            total.SkippedMissingOrEmptyParams += rule.SkippedMissingOrEmptyParams;
            total.SkippedTooShort += rule.SkippedTooShort;
            total.SkippedFilteredOut += rule.SkippedFilteredOut;
        }
    }

    public static TaggingRunReport FromDebugPayload(TaggingRunReport source) => source;
}
