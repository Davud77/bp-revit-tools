using BotPlus.RT.Tags.Core.Models;
using Xunit;

namespace BotPlus.RT.Tags.Tests;

public class ReportTests
{
    [Fact]
    public void CommittedViewsCombineRulesWithoutDuplicatingTypes()
    {
        var report = new TaggingRunReport();
        foreach (long id in new long[] { 1, 2 })
        {
            var view = new TaggingRunReport();
            view.AutoCreatedTagTypes.Add("Полка 20");
            view.CreatedTags.Add(new CreatedTagInfo { TagId = id });
            view.RuleSummaries.Add(new RuleExecutionSummary { RuleId = "pipe", TagsCreated = 1 });
            report.IncludeCommittedView(view);
        }
        Assert.Single(report.AutoCreatedTagTypes);
        Assert.Equal(2, report.CreatedTags.Count);
        Assert.Equal(2, Assert.Single(report.RuleSummaries).TagsCreated);
    }
}
