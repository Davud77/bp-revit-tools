using BotPlus.RT.Tags.Core.Geometry;
using BotPlus.RT.Tags.Core.Models;
using BotPlus.RT.Tags.Core.Services;
using Xunit;

namespace BotPlus.RT.Tags.Tests;

public class SectionVolumeTests
{
    private static readonly Vec3 X = new(1,0,0), Y = new(0,1,0), Z = new(0,0,1);
    private static readonly ViewCoordinateFrame Iso = new(Vec3.Zero, X + Y, Y - X + Z * 2, X - Y + Z, 100);

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.1)]
    public void RiserUsesVisibleSpanBeforeProjection(double offset)
    {
        // Relative coordinates in metres, identical aspect ratio to the active heating view.
        var volume = new SectionVolume(new(0,0,0.41175),X,Y,Z,
            new(-12.624765,-7.4773,-0.73305), new(12.624765,7.4773,0.73305), Iso);
        var foot = new Vec3(-0.85 + offset, 0.85, -0.3213);
        var top = foot + Z * 38.88;
        Assert.False(volume.Inside(Iso.ProjectToScreen((foot + top) * 0.5)));
        Assert.True(volume.Clip(foot,top,out var first,out var last));
        Assert.Equal(1.4661, first.DistanceTo(last), 6);
        Assert.Equal(0.41175, ((first + last)*0.5).Z, 6);
        Assert.True(volume.Inside(Iso.ProjectToScreen((first + last) * 0.5)));
    }

    [Fact]
    public void RotatedAndTranslatedVolumeClipsBothEndsAndRejectsParallelOutside()
    {
        var u = (X+Y).Normalize();
        var v = (Y-X).Normalize();
        var origin = new Vec3(4,6,9);
        var volume = new SectionVolume(origin,u,v,Z,new(-3,-1,-1),new(3,1,1),Iso);
        Assert.True(volume.Clip(origin+u*10,origin-u*10,out var a,out var b));
        Assert.Equal(6,a.DistanceTo(b),6);
        Assert.True(volume.Contains(a));
        Assert.True(volume.Contains(b));
        Assert.False(volume.Clip(origin+v*2,origin+v*2+u*4,out _,out _));
        Assert.False(volume.Clip(origin+Z*2,origin+Z*7,out _,out _));
    }

    [Fact]
    public void RejectsCornersOutsideHexagonEvenWhenHeadIsInside()
    {
        var volume = new SectionVolume(Vec3.Zero,X,Y,Z,new(-1,-1,-1),new(1,1,1),Iso);
        Assert.True(volume.Inside(new Vec2(1,1)));
        Assert.False(volume.Inside(new Vec2(1.35,1.5)));
        Assert.False(volume.Inside(new Rect2D(0.65,0.5,1.35,1.5)));
        Assert.True(volume.Inside(new Rect2D(-0.5,-0.5,0.5,0.5)));
    }

    [Fact]
    public void MeasuredShelfCanSwitchSideButNeverUseAnOutsideFallback()
    {
        var frame = new ViewCoordinateFrame(Vec3.Zero, X, Y, Z, 100);
        var box = new SectionVolume(Vec3.Zero,X,Y,Z,new(-5,-5,-1),new(5,5,1),frame);
        var element = new ElementDescriptor { ElementId = 1 };
        var group = new TagTargetGroup { Rule = new(), PrimaryElement = element, Elements = [element] };
        var right = new PlacementCandidate
        {
            AnchorScreen = new(3,0), ElbowScreen = new(4,1), HeadScreen = new(6,1),
            TagBoxScreen = new(4.5,0,7.5,2), IsLeftSide = false, Sector = PlacementSector.RightUp, ExtensionIteration = 0
        };
        var left = right with { IsLeftSide = true, ElbowScreen = new(2,1), Sector = PlacementSector.LeftUp };
        bool Fits(PlacementCandidate p) => box.Inside(p.TagBoxScreen);
        var resolver = new CollisionResolver();
        var result = resolver.Refine(right, [right,left], frame, new(), null, true, 1, group, Fits);
        Assert.True(result.ChosenCandidate.IsLeftSide);
        Assert.True(Fits(result.ChosenCandidate));
        Assert.Throws<ArgumentException>(() => resolver.Refine(right, [right], frame, new(), null, true, 1, group, Fits));
    }

    [Fact]
    public void OldRulesDefaultToRisersAndExplicitChoicesSurviveReload()
    {
        var rules = DefaultProfilesFactory.CreateDefaultStore().Profiles
            .Where(p => p.TargetViewKind == ViewCategoryKind.Axonometric3D).SelectMany(p => p.Rules);
        Assert.Equal(new[] { "axo-heat-risers", "axo-sewer-risers", "axo-vent-risers", "axo-water-risers" },
            rules.Where(r => r.RespectSectionBox).Select(r => r.Id).OrderBy(id => id).ToArray());
        var old = System.Text.Json.JsonSerializer.Deserialize<TaggingRule>("{\"Id\":\"axo-heat-risers\"}")!;
        Assert.True(old.RespectSectionBox);
        old.RespectSectionBox = false;
        var json = System.Text.Json.JsonSerializer.Serialize(old);
        Assert.False(System.Text.Json.JsonSerializer.Deserialize<TaggingRule>(json)!.RespectSectionBox);
        Assert.False(new TaggingRule().RespectSectionBox);
    }

    [Fact]
    public void SectionBoxOnlyAffectsOptedInRules()
    {
        var p = new TaggingProfile { Rules = [new() { Id = "axo-heat-risers" }, new() { Id = "equipment" }] };
        PlacementSnapshot Snapshot(string bounds) => new(p, ViewCategoryKind.Axonometric3D, "crop", bounds);
        var first = Snapshot("small");
        var next = Snapshot("large");
        Assert.Equal("axo-heat-risers", Assert.Single(next.ChangesSince(first)));
        p.Rules[1].RespectSectionBox = true;
        Assert.Equal("equipment", Assert.Single(Snapshot("large").ChangesSince(next)));
    }

    [Fact]
    public void ChangingSectionRecalculatesPlacementWithoutEditingProfile()
    {
        var p = new TaggingProfile { Rules = [new()] };
        var first = new PlacementSnapshot(p, ViewCategoryKind.Axonometric3D,"a");
        Assert.Empty(new PlacementSnapshot(p, ViewCategoryKind.Axonometric3D,"a").ChangesSince(first));
        Assert.Single(new PlacementSnapshot(p, ViewCategoryKind.Axonometric3D,"b").ChangesSince(first));
    }
}
