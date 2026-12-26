using BotPlus.RT.Tags.Core.Geometry;
using BotPlus.RT.Tags.Core.Models;
using BotPlus.RT.Tags.Core.Services;
using Xunit;

namespace BotPlus.RT.Tags.Tests;

public class WaterPlanTests
{
    private static readonly ViewCoordinateFrame Frame = new(Vec3.Zero,new(1,0,0),new(0,1,0),new(0,0,1),100);

    [Fact]
    public void CollectorOffsetsUsePaperSpaceAndMidpointOfShortPipe()
    {
        Vec2 a = new(0,0), b = new(0,Frame.SheetMmToModelFeet(4.0779));
        Assert.Equal((a+b)*0.5, Assert.Single(CollectorBranches.Anchors(b,a,Frame)));
        b = new(30,40);
        var points = CollectorBranches.Anchors(b,a,Frame);
        Assert.True(points.Count > 1);
        Assert.Equal(10,Frame.ModelFeetToSheetMm(points[0].DistanceTo(b)),6);
        Assert.All(points, p => Assert.True(Math.Min(p.DistanceTo(a),p.DistanceTo(b)) >= Frame.SheetMmToModelFeet(10)-1e-8));
    }

    [Theory]
    [InlineData("Т3-⌀16.00")]
    [InlineData("Т3-⌀20.00")]
    [InlineData("В1-⌀20.00")]
    [InlineData("В1-⌀16.00")]
    public void SamePipeLabelIsIndependentOfShelfAndLeader(string text)
    {
        foreach (var mm in new[] { 15, 20, 25, 30, 35, 40, 45 })
        {
            Assert.True(TagNormalization.IsSystemDiameterLabel("ADSK_M_Трубы_Сокращение для системы",
                $"Сокращение_Диаметр_{mm}", text));
            Assert.Equal(15, TagNormalization.PlacementWidth(text, 2.5, null));
        }
    }

    [Theory]
    [InlineData(DeduplicationMode.MultiLeaderGroup, DeduplicationMode.CollectorBranches)]
    [InlineData(DeduplicationMode.EveryElement, DeduplicationMode.EveryElement)]
    public void UpgradeWaterMainOnce(DeduplicationMode initial, DeduplicationMode expected)
    {
        var store = DefaultProfilesFactory.CreateDefaultStore();
        store.SchemaVersion = 22;
        var main = store.Profiles.Single(p => p.Id == "plan-vk-water").Rules.Single(r => r.Id == "vk-water-plan-horiz-pipes");
        main.DeduplicationMode = initial;
        ProfileSerializer.UpgradeStore(store);
        Assert.Equal(expected, main.DeduplicationMode);
        main.DeduplicationMode = DeduplicationMode.MultiLeaderGroup;
        ProfileSerializer.UpgradeStore(store);
        Assert.Equal(DeduplicationMode.MultiLeaderGroup, main.DeduplicationMode);
    }

    [Fact]
    public void MixedOutletDiameters()
    {
        double[] radii = [12.5, 10, 7.5, 7.5];
        Assert.False(CollectorBranches.IsOutlet(12.5, radii));
        Assert.True(CollectorBranches.IsOutlet(10, radii));
        Assert.True(CollectorBranches.IsOutlet(7.5, radii));
    }

    [Fact]
    public void IgnoreOversizedPipeBox()
    {
        const string text = "В1-⌀20.00";
        Assert.Equal(12, TagNormalization.PipeLabelWidth(text, 2.5, 12));
        foreach (var width in new[] { 22.0, 34, 44 })
        {
            var valid = TagNormalization.PipeLabelWidth(text, 2.5, width);
            Assert.Null(valid);
            Assert.Equal(15, TagNormalization.LabelShelfMm(text, 2.5, valid, false));
        }
    }

    [Fact]
    public void WaterPlanSeparatesEquipmentAndValvesAfterUpgrade()
    {
        var store = DefaultProfilesFactory.CreateDefaultStore();
        store.SchemaVersion = 21;
        var profile = store.Profiles.Single(p => p.Id == "plan-vk-water");
        var uvp = profile.Rules.Single(r => r.Id == "vk-water-plan-uvp");
        uvp.Category = "OST_PipeAccessory";
        uvp.FilterConditions.FamilyNamePattern = "УВП|Счетчик|Счётчик|Узел|Водомер|Кран";
        profile.Rules.Single(r => r.Id == "vk-water-plan-equip").FilterConditions.FamilyNamePattern = null;
        ProfileSerializer.UpgradeStore(store);
        var filter = new RuleFilterEngine();
        IEnumerable<string> Matches(string category, string family) => profile.Rules.Where(r =>
            filter.Evaluate(new ElementDescriptor { CategoryName = category, FamilyName = family,
                Parameters = new() { ["ADSK_Наименование"] = (null,"УВП"), ["ADSK_Марка"] = ("КШ",null) } }, r, false).IsMatch).Select(r => r.Id);
        Assert.Equal(uvp.Id, Assert.Single(Matches("OST_MechanicalEquipment", "WM_УВП")));
        Assert.Empty(Matches("OST_PipeAccessory","VALTEC_VT.217_Кран шаровой ВР—ВР"));
        var riser = profile.Rules.Single(r => r.Id == "vk-water-plan-risers");
        Assert.True(filter.Evaluate(new ElementDescriptor { CategoryName = "OST_PipeCurves", IsLinear = true,
            IsVertical = true, VisibleLengthMm = 3220, SystemName = "В1 20",
            Parameters = new() { ["Имя системы"] = ("В1 20",null) } }, riser, false).IsMatch);
    }

    [Fact]
    public void CollectorBendAndSplitDropKeepOnlyLastHorizontalPipe()
    {
        var rule = DefaultProfilesFactory.CreateVkWaterPlanProfile().Rules.Single(r => r.Id == "vk-water-plan-horiz-pipes");
        Vec2 a = new(0,0), b = new(12,0);
        var pipes = Enumerable.Range(1,4).ToDictionary(i => (long)i, i => new ElementDescriptor {
            ElementId = i, ScreenLineStart = a, ScreenLineEnd = b, IsLinear = true, IsVertical = i > 2 });
        List<PipePort> ports = [
            new(1,b,16,true,false,[]), new(1,a,16,false,false,[2]),
            new(2,b,16,false,false,[1]), new(2,a,16,false,false,[3]),
            new(3,b,16,false,false,[2]), new(3,a,16,false,false,[4]),
            new(4,b,16,false,false,[3]), new(4,a,16,false,true,[]) ];
        var eligible = pipes.Values.Where(p => !p.IsVertical).ToHashSet();
        var result = Assert.Single(CollectorBranches.Select(ports,pipes,eligible,rule,Frame));
        Assert.Equal(2, result.PrimaryElement.ElementId);
        Assert.True(result.BranchAnchors[0].X < 6);
        eligible.Remove(pipes[2]);
        Assert.Empty(CollectorBranches.Select(ports,pipes,eligible,rule,Frame));
    }

    [Fact]
    public void CollectorTeeMarksFeedBeforeReductionAndEachOutletOnlyAtItsEnd()
    {
        var rule = DefaultProfilesFactory.CreateVkWaterPlanProfile().Rules.Single(r => r.Id == "vk-water-plan-horiz-pipes");
        Assert.Equal(DeduplicationMode.CollectorBranches, rule.DeduplicationMode);
        Vec2 a = new(0,0), b = new(1,0);
        var pipes = Enumerable.Range(1,6).ToDictionary(i => (long)i, i => new ElementDescriptor {
            ElementId = i, ScreenLineStart = a, ScreenLineEnd = b, IsLinear = true, IsVertical = i is 1 or 5,
            CategoryName = "OST_PipeCurves", SystemName = "В1 25", VisibleLengthMm = 214,
            Parameters = new() { ["Имя системы"] = ("В1 25",null), ["Размер"] = ("16",null) } });
        List<PipePort> ports = [
            new(1,a,20,true,false,[]), new(1,b,20,false,false,[2]),
            new(2,a,20,false,false,[1]), new(2,b,20,false,false,[3,4]),
            new(3,a,16,false,false,[2,4]), new(3,b,16,false,true,[]),
            new(4,a,16,false,false,[2,3]), new(4,b,16,false,false,[5]),
            new(5,a,16,false,false,[4]), new(5,b,16,false,true,[]),
            new(6,a,16,false,true,[]) ];
        var eligible = pipes.Values.Where(p => new RuleFilterEngine().Evaluate(p,rule,false).IsMatch).ToHashSet();
        var result = CollectorBranches.Select(ports,pipes,eligible,rule,Frame);
        Assert.Equal(new long[] {2,3,4},result.Select(g => g.PrimaryElement.ElementId));
        Assert.All(result, g => Assert.Equal((a+b)*0.5,Assert.Single(g.BranchAnchors)));
        var large = new ViewCoordinateFrame(Vec3.Zero,new(1,0,0),new(0,1,0),new(0,0,1),10);
        var separate = CollectorBranches.Select(ports,pipes,eligible,rule,large);
        Assert.Equal(new long[] {2,3,4},separate.Select(g => g.PrimaryElement.ElementId));
        Assert.All(separate, g => Assert.True(g.BranchAnchors[0].X > .5));
    }
}
