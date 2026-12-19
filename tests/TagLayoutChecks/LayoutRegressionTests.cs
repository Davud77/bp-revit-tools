using BotPlus.RT.Tags.Core.Geometry;
using BotPlus.RT.Tags.Core.Models;
using BotPlus.RT.Tags.Core.Services;
using Xunit;

namespace BotPlus.RT.Tags.Tests;

public sealed class LayoutRegressionTests
{
    private static readonly ViewCoordinateFrame Frame =
        new(Vec3.Zero, new(1, 0, 0), new(0, 1, 0), new(0, 0, 1), 100);

    private static PlacementCandidate Candidate(double y = 0) => new()
    {
        AnchorScreen = new(-5, y), ElbowScreen = new(0, y), HeadScreen = new(2, y),
        TagBoxScreen = new(0, y - 1, 4, y + 1), IsLeftSide = false,
        Sector = PlacementSector.RightUp, ExtensionIteration = 0
    };

    [Fact]
    public void TextAvoidsEarlierLeaderEvenForInContourTag()
    {
        var resolver = new CollisionResolver();
        resolver.AddPlacedLeader(new(2, -2), new(2, 2));
        var free = Candidate(5) with { HasLeader = false };
        var result = resolver.Resolve(new[] { Candidate() with { HasLeader = false }, free }, Frame, new(), null, false);
        Assert.Same(free, result.ChosenCandidate);
    }

    [Fact]
    public void LeaderOnlyCollisionIsReportedWithZeroArea()
    {
        var resolver = new CollisionResolver();
        resolver.AddPlacedLeader(new(-3, -1), new(-3, 1));
        var result = resolver.Resolve(new[] { Candidate() }, Frame, new(), null, false);
        Assert.True(result.HasUnresolvedCollision);
        Assert.Equal(0, result.OverlapAreaSheetMm2);
        Assert.Contains("Пересечение", result.CollidingWithSummary);
    }

    [Fact]
    public void OutsideCropIsUnresolved()
    {
        var result = new CollisionResolver().Resolve(new[] { Candidate() }, Frame, new(), new(-10,-10,3,10), true);
        Assert.True(result.HasUnresolvedCollision);
        Assert.Contains("CropBox", result.CollidingWithSummary);
    }

    [Fact]
    public void SpatialIndexIncludesLateEntriesLargeObjectsAndNegativeCellsOnce()
    {
        var resolver = new CollisionResolver();
        for (var i = 0; i < 80; i++)
            resolver.AddObstacle(new(i, ObstacleKind.TextNote, new(55, 60, 63, 75), "far"));
        var tag = Candidate(-8) with { HasLeader = false };
        Assert.False(resolver.Resolve(new[] { tag }, Frame, new(), null, false).HasUnresolvedCollision);
        resolver.RegisterPlacedTag(99, new(-1,-10,6,-6), "local");
        resolver.AddObstacle(new(100, ObstacleKind.TextNote, new(-5000,-9,5000,-7), "wide"));
        var result = resolver.Resolve(new[] { tag }, Frame, new(), null, false);
        Assert.Equal("local, wide", result.CollidingWithSummary);
    }

    [Fact]
    public void CleanCandidateStopsSearch()
    {
        static IEnumerable<PlacementCandidate> Positions()
        {
            yield return Candidate();
            throw new InvalidOperationException();
        }
        Assert.False(new CollisionResolver().Resolve(Positions(), Frame, new(), null, false).HasUnresolvedCollision);
    }

    [Fact]
    public void SharedTipsAllowedButCoincidentRunsAndTJunctionsConflict()
    {
        var leg = new Segment2D(new(0,0), new(5,0));
        Assert.False(leg.ConflictsWith(new(new(0,0), new(0,5))));
        Assert.True(leg.ConflictsWith(new(new(2,0), new(2,5))));
        Assert.True(leg.ConflictsWith(new(new(6,0), new(2,0))));
        Assert.True(leg.ConflictsWith(leg));
    }

    [Fact]
    public void CroppedSlopingRunKeepsRealDepthAndClampsToVisibleEnd()
    {
        var pipe = new ElementDescriptor
        {
            IsLinear = true, ModelLineStart = new(0,0,0), ModelLineEnd = new(100,0,20),
            ScreenLineStart = new(20,0), ScreenLineEnd = new(40,0)
        };
        Assert.Equal(new Vec3(30,0,6), pipe.LeaderTarget(new(30,5), Frame));
        Assert.Equal(new Vec3(40,0,8), pipe.LeaderTarget(new(90,5), Frame));
    }

    [Fact]
    public void SecondaryBranchAvoidsText()
    {
        var resolver = new CollisionResolver();
        resolver.AddObstacle(new(3, ObstacleKind.TextNote, new(-2.5,1.5,-1.5,2.5), "note"));
        var primary = new ElementDescriptor { ElementId = 1 };
        var group = new TagTargetGroup
        {
            PrimaryElement = primary, Rule = new(), Elements = new()
            {
                primary, new() { ElementId = 2, ScreenAnchorPoint = new(-4,4) }
            }
        };
        var result = resolver.Resolve(new[] { Candidate() }, Frame, new(), null, false, 1, group);
        Assert.True(result.HasUnresolvedCollision);
        Assert.Contains("#2", result.CollidingWithSummary);
    }

    [Fact]
    public void DifferentRiserNumbersAndLinksRemainSeparate()
    {
        var rule = new TaggingRule { DeduplicationMode = DeduplicationMode.OnePerRiserColumn,
            GroupingParameterName = "ADSK_Номер стояка" };
        static ElementDescriptor Pipe(string number, long? link = null) => new()
        {
            SystemName = "К1", LinkInstanceId = link, Parameters = new() { ["ADSK_Номер стояка"] = (number,null) }
        };
        Assert.Equal(3, new GroupingPlanner().BuildGroups(new[] { Pipe("1"), Pipe("2"), Pipe("1", 42) }, rule).Count);
    }

    [Fact]
    public void SameSizeDifferentSystemsCannotMergeWhenAbbreviationIsMissing()
    {
        var rule = new TaggingRule { DeduplicationMode = DeduplicationMode.MultiLeaderGroup,
            GroupingParameterName = "Сокращение для системы, Размер" };
        static ElementDescriptor Pipe(string system) => new()
        {
            Parameters = new() { ["Имя системы"] = (system,null), ["Размер"] = ("16х2.2",null) }
        };
        Assert.Equal(2, new GroupingPlanner().BuildGroups(new[] { Pipe("В1"), Pipe("Т3") }, rule).Count);
    }

    [Fact]
    public void OutletElevationDoesNotInventDiameterOrNumber()
    {
        var rule = new TaggingRule { TagTypeName = "Выпуск_на отметке", TextPreviewParameters = new() { "Имя системы" } };
        var pipe = new ElementDescriptor { Parameters = new() { ["Имя системы"] = ("К1",null),
            ["Отметка низа"] = ("-0.350", null) } };
        var sizing = new ShelfSizingService();
        Assert.Equal("-0.350", sizing.BuildPreviewText(pipe, rule));
        rule.TagTypeName = "Выпуск_Сокращение_Номер выпуска_Диаметр";
        Assert.Equal("Выпуск К1-?\n⌀?", sizing.BuildPreviewText(pipe, rule));
    }

    [Fact]
    public void TwoLineDuctHasSpaceForBothRows()
    {
        var rule = new TaggingRule { HasLeader = true, TextPreviewParameters = new() { "Имя системы", "Размер" } };
        var duct = new ElementDescriptor { Parameters = new() { ["Имя системы"] = ("В1а",null),
            ["Размер"] = ("240х60",null) } };
        var group = new TagTargetGroup { PrimaryElement = duct, Elements = new() { duct }, Rule = rule };
        var c = new PlacementPlanner(new ShelfSizingService()).EnumerateCandidates(group, ViewCategoryKind.Plan, Frame, new()).First();
        Assert.Equal(7, Frame.ModelFeetToSheetMm(c.TagBoxScreen.Height), 5);
    }

    [Fact]
    public void MeasuredShelfCanMoveButKeepsFamilySideAndInsertionOffset()
    {
        var resolver = new CollisionResolver();
        resolver.AddObstacle(new(7, ObstacleKind.TextNote, new(5,-1,6,1), "note"));
        var actual = Candidate() with { HeadScreen = new(3,0), TagBoxScreen = new(0,-1,6,1) };
        var alternatives = new[] { Candidate(4) with { IsLeftSide = true }, Candidate(8) };
        var result = resolver.Refine(actual, alternatives, Frame, new(), null, false, 1,
            new TagTargetGroup { Rule = new(), PrimaryElement = new(), Elements = new() });
        Assert.False(result.HasUnresolvedCollision);
        Assert.Equal(new Vec2(3,8), result.ChosenCandidate.HeadScreen);
        Assert.Equal(new Rect2D(0,7,6,9), result.ChosenCandidate.TagBoxScreen);
    }

    [Fact]
    public void MissingTagTypeDoesNotFallBackToDifferentContent()
    {
        var sizing = new ShelfSizingService();
        var other = new TagSymbolDescriptor { TypeName = "Диаметр_15" };
        var exact = new TagSymbolDescriptor { TypeName = "Выпуск_на отметке" };
        Assert.Null(sizing.SelectBestSymbolByShelfLength(new[] { other }, 15, exact.TypeName));
        Assert.Same(exact, sizing.SelectBestSymbolByShelfLength(new[] { other, exact }, 15, exact.TypeName));
    }
}
