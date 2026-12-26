using BotPlus.RT.Tags.Core.Models;
using BotPlus.RT.Tags.Core.Services;
using Xunit;
using BotPlus.RT.Tags.Core.Geometry;

namespace BotPlus.RT.Tags.Tests;

public class PlacementSnapshotTests
{
    [Fact]
    public void GeometryOverridesInvalidateOnlyTheEditedRule()
    {
        var profile = new TaggingProfile { Rules = [new(), new()] };
        var rule = profile.Rules[1];
        var plan = new PlacementSnapshot(profile, ViewCategoryKind.Plan);
        void Change(Action edit)
        {
            edit();
            var updated = new PlacementSnapshot(profile, ViewCategoryKind.Plan);
            Assert.Equal(rule.Id, Assert.Single(updated.ChangesSince(plan)));
            plan = updated;
        }
        Change(() => rule.CollisionBufferSheetMm = 3);
        Change(() => rule.ExtensionStepSheetMm = 2);
        Change(() => rule.MaxExtensionIterations = 9);
        var section = new PlacementSnapshot(profile, ViewCategoryKind.SectionOrDetail);
        rule.SectionVerticalStepSheetMm = 12;
        Assert.Empty(new PlacementSnapshot(profile, ViewCategoryKind.Plan).ChangesSince(plan));
        Assert.Equal(rule.Id, Assert.Single(new PlacementSnapshot(profile, ViewCategoryKind.SectionOrDetail).ChangesSince(section)));
    }

    [Fact]
    public void ElbowChangesRespectOverridesAndLeaderlessTags()
    {
        var p = new TaggingProfile { Rules = [new(), new() { ElbowLengthSheetMm = 4 }, new() { HasLeader = false }] };
        var first = new PlacementSnapshot(p, ViewCategoryKind.Axonometric3D);
        p.Geometry.ElbowLengthSheetMm = 2.5;
        var next = new PlacementSnapshot(p, ViewCategoryKind.Axonometric3D);
        Assert.Equal(p.Rules[0].Id, Assert.Single(next.ChangesSince(first)));
        p.Rules[1].ElbowLengthSheetMm = null;
        Assert.Equal(p.Rules[1].Id, Assert.Single(new PlacementSnapshot(p, ViewCategoryKind.Axonometric3D).ChangesSince(next)));
        p.Geometry.ElbowLengthSheetMm = 0;
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlacementSnapshot(p, ViewCategoryKind.Plan));
    }

    [Theory]
    [InlineData(true, 0.5)]
    [InlineData(false, 4)]
    public void ElbowBeyondShelfWithOffsetInsertionPoint(bool left, double gap)
    {
        var head = new Vec2(3, 5);
        var candidate = new PlacementCandidate
        {
            IsLeftSide = left, AnchorScreen = new Vec2(1, 2), ElbowScreen = new Vec2(7, 9),
            TagBoxScreen = new Rect2D(3, 4, 28, 8), HeadScreen = head, Sector = default, ExtensionIteration = 0
        };
        var result = TagNormalization.AlignShelf(candidate, head, candidate.TagBoxScreen, gap);
        Assert.Equal(candidate.ElbowScreen, result.ElbowScreen);
        Assert.Equal(result.HeadScreen.Y, result.ElbowScreen.Y);
        Assert.Equal(gap, left ? result.ElbowScreen.X - result.TagBoxScreen.MaxX
            : result.TagBoxScreen.MinX - result.ElbowScreen.X);
        Assert.Equal(result.TagBoxScreen.MinX, result.HeadScreen.X);
    }

    [Fact]
    public void HeatingLabelIncludesPowerAndUnits()
    {
        const string text = "9 секций, 1350 Вт";
        Assert.Equal(25, TagNormalization.PlacementWidth(text, 2.5, 22.5));
        Assert.True(TagNormalization.PlacementWidth(text, 2.5, null) > 20);
        Assert.Equal(TagNormalization.PlacementWidth(text, 2.5, null),
            TagNormalization.PlacementWidth(text, 2.5, 500));
    }

    [Fact]
    public void EveryBuiltInProfileIsStableAfterPlacement()
    {
        foreach (var profile in DefaultProfilesFactory.CreateDefaultStore().Profiles)
        {
            var first = new PlacementSnapshot(profile, profile.TargetViewKind);
            Assert.Equal(profile.Rules.Count(r => r.IsEnabled), first.ChangesSince(null).Count);
            profile.Name += " 2";
            foreach (var rule in profile.Rules) rule.Name += " 2";
            Assert.Empty(new PlacementSnapshot(profile, profile.TargetViewKind).ChangesSince(first));
        }
    }

    [Fact]
    public void ChangeTouchesOnlyEditedEnabledRulesIncludingNestedOptions()
    {
        var profile = new TaggingProfile { Rules = [new(), new(), new() { IsEnabled = false }] };
        var first = new PlacementSnapshot(profile, ViewCategoryKind.Plan);
        profile.Rules[1].FilterConditions.FamilyNamePattern = "Радиатор";
        profile.Rules[2].Priority++;
        var next = new PlacementSnapshot(profile, ViewCategoryKind.Plan);
        Assert.Equal(profile.Rules[1].Id, Assert.Single(next.ChangesSince(first)));
        Assert.Empty(next.ChangesSince(next));
    }

    [Fact]
    public void DisabledRemovedAndNewRulesAreIncluded()
    {
        var profile = new TaggingProfile { Rules = [new(), new(), new(), new()] };
        var first = new PlacementSnapshot(profile, ViewCategoryKind.Plan);
        var removed = profile.Rules[0];
        profile.Rules.Remove(removed);
        profile.Rules[0].IsEnabled = false;
        profile.Rules.Add(new());
        var changed = new PlacementSnapshot(profile, ViewCategoryKind.Plan).ChangesSince(first);
        Assert.True(changed.SetEquals([removed.Id, profile.Rules[0].Id, profile.Rules[^1].Id]));
    }

    [Fact]
    public void ViewSpecificDefaultsDoNotOverrideFixedLeaderLength()
    {
        var profile = new TaggingProfile { Rules = [new(), new() { LeaderLengthSheetMm = 8 }, new() { HasLeader = false }] };
        var plan = new PlacementSnapshot(profile, ViewCategoryKind.Plan);
        var axo = new PlacementSnapshot(profile, ViewCategoryKind.Axonometric3D);
        profile.Geometry.AxoLeaderLengthSheetMm += 2;
        Assert.Empty(new PlacementSnapshot(profile, ViewCategoryKind.Plan).ChangesSince(plan));
        Assert.Equal(profile.Rules[0].Id,
            Assert.Single(new PlacementSnapshot(profile, ViewCategoryKind.Axonometric3D).ChangesSince(axo)));
        profile.Geometry.CollisionBufferSheetMm++;
        Assert.Equal(3, new PlacementSnapshot(profile, ViewCategoryKind.Plan).ChangesSince(plan).Count);
    }
}
