using BotPlus.RT.Tags.Core.Geometry;
using BotPlus.RT.Tags.Core.Models;
using BotPlus.RT.Tags.Core.Services;
using Xunit;

namespace BotPlus.RT.Tags.Tests;

public sealed class PlacementAndCollisionTests
{
    [Fact]
    public void CollisionResolver_FallsBackToLeftSector_WhenRightUpIsOccupied()
    {
        var frame = new ViewCoordinateFrame(Vec3.Zero, new Vec3(1, 0, 0), new Vec3(0, 1, 0), new Vec3(0, 0, 1), 100);
        var planner = new PlacementPlanner(new ShelfSizingService());
        var resolver = new CollisionResolver();
        var settings = new ProfileGeometrySettings();

        var rule = new TaggingRule
        {
            HasLeader = true,
            TextPreviewParameters = new List<string> { "ADSK_Марка" }
        };
        var element = new ElementDescriptor
        {
            ElementId = 10,
            ScreenAnchorPoint = new Vec2(0, 0),
            Parameters = new() { ["ADSK_Марка"] = ("П1-100", null) }
        };

        var group = new TagTargetGroup
        {
            Rule = rule,
            PrimaryElement = element,
            Elements = new List<ElementDescriptor> { element }
        };

        var candidates = planner.BuildCandidates(group, ViewCategoryKind.Plan, frame, settings);
        // Block the primary RightUp candidate
        resolver.AddObstacle(new ObstacleRect(999, ObstacleKind.ExistingTag, candidates[0].TagBoxScreen, "Existing tag"));

        var result = resolver.Resolve(candidates, frame, settings, cropBoxScreen: null, enforceInsideCropBox: false);

        Assert.False(result.HasUnresolvedCollision);
        Assert.Equal(PlacementSector.LeftUp, result.ChosenCandidate.Sector);
        Assert.True(result.ChosenCandidate.IsLeftSide);
    }

    [Fact]
    public void PlacementPlanner_SectionLayout_PlacesTagsInLeftAndRightExteriorColumnsWithoutCrossing()
    {
        var frame = new ViewCoordinateFrame(Vec3.Zero, new Vec3(1, 0, 0), new Vec3(0, 1, 0), new Vec3(0, 0, 1), 20);
        var planner = new PlacementPlanner(new ShelfSizingService());
        var settings = new ProfileGeometrySettings { SectionColumnOffsetSheetMm = 8.0, SectionVerticalStepSheetMm = 7.5 };
        var nodeBounds = new Rect2D(-2, -3, 2, 3);

        var rule = new TaggingRule
        {
            HasLeader = true,
            TextPreviewParameters = new List<string> { "ADSK_Наименование" }
        };

        var rightTop = new ElementDescriptor { ElementId = 1, ScreenAnchorPoint = new Vec2(0.8, 2.0), Parameters = new() { ["ADSK_Наименование"] = ("Кран Ду15", null) } };
        var rightBot = new ElementDescriptor { ElementId = 2, ScreenAnchorPoint = new Vec2(0.8, 1.9), Parameters = new() { ["ADSK_Наименование"] = ("Счетчик Ду15", null) } };
        var leftElem = new ElementDescriptor { ElementId = 3, ScreenAnchorPoint = new Vec2(-0.8, 0.5), Parameters = new() { ["ADSK_Наименование"] = ("Манометр", null) } };

        var groups = new List<TagTargetGroup>
        {
            new() { Rule = rule, PrimaryElement = rightTop, Elements = new() { rightTop } },
            new() { Rule = rule, PrimaryElement = rightBot, Elements = new() { rightBot } },
            new() { Rule = rule, PrimaryElement = leftElem, Elements = new() { leftElem } }
        };

        var layout = planner.BuildSectionOrDetailLayout(groups, nodeBounds, frame, settings);

        var cTop = layout[groups[0]][0];
        var cBot = layout[groups[1]][0];
        var cLeft = layout[groups[2]][0];

        Assert.True(cTop.HeadScreen.X > nodeBounds.MaxX);
        Assert.True(cBot.HeadScreen.X > nodeBounds.MaxX);
        Assert.True(cLeft.HeadScreen.X < nodeBounds.MinX);
        Assert.True(cLeft.IsLeftSide);
        Assert.False(cTop.IsLeftSide);
        Assert.True(cTop.HeadScreen.Y - cBot.HeadScreen.Y >= frame.SheetMmToModelFeet(settings.SectionVerticalStepSheetMm) - 1e-6);
    }

    [Fact]
    public void ParallelDuctsOnlyShareCompactLeaderPositions()
    {
        var frame = new ViewCoordinateFrame(Vec3.Zero, new Vec3(1,0,0), new Vec3(0,1,0), new Vec3(0,0,1), 100);
        var rule = new TaggingRule { DeduplicationMode = DeduplicationMode.MultiLeaderGroup,
            GroupingParameterName = "Имя системы", MultiLeaderRadiusMm = 600, HasLeader = true };
        ElementDescriptor Run(int id, double start, double end, double y) => new()
        {
            ElementId = id, SystemName = "В 4", IsLinear = true, VisibleLengthMm = (end-start)*304.8,
            ModelLineStart = new Vec3(start,y,0), ModelLineEnd = new Vec3(end,y,0),
            ScreenLineStart = new Vec2(start,y), ScreenLineEnd = new Vec2(end,y),
            ModelAnchorPoint = new Vec3((start+end)/2,y,0), ScreenAnchorPoint = new Vec2((start+end)/2,y),
            AlternativeScreenAnchors = id == 1 ? [new Vec2(3,0), new Vec2(37,0)] : []
        };
        var groups = new GroupingPlanner().BuildGroups([Run(1,0,40,0), Run(2,0,6,1), Run(3,34,40,1.4)],rule,frame);
        Assert.Equal(2, groups.Count);
        var shared = Assert.Single(groups.Where(g => g.Elements.Count == 2));
        var candidates = new PlacementPlanner(new ShelfSizingService()).BuildCandidates(shared, ViewCategoryKind.Plan, frame, new ProfileGeometrySettings());
        Assert.NotEmpty(candidates);
        Assert.All(candidates, c => Assert.True(c.AnchorScreen.DistanceTo(
            shared.Elements[1].BranchAnchor(c.AnchorScreen, frame, false)) <= 600/304.8));
    }

    [Theory]
    [InlineData(600, 100, 1.5)]
    [InlineData(3000, 50, 1.2)]
    public void MultiLeaderSpanIsCheckedBetweenSecondaryTips(double radius, int scale, double offset)
    {
        var frame = new ViewCoordinateFrame(Vec3.Zero, new Vec3(1,0,0), new Vec3(0,1,0), new Vec3(0,0,1), scale);
        var rule = new TaggingRule { DeduplicationMode = DeduplicationMode.MultiLeaderGroup,
            GroupingParameterName = "Имя системы", MultiLeaderRadiusMm = radius };
        ElementDescriptor Point(int id, double x) => new() { ElementId = id, SystemName = "В 4",
            VisibleLengthMm = id == 1 ? 1 : 0, ModelAnchorPoint = new Vec3(x,0,0), ScreenAnchorPoint = new Vec2(x,0) };
        var groups = new GroupingPlanner().BuildGroups([Point(1,0), Point(2,-offset), Point(3,offset)],rule,frame);
        Assert.Equal(2, groups.Count);
        Assert.Equal(3, groups.Sum(g => g.Elements.Count));
    }

    [Fact]
    public void GroupingPlanner_MultiLeaderGroup_ClustersNearbyElementsWithSameKey()
    {
        var planner = new GroupingPlanner();
        var rule = new TaggingRule
        {
            DeduplicationMode = DeduplicationMode.MultiLeaderGroup,
            GroupingParameterName = "Имя системы",
            MultiLeaderRadiusMm = 1000
        };

        var e1 = new ElementDescriptor { ElementId = 1, SystemName = "В1", ModelAnchorPoint = new Vec3(0, 0, 0) };
        var e2 = new ElementDescriptor { ElementId = 2, SystemName = "В1", ModelAnchorPoint = new Vec3(1.5, 0, 0) }; // ~457 mm
        var e3 = new ElementDescriptor { ElementId = 3, SystemName = "В1", ModelAnchorPoint = new Vec3(20.0, 0, 0) }; // ~6096 mm

        var groups = planner.BuildGroups(new[] { e1, e2, e3 }, rule);

        Assert.Equal(2, groups.Count);
        Assert.Contains(groups, g => g.Elements.Count == 2);
        Assert.Contains(groups, g => g.Elements.Count == 1);
    }

    [Fact]
    public void ProfileSerializer_RoundTripsDefaultStore()
    {
        var serializer = new ProfileSerializer();
        var store = DefaultProfilesFactory.CreateDefaultStore();
        var json = serializer.ExportProfileToJson(store.Profiles[0]);
        var imported = serializer.ImportProfileFromJson(json);

        Assert.Equal(store.Profiles[0].Name, imported.Name);
        Assert.Equal(store.Profiles[0].Rules.Count, imported.Rules.Count);
        Assert.Equal(DefaultProfilesFactory.CurrentSchemaVersion, store.SchemaVersion);
    }

    [Fact]
    public void ProfileSerializer_UpgradeStore_AddsNewBuiltInRulesWithoutDroppingCustomProfiles()
    {
        var oldStore = new ProfileConfigurationStore
        {
            SchemaVersion = 1,
            ActiveProfileId = "plan-ov-vk",
            Profiles = new List<TaggingProfile>
            {
                new() { Id = "plan-ov-vk", Name = "План (ОВ / ВК)", Rules = new List<TaggingRule>() },
                new() { Id = "axo-ov-vk", Name = "Аксонометрия (Схемы ОВ / ВК)", Rules = new List<TaggingRule>() },
                new() { Id = "section-detail-node", Name = "Узел / Разрез (Колонки Лево-Право)", Rules = new List<TaggingRule>() },
                new() { Id = "plan-eom-ar", Name = "План (ЭОМ / АР)", Rules = new List<TaggingRule>() },
                new() { Id = "plan-vk-sewerage", Name = "План (ВК — Канализация)", Rules = new List<TaggingRule>() },
                new() { Id = "custom-user", Name = "Мой профиль", Rules = new List<TaggingRule>() }
            }
        };

        ProfileSerializer.UpgradeStore(oldStore);

        Assert.Equal(DefaultProfilesFactory.CurrentSchemaVersion, oldStore.SchemaVersion);
        Assert.Contains(oldStore.Profiles, p => p.Id == "custom-user");
        Assert.DoesNotContain(oldStore.Profiles, p => p.Id == "plan-ov-vk");
        Assert.DoesNotContain(oldStore.Profiles, p => p.Id == "axo-ov-vk");
        Assert.DoesNotContain(oldStore.Profiles, p => p.Id == "section-detail-node");
        Assert.DoesNotContain(oldStore.Profiles, p => p.Id == "plan-eom-ar");
        var upgradedSewerage = oldStore.Profiles.First(p => p.Id == "plan-vk-sewerage");
        Assert.Equal("ВК - Канализация, План", upgradedSewerage.Name);
        Assert.Contains(upgradedSewerage.Rules, r => r.Id == "vk-sewer-risers");
        Assert.Equal("plan-vk-sewerage", oldStore.ActiveProfileId);
    }

    [Fact]
    public void SewerageRisers_AdjacentInShaft_DoNotCollideWithEachOtherOrOtherRisers()
    {
        var profile = DefaultProfilesFactory.CreateVkSeweragePlanProfile();
        var riserRule = profile.Rules[0];
        var filter = new RuleFilterEngine();
        var frame = new ViewCoordinateFrame(Vec3.Zero, new Vec3(1, 0, 0), new Vec3(0, 1, 0), new Vec3(0, 0, 1), 100);
        var planner = new PlacementPlanner(new ShelfSizingService());
        var resolver = new CollisionResolver();

        var riserLeft = new ElementDescriptor
        {
            ElementId = 101,
            CategoryName = "OST_PipeCurves",
            SystemName = "К1 1",
            IsLinear = true,
            IsVertical = true,
            VisibleLengthMm = 3000,
            ScreenAnchorPoint = new Vec2(0.0, 0.0),
            Parameters = new()
            {
                ["Имя системы"] = ("К1 1", null),
                ["Размер"] = ("⌀110", null),
                ["ADSK_Номер стояка"] = ("1", null)
            }
        };
        var riserRight = new ElementDescriptor
        {
            ElementId = 102,
            CategoryName = "OST_PipeCurves",
            SystemName = "К1 2",
            IsLinear = true,
            IsVertical = true,
            VisibleLengthMm = 3000,
            ScreenAnchorPoint = new Vec2(frame.SheetMmToModelFeet(4.0), 0.0),
            Parameters = new()
            {
                ["Имя системы"] = ("К1 2", null),
                ["Размер"] = ("⌀110", null),
                ["ADSK_Номер стояка"] = ("2", null)
            }
        };
        var shortNumberedRiser = new ElementDescriptor
        {
            ElementId = 104,
            CategoryName = "OST_PipeCurves",
            SystemName = "К1 1",
            IsLinear = true,
            IsVertical = true,
            VisibleLengthMm = 450,
            ScreenAnchorPoint = new Vec2(1.0, 1.0),
            Parameters = new()
            {
                ["Имя системы"] = ("К1 1", null),
                ["Размер"] = ("⌀110", null),
                ["ADSK_Номер стояка"] = ("11", null)
            }
        };
        var shortUnnumberedLift = new ElementDescriptor
        {
            ElementId = 105,
            CategoryName = "OST_PipeCurves",
            SystemName = "К1 1",
            IsLinear = true,
            IsVertical = true,
            VisibleLengthMm = 750,
            ScreenAnchorPoint = new Vec2(2.0, 2.0),
            Parameters = new() { ["Имя системы"] = ("К1 1", null), ["Размер"] = ("⌀110", null) }
        };
        var tallUnnumberedLift = new ElementDescriptor
        {
            ElementId = 106,
            CategoryName = "OST_PipeCurves",
            SystemName = "К2Д 3",
            IsLinear = true,
            IsVertical = true,
            VisibleLengthMm = 1500,
            ScreenAnchorPoint = new Vec2(3.0, 3.0),
            Parameters = new() { ["Имя системы"] = ("К2Д 3", null), ["Размер"] = ("⌀32", null) }
        };
        var horizPipe = new ElementDescriptor
        {
            ElementId = 103,
            CategoryName = "OST_PipeCurves",
            SystemName = "К1 1",
            IsLinear = true,
            IsVertical = false,
            VisibleLengthMm = 2500,
            ScreenAnchorPoint = new Vec2(0.0, 5.0),
            Parameters = new() { ["Имя системы"] = ("К1 1", null), ["Размер"] = ("⌀110", null) }
        };

        var liftRule = profile.Rules.First(r => r.Id == "vk-sewer-lifts");
        Assert.True(filter.Evaluate(riserLeft, riserRule, true).IsMatch);
        Assert.True(filter.Evaluate(riserRight, riserRule, true).IsMatch);
        Assert.True(filter.Evaluate(shortNumberedRiser, riserRule, true).IsMatch); // numbered riser tagged regardless of length
        Assert.False(filter.Evaluate(shortNumberedRiser, liftRule, true).IsMatch);  // numbered riser must NOT match lift rule
        Assert.False(filter.Evaluate(shortUnnumberedLift, riserRule, true).IsMatch);
        Assert.Equal(SkipReason.TooShortSegment, filter.Evaluate(shortUnnumberedLift, liftRule, true).SkipReason);
        Assert.True(filter.Evaluate(tallUnnumberedLift, liftRule, true).IsMatch);
        Assert.False(filter.Evaluate(horizPipe, riserRule, true).IsMatch);

        // Register both risers as obstacles
        var keepOut = frame.SheetMmToModelFeet(4.0);
        resolver.AddObstacle(new ObstacleRect(riserLeft.ElementId, ObstacleKind.VerticalRiser,
            Rect2D.FromCenterAndSize(riserLeft.ScreenAnchorPoint, keepOut, keepOut), "Стояк #101"));
        resolver.AddObstacle(new ObstacleRect(riserRight.ElementId, ObstacleKind.VerticalRiser,
            Rect2D.FromCenterAndSize(riserRight.ScreenAnchorPoint, keepOut, keepOut), "Стояк #102"));

        var g1 = new TagTargetGroup { Rule = riserRule, PrimaryElement = riserLeft, Elements = new() { riserLeft } };
        var g2 = new TagTargetGroup { Rule = riserRule, PrimaryElement = riserRight, Elements = new() { riserRight } };

        var r1 = resolver.Resolve(planner.BuildCandidates(g1, ViewCategoryKind.Plan, frame, profile.Geometry),
            frame, profile.Geometry, null, false, riserLeft.ElementId);
        resolver.RegisterPlacedTag(201, r1.ChosenCandidate.TagBoxScreen, "Tag1");
        resolver.AddPlacedTagSegments(r1.ChosenCandidate);

        var r2 = resolver.Resolve(planner.BuildCandidates(g2, ViewCategoryKind.Plan, frame, profile.Geometry),
            frame, profile.Geometry, null, false, riserRight.ElementId);

        Assert.False(r1.HasUnresolvedCollision);
        Assert.False(r2.HasUnresolvedCollision);
        Assert.False(r1.ChosenCandidate.TagBoxScreen.Intersects(r2.ChosenCandidate.TagBoxScreen));
        Assert.False(new Segment2D(r1.ChosenCandidate.AnchorScreen, r1.ChosenCandidate.ElbowScreen)
            .Intersects(new Segment2D(r2.ChosenCandidate.AnchorScreen, r2.ChosenCandidate.ElbowScreen)));
    }

    [Fact]
    public void SewerageProfile_MatchesHorizontalMultiLeaderPipes_Cleanouts_Revisions_And_Equipment()
    {
        var profile = DefaultProfilesFactory.CreateVkSeweragePlanProfile();
        var filter = new RuleFilterEngine();
        var grouping = new GroupingPlanner();

        var horizRule = profile.Rules.First(r => r.Id == "vk-sewer-horiz-pipes");
        var cleanoutRule = profile.Rules.First(r => r.Id == "vk-sewer-cleanouts");
        var revisionRule = profile.Rules.First(r => r.Id == "vk-sewer-revisions");
        var revisionFittingRule = profile.Rules.First(r => r.Id == "vk-sewer-revisions-fitting");
        var equipRule = profile.Rules.First(r => r.Id == "vk-sewer-equipment");

        var k2d1 = new ElementDescriptor
        {
            ElementId = 1,
            CategoryName = "OST_PipeCurves",
            SystemName = "К2Д",
            IsLinear = true,
            IsVertical = false,
            VisibleLengthMm = 2400,
            ModelAnchorPoint = new Vec3(0, 0, 0),
            Parameters = new() { ["Имя системы"] = ("К2Д", null), ["Размер"] = ("⌀32", null) }
        };
        var k2d2 = new ElementDescriptor
        {
            ElementId = 2,
            CategoryName = "OST_PipeCurves",
            SystemName = "К2Д",
            IsLinear = true,
            IsVertical = false,
            VisibleLengthMm = 2400,
            ModelAnchorPoint = new Vec3(0.5, 0, 0), // ~152 mm apart
            Parameters = new() { ["Имя системы"] = ("К2Д", null), ["Размер"] = ("⌀32", null) }
        };
        var k1 = new ElementDescriptor
        {
            ElementId = 3,
            CategoryName = "OST_PipeCurves",
            SystemName = "К1",
            IsLinear = true,
            IsVertical = false,
            VisibleLengthMm = 2500,
            ModelAnchorPoint = new Vec3(0.3, 0, 0),
            Parameters = new() { ["Имя системы"] = ("К1", null), ["Размер"] = ("⌀110", null) }
        };
        var shortHoriz = new ElementDescriptor
        {
            ElementId = 8,
            CategoryName = "OST_PipeCurves",
            SystemName = "К1",
            IsLinear = true,
            IsVertical = false,
            VisibleLengthMm = 1500,
            ModelAnchorPoint = new Vec3(0, 0, 0),
            Parameters = new() { ["Имя системы"] = ("К1", null), ["Размер"] = ("⌀110", null) }
        };

        Assert.True(filter.Evaluate(k2d1, horizRule, true).IsMatch);
        Assert.True(filter.Evaluate(k2d2, horizRule, true).IsMatch);
        Assert.True(filter.Evaluate(k1, horizRule, true).IsMatch);
        Assert.Equal(SkipReason.TooShortSegment, filter.Evaluate(shortHoriz, horizRule, true).SkipReason);

        var pipeGroups = grouping.BuildGroups(new[] { k2d1, k2d2, k1 }, horizRule);
        Assert.Equal(2, pipeGroups.Count);
        Assert.Contains(pipeGroups, g => g.Elements.Count == 2);

        var cleanout = new ElementDescriptor
        {
            ElementId = 4,
            CategoryName = "OST_PipeFitting",
            FamilyName = "ADSK_ППР_Заглушка канализационная",
            Parameters = new() { ["WM_Марка"] = ("Пр.", null) }
        };
        Assert.True(filter.Evaluate(cleanout, cleanoutRule, true).IsMatch);

        var revision = new ElementDescriptor
        {
            ElementId = 5,
            CategoryName = "OST_PipeAccessory",
            FamilyName = "ADSK_Ревизия канализационная",
            Parameters = new() { ["WM_Марка"] = ("R", null) }
        };
        Assert.True(filter.Evaluate(revision, revisionRule, true).IsMatch);

        var revisionFitting = new ElementDescriptor
        {
            ElementId = 55,
            CategoryName = "OST_PipeFitting",
            FamilyName = "ADSK_ППР_Ревизия канализационная",
            Parameters = new() { ["WM_Марка"] = ("R", null) }
        };
        Assert.True(filter.Evaluate(revisionFitting, revisionFittingRule, true).IsMatch);

        var pump1 = new ElementDescriptor
        {
            ElementId = 6,
            CategoryName = "OST_MechanicalEquipment",
            ModelAnchorPoint = new Vec3(0, 0, 0),
            Parameters = new() { ["ADSK_Наименование"] = (null, "Дренажные насосы Wilo DRAIN TMT 32M113/7,5Ci") }
        };
        var pump2 = new ElementDescriptor
        {
            ElementId = 7,
            CategoryName = "OST_MechanicalEquipment",
            ModelAnchorPoint = new Vec3(1.0, 0, 0),
            Parameters = new() { ["ADSK_Наименование"] = (null, "Дренажные насосы Wilo DRAIN TMT 32M113/7,5Ci") }
        };
        Assert.True(filter.Evaluate(pump1, equipRule, true).IsMatch);
        var pumpGroups = grouping.BuildGroups(new[] { pump1, pump2 }, equipRule);
        Assert.Single(pumpGroups);
        Assert.Equal(2, pumpGroups[0].Elements.Count);
    }

    [Fact]
    public void GroupingPlanner_CollapsesCollinearSplitPipeTrunk_IntoSingleTagWithoutExtraLeader()
    {
        var grouping = new GroupingPlanner();
        var rule = DefaultProfilesFactory.CreateVkSeweragePlanProfile().Rules.First(r => r.Id == "vk-sewer-horiz-pipes");

        // Two collinear K1-110 segments split by a tee (same Y=0, 4m apart)
        var seg1 = new ElementDescriptor
        {
            ElementId = 11,
            CategoryName = "OST_PipeCurves",
            SystemName = "К1",
            IsLinear = true,
            IsVertical = false,
            VisibleLengthMm = 4500,
            ModelAnchorPoint = new Vec3(0, 0, 0),
            ScreenAnchorPoint = new Vec2(0, 0),
            ScreenLineStart = new Vec2(-7.0, 0),
            ScreenLineEnd = new Vec2(7.0, 0),
            Parameters = new() { ["Имя системы"] = ("К1", null), ["Размер"] = ("⌀110", null) }
        };
        var seg2 = new ElementDescriptor
        {
            ElementId = 12,
            CategoryName = "OST_PipeCurves",
            SystemName = "К1",
            IsLinear = true,
            IsVertical = false,
            VisibleLengthMm = 3000,
            ModelAnchorPoint = new Vec3(13.0, 0, 0), // ~3962 mm away along same axis
            ScreenAnchorPoint = new Vec2(13.0, 0),
            ScreenLineStart = new Vec2(8.0, 0),
            ScreenLineEnd = new Vec2(18.0, 0),
            Parameters = new() { ["Имя системы"] = ("К1", null), ["Размер"] = ("⌀110", null) }
        };

        var groups = grouping.BuildGroups(new[] { seg1, seg2 }, rule);

        Assert.Single(groups);
        Assert.Single(groups[0].Elements); // Collinear split does NOT add a redundant second leader
        Assert.Equal(11, groups[0].PrimaryElement.ElementId);
    }

    [Fact]
    public void PlacementPlanner_SlidesAnchorAlongLongPipe_WhenMidpointIsBlocked()
    {
        var frame = new ViewCoordinateFrame(Vec3.Zero, new Vec3(1, 0, 0), new Vec3(0, 1, 0), new Vec3(0, 0, 1), 100);
        var planner = new PlacementPlanner(new ShelfSizingService());
        var resolver = new CollisionResolver();
        var profile = DefaultProfilesFactory.CreateVkSeweragePlanProfile();
        var pipeRule = profile.Rules.First(r => r.Id == "vk-sewer-horiz-pipes");

        var pipe = new ElementDescriptor
        {
            ElementId = 50,
            CategoryName = "OST_PipeCurves",
            IsLinear = true,
            IsVertical = false,
            VisibleLengthMm = 6000,
            ScreenAnchorPoint = new Vec2(0.0, 0.0),
            AlternativeScreenAnchors = new List<Vec2> { new(-5.0, 0.0), new(5.0, 0.0) },
            Parameters = new() { ["Имя системы"] = ("К1", null), ["Размер"] = ("⌀110", null) }
        };

        // Block the entire region around midpoint X=0
        resolver.AddObstacle(new ObstacleRect(999, ObstacleKind.ExistingTag,
            new Rect2D(-4.0, -4.0, 4.0, 4.0), "Busy junction at midpoint"));

        var group = new TagTargetGroup { Rule = pipeRule, PrimaryElement = pipe, Elements = new() { pipe } };
        var candidates = planner.BuildCandidates(group, ViewCategoryKind.Plan, frame, profile.Geometry);
        var res = resolver.Resolve(candidates, frame, profile.Geometry, null, false, pipe.ElementId);

        Assert.False(res.HasUnresolvedCollision);
        Assert.Equal(0, res.ChosenCandidate.ExtensionIteration); // Stays compact instead of stretching leader!
        Assert.NotEqual(0.0, res.ChosenCandidate.AnchorScreen.X);
    }

    [Fact]
    public void CollisionResolver_PrefersDownwardFreeSpace_OverCrossingAdjacentPipeUpward()
    {
        var frame = new ViewCoordinateFrame(Vec3.Zero, new Vec3(1, 0, 0), new Vec3(0, 1, 0), new Vec3(0, 0, 1), 100);
        var planner = new PlacementPlanner(new ShelfSizingService());
        var resolver = new CollisionResolver();
        var profile = DefaultProfilesFactory.CreateVkSeweragePlanProfile();
        var pipeRule = profile.Rules.First(r => r.Id == "vk-sewer-horiz-pipes");

        // Upper pipe K1 at Y = +1.3 ft (~400 mm above K1.1)
        var upperPipeBox = new Rect2D(-10.0, 1.1, 10.0, 1.5);
        resolver.AddObstacle(new ObstacleRect(10, ObstacleKind.ModelElement, upperPipeBox, "Труба К1"));

        // Lower pipe K1.1 at Y = 0.0
        var k11 = new ElementDescriptor
        {
            ElementId = 20,
            CategoryName = "OST_PipeCurves",
            IsLinear = true,
            IsVertical = false,
            VisibleLengthMm = 4000,
            ScreenAnchorPoint = new Vec2(0.0, 0.0),
            Parameters = new() { ["Имя системы"] = ("К1.1", null), ["Размер"] = ("⌀110", null) }
        };

        var group = new TagTargetGroup { Rule = pipeRule, PrimaryElement = k11, Elements = new() { k11 } };
        var candidates = planner.BuildCandidates(group, ViewCategoryKind.Plan, frame, profile.Geometry);
        var res = resolver.Resolve(candidates, frame, profile.Geometry, null, false, k11.ElementId);

        Assert.False(res.HasUnresolvedCollision);
        // Must go DOWN (RightDown) into free space instead of crossing upperPipeBox via RightUp!
        Assert.Equal(PlacementSector.RightDown, res.ChosenCandidate.Sector);
    }

    [Fact]
    public void SewerageAxo_OnePerRiserColumn_SelectsBottomSegment_And_SeparatesRLeftFromPmRight()
    {
        var axoProfile = DefaultProfilesFactory.CreateVkSewerageAxonometricProfile();
        var riserRule = axoProfile.Rules.First(r => r.Id == "axo-sewer-risers");
        var revRule = axoProfile.Rules.First(r => r.Id == "axo-sewer-revisions-fitting");
        var pmRule = axoProfile.Rules.First(r => r.Id == "axo-sewer-firecollars-acc");

        var grouping = new GroupingPlanner();
        var planner = new PlacementPlanner(new ShelfSizingService());
        var resolver = new CollisionResolver();
        var frame = new ViewCoordinateFrame(Vec3.Zero, new Vec3(1, 0, 0), new Vec3(0, 1, 0), new Vec3(0, 0, 1), 100);

        // 3 stacked segments of the same riser column at (X=0, Y=0, Z=0/10/20)
        var floor1 = new ElementDescriptor { ElementId = 1, SystemName = "К1", IsLinear = true, IsVertical = true, ModelAnchorPoint = new Vec3(0, 0, 1.5), ScreenAnchorPoint = new Vec2(0, 1.5) };
        var floor2 = new ElementDescriptor { ElementId = 2, SystemName = "К1", IsLinear = true, IsVertical = true, ModelAnchorPoint = new Vec3(0, 0, 11.5), ScreenAnchorPoint = new Vec2(0, 11.5) };
        var floor3 = new ElementDescriptor { ElementId = 3, SystemName = "К1", IsLinear = true, IsVertical = true, ModelAnchorPoint = new Vec3(0, 0, 21.5), ScreenAnchorPoint = new Vec2(0, 21.5) };
        var otherRiser = new ElementDescriptor { ElementId = 4, SystemName = "К1", IsLinear = true, IsVertical = true, ModelAnchorPoint = new Vec3(15.0, 0, 1.5), ScreenAnchorPoint = new Vec2(15, 1.5) };

        var riserGroups = grouping.BuildGroups(new[] { floor2, floor3, floor1, otherRiser }, riserRule);
        Assert.Equal(2, riserGroups.Count);
        Assert.Contains(riserGroups, g => g.PrimaryElement.ElementId == 1);
        Assert.Contains(riserGroups, g => g.PrimaryElement.ElementId == 4);

        // R prefers LeftUp, ПМ prefers RightDown on the same floor
        var revElem = new ElementDescriptor { ElementId = 10, ScreenAnchorPoint = new Vec2(0, 12.0), Parameters = new() { ["WM_Марка"] = ("R", null) } };
        var pmElem = new ElementDescriptor { ElementId = 11, ScreenAnchorPoint = new Vec2(0, 11.5), Parameters = new() { ["WM_Марка"] = ("ПМ", null) } };

        var revRes = resolver.Resolve(
            planner.BuildCandidates(new TagTargetGroup { Rule = revRule, PrimaryElement = revElem, Elements = new() { revElem } }, ViewCategoryKind.Axonometric3D, frame, axoProfile.Geometry),
            frame, axoProfile.Geometry, null, false, revElem.ElementId);
        resolver.RegisterPlacedTag(501, revRes.ChosenCandidate.TagBoxScreen, "R");
        resolver.AddPlacedTagSegments(revRes.ChosenCandidate);

        var pmRes = resolver.Resolve(
            planner.BuildCandidates(new TagTargetGroup { Rule = pmRule, PrimaryElement = pmElem, Elements = new() { pmElem } }, ViewCategoryKind.Axonometric3D, frame, axoProfile.Geometry),
            frame, axoProfile.Geometry, null, false, pmElem.ElementId);

        Assert.True(revRes.ChosenCandidate.IsLeftSide);
        Assert.False(pmRes.ChosenCandidate.IsLeftSide);
        Assert.False(pmRes.HasUnresolvedCollision);
    }

    [Fact]
    public void DefaultStore_ContainsAllDisciplinePlanAndAxonometryProfiles()
    {
        var store = DefaultProfilesFactory.CreateDefaultStore();
        var ids = store.Profiles.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Equal(8, store.Profiles.Count);
        Assert.Equal(8, ids.Count);

        var expectedNewIds = new[]
        {
            "plan-vk-water",
            "axo-vk-water",
            "plan-ov-vent",
            "axo-ov-vent",
            "plan-ov-heating",
            "axo-ov-heating"
        };

        foreach (var id in expectedNewIds)
        {
            var profile = store.Profiles.First(p => p.Id == id);
            Assert.NotEmpty(profile.Rules);
            Assert.All(profile.Rules.Where(r => r.HasLeader),
                r => Assert.Equal(LeaderEndConditionMode.Free, r.LeaderEndCondition));
        }

        // Verify legacy built-in names upgrade to "Раздел - Подраздел, Тип" format
        var legacyStore = new ProfileConfigurationStore
        {
            SchemaVersion = 8,
            Profiles = new List<TaggingProfile>
            {
                new() { Id = "plan-vk-sewerage", Name = "План (ВК — Канализация)" }
            }
        };
        ProfileSerializer.UpgradeStore(legacyStore);
        Assert.Equal("ВК - Канализация, План", legacyStore.Profiles.First(p => p.Id == "plan-vk-sewerage").Name);
    }

    [Fact]
    public void WaterAndHeatingAndVentProfiles_MatchDisciplineFilters_And_PreferOppositeRiserSides()
    {
        var filterEngine = new RuleFilterEngine();
        var planner = new PlacementPlanner(new ShelfSizingService());
        var frame = new ViewCoordinateFrame(Vec3.Zero, new Vec3(1, 0, 0), new Vec3(0, 1, 0), new Vec3(0, 0, 1), 100);

        // 1. Water plan separates T3/B1 from K1 sewerage
        var waterPlan = DefaultProfilesFactory.CreateVkWaterPlanProfile();
        var waterHoriz = waterPlan.Rules.First(r => r.Id == "vk-water-plan-horiz-pipes");
        var t3Pipe = new ElementDescriptor
        {
            ElementId = 1,
            CategoryName = "OST_PipeCurves",
            SystemName = "Т3 1",
            IsLinear = true,
            IsVertical = false,
            VisibleLengthMm = 2000,
            Parameters = new() { ["Имя системы"] = ("Т3 1", null), ["Размер"] = ("⌀20x2.8", null) }
        };
        var k1Pipe = new ElementDescriptor
        {
            ElementId = 2,
            CategoryName = "OST_PipeCurves",
            SystemName = "К1",
            IsLinear = true,
            IsVertical = false,
            VisibleLengthMm = 2000,
            Parameters = new() { ["Имя системы"] = ("К1", null), ["Размер"] = ("⌀110", null) }
        };
        Assert.True(filterEngine.Evaluate(t3Pipe, waterHoriz, true).IsMatch);
        Assert.False(filterEngine.Evaluate(k1Pipe, waterHoriz, true).IsMatch);

        // 2. Heating axo puts radiators right and valves left
        var heatAxo = DefaultProfilesFactory.CreateOvHeatingAxonometricProfile();
        var radRule = heatAxo.Rules.First(r => r.Id == "axo-heat-radiators");
        var valveRule = heatAxo.Rules.First(r => r.Id == "axo-heat-valves");
        var rad = new ElementDescriptor
        {
            ElementId = 3,
            CategoryName = "OST_MechanicalEquipment",
            FamilyName = "Радиатор_БР1-350",
            ScreenAnchorPoint = new Vec2(2, 10),
            Parameters = new() { ["ADSK_Марка"] = ("БР1-350 12 секц.", null) }
        };
        var valve = new ElementDescriptor
        {
            ElementId = 4,
            CategoryName = "OST_PipeAccessory",
            FamilyName = "Клапан балансировочный Н.О.",
            ScreenAnchorPoint = new Vec2(0, 10),
            Parameters = new() { ["WM_Марка"] = ("Н.О. Ду15", null) }
        };
        Assert.True(filterEngine.Evaluate(rad, radRule, true).IsMatch);
        Assert.True(filterEngine.Evaluate(valve, valveRule, true).IsMatch);

        var radCand = planner.BuildCandidates(new TagTargetGroup { Rule = radRule, PrimaryElement = rad, Elements = new() { rad } }, ViewCategoryKind.Axonometric3D, frame, heatAxo.Geometry).First();
        var valveCand = planner.BuildCandidates(new TagTargetGroup { Rule = valveRule, PrimaryElement = valve, Elements = new() { valve } }, ViewCategoryKind.Axonometric3D, frame, heatAxo.Geometry).First();
        Assert.False(radCand.IsLeftSide);
        Assert.True(valveCand.IsLeftSide);

        // 3. Ventilation axo uses OnePerRiserColumn for vertical shafts and Free leaders
        var ventAxo = DefaultProfilesFactory.CreateOvVentilationAxonometricProfile();
        var ventRiserRule = ventAxo.Rules.First(r => r.Id == "axo-vent-risers");
        Assert.Equal(DeduplicationMode.OnePerRiserColumn, ventRiserRule.DeduplicationMode);
    }

    [Fact]
    public void SewerageOutlet_AnchorsAtTerminalLowerEnd_And_TagNeverOverlapsOwnPipe()
    {
        var profile = DefaultProfilesFactory.CreateVkSeweragePlanProfile();
        var outletRule = profile.Rules.First(r => r.Id == "vk-sewer-outlets");
        var filter = new RuleFilterEngine();
        var planner = new PlacementPlanner(new ShelfSizingService());
        var resolver = new CollisionResolver();
        var frame = new ViewCoordinateFrame(Vec3.Zero, new Vec3(1, 0, 0), new Vec3(0, 1, 0), new Vec3(0, 0, 1), 100);

        var outletPipe = new ElementDescriptor
        {
            ElementId = 777,
            CategoryName = "OST_PipeCurves",
            SystemName = "К1",
            IsLinear = true,
            IsVertical = false,
            VisibleLengthMm = 3500,
            ScreenAnchorPoint = new Vec2(0.0, 0.0),
            HasUnconnectedLowerEnd = true,
            ModelTerminalEndPoint = new Vec3(6.0, 0.0, -2.0),
            ScreenTerminalEndPoint = new Vec2(6.0, 0.0),
            Parameters = new() { ["Имя системы"] = ("К1", null), ["Размер"] = ("⌀100", null) }
        };

        var closedPipe = new ElementDescriptor
        {
            ElementId = 778,
            CategoryName = "OST_PipeCurves",
            SystemName = "К1",
            IsLinear = true,
            IsVertical = false,
            VisibleLengthMm = 3500,
            ScreenAnchorPoint = new Vec2(0.0, -5.0),
            HasUnconnectedLowerEnd = false,
            Parameters = new() { ["Имя системы"] = ("К1", null), ["Размер"] = ("⌀100", null) }
        };

        Assert.True(filter.Evaluate(outletPipe, outletRule, true).IsMatch);
        Assert.False(filter.Evaluate(closedPipe, outletRule, true).IsMatch);

        var group = new TagTargetGroup { Rule = outletRule, PrimaryElement = outletPipe, Elements = new() { outletPipe } };
        var candidates = planner.BuildCandidates(group, ViewCategoryKind.Plan, frame, profile.Geometry);
        Assert.All(candidates, c => Assert.Equal(new Vec2(6.0, 0.0), c.AnchorScreen));

        // Add own pipe corridor obstacle and ensure tag box never overlaps own pipe
        var pipeBox = new Rect2D(-5.0, -0.4, 6.0, 0.4);
        resolver.AddObstacle(new ObstacleRect(outletPipe.ElementId, ObstacleKind.ModelElement, pipeBox, "Трубы"));
        var res = resolver.Resolve(candidates, frame, profile.Geometry, null, false, outletPipe.ElementId);
        Assert.False(res.HasUnresolvedCollision);
        Assert.False(res.ChosenCandidate.TagBoxScreen.Intersects(pipeBox));
    }

    [Fact]
    public void MultiLeaderGroup_MergesStaggeredParallelTwinPipes_And_LongCollinearTrunks()
    {
        var profile = DefaultProfilesFactory.CreateVkSeweragePlanProfile();
        var horizRule = profile.Rules.First(r => r.Id == "vk-sewer-horiz-pipes");
        var grouping = new GroupingPlanner();

        // Twin parallel К2Д-⌀32 pipes 200 mm apart laterally, whose midpoints are >1000 mm apart longitudinally
        var k2dLong = new ElementDescriptor
        {
            ElementId = 901,
            IsLinear = true,
            IsVertical = false,
            VisibleLengthMm = 6000,
            ModelAnchorPoint = new Vec3(10.0, 0.0, 0.0),
            ScreenAnchorPoint = new Vec2(10.0, 0.0),
            ScreenLineStart = new Vec2(0.0, 0.0),
            ScreenLineEnd = new Vec2(20.0, 0.0),
            Parameters = new() { ["Имя системы"] = ("К2Д", null), ["Размер"] = ("⌀32", null) }
        };
        var k2dShortTwin = new ElementDescriptor
        {
            ElementId = 902,
            IsLinear = true,
            IsVertical = false,
            VisibleLengthMm = 3600,
            ModelAnchorPoint = new Vec3(14.0, 0.65, 0.0),
            ScreenAnchorPoint = new Vec2(14.0, 0.65),
            ScreenLineStart = new Vec2(8.0, 0.65),
            ScreenLineEnd = new Vec2(20.0, 0.65),
            Parameters = new() { ["Имя системы"] = ("К2Д", null), ["Размер"] = ("⌀32", null) }
        };

        // Collinear split of the long К1 trunk 9 m apart (within 12 m merge threshold)
        var k1Part1 = new ElementDescriptor
        {
            ElementId = 903,
            IsLinear = true,
            IsVertical = false,
            VisibleLengthMm = 5000,
            ModelAnchorPoint = new Vec3(0.0, 5.0, 0.0),
            ScreenAnchorPoint = new Vec2(0.0, 5.0),
            ScreenLineStart = new Vec2(-8.0, 5.0),
            ScreenLineEnd = new Vec2(8.0, 5.0),
            Parameters = new() { ["Имя системы"] = ("К1", null), ["Размер"] = ("⌀110", null) }
        };
        var k1Part2 = new ElementDescriptor
        {
            ElementId = 904,
            IsLinear = true,
            IsVertical = false,
            VisibleLengthMm = 4000,
            ModelAnchorPoint = new Vec3(29.0, 5.0, 0.0),
            ScreenAnchorPoint = new Vec2(29.0, 5.0),
            ScreenLineStart = new Vec2(22.0, 5.0),
            ScreenLineEnd = new Vec2(36.0, 5.0),
            Parameters = new() { ["Имя системы"] = ("К1", null), ["Размер"] = ("⌀110", null) }
        };

        var groups = grouping.BuildGroups(new[] { k2dLong, k2dShortTwin, k1Part1, k1Part2 }, horizRule);

        // One multi-leader group for twin К2Д-⌀32 + one collapsed group for split К1 trunk
        Assert.Equal(2, groups.Count);
        Assert.Contains(groups, g => g.Elements.Count == 2 && g.PrimaryElement.ElementId == 901);
        Assert.Contains(groups, g => g.Elements.Count == 1 && g.PrimaryElement.ElementId == 903);
    }

    [Fact]
    public void SeweragePlan_Excludes_K2D_From_Risers_And_Lifts_And_Deduplicates_Riser_Columns()
    {
        var profile = DefaultProfilesFactory.CreateVkSeweragePlanProfile();
        var riserRule = profile.Rules.First(r => r.Id == "vk-sewer-risers");
        var liftRule = profile.Rules.First(r => r.Id == "vk-sewer-lifts");
        var filter = new RuleFilterEngine();
        var grouping = new GroupingPlanner();

        var k2dPumpStub = new ElementDescriptor
        {
            ElementId = 3166799,
            CategoryName = "OST_PipeCurves",
            IsLinear = true,
            IsVertical = true,
            VisibleLengthMm = 350,
            SystemName = "К2Д 3",
            Parameters = new()
            {
                ["Имя системы"] = ("К2Д 3", null),
                ["ADSK_Номер стояка"] = ("3", null),
                ["Размер"] = ("⌀42.3х3.2", null)
            }
        };
        var k2dPumpLongVertical = new ElementDescriptor
        {
            ElementId = 3166800,
            CategoryName = "OST_PipeCurves",
            IsLinear = true,
            IsVertical = true,
            VisibleLengthMm = 1800,
            SystemName = "К2Д 3",
            Parameters = new()
            {
                ["Имя системы"] = ("К2Д 3", null),
                ["ADSK_Номер стояка"] = ("", null),
                ["Размер"] = ("⌀32", null)
            }
        };
        var k1RiserUpper = new ElementDescriptor
        {
            ElementId = 1001,
            CategoryName = "OST_PipeCurves",
            IsLinear = true,
            IsVertical = true,
            VisibleLengthMm = 1500,
            SystemName = "К1 1",
            ModelAnchorPoint = new Vec3(10.0, 20.0, 3.0),
            ScreenAnchorPoint = new Vec2(10.0, 20.0),
            Parameters = new()
            {
                ["Имя системы"] = ("К1 1", null),
                ["ADSK_Номер стояка"] = ("1", null),
                ["Размер"] = ("⌀110", null)
            }
        };
        var k1RiserLowerSplit = new ElementDescriptor
        {
            ElementId = 1002,
            CategoryName = "OST_PipeCurves",
            IsLinear = true,
            IsVertical = true,
            VisibleLengthMm = 900,
            SystemName = "К1 1",
            ModelAnchorPoint = new Vec3(10.05, 20.02, 0.5),
            ScreenAnchorPoint = new Vec2(10.05, 20.02),
            Parameters = new()
            {
                ["Имя системы"] = ("К1 1", null),
                ["ADSK_Номер стояка"] = ("1", null),
                ["Размер"] = ("⌀110", null)
            }
        };

        Assert.False(filter.Evaluate(k2dPumpStub, riserRule, true).IsMatch);
        Assert.Equal(DeduplicationMode.OnePerRiserColumn, liftRule.DeduplicationMode);
        Assert.True(filter.Evaluate(k2dPumpLongVertical, liftRule, true).IsMatch);

        Assert.True(filter.Evaluate(k1RiserUpper, riserRule, true).IsMatch);
        Assert.True(filter.Evaluate(k1RiserLowerSplit, riserRule, true).IsMatch);

        // Two split segments at the same XY riser column must produce only 1 tag group
        var riserGroups = grouping.BuildGroups(new[] { k1RiserUpper, k1RiserLowerSplit }, riserRule);
        Assert.Single(riserGroups);
    }

    [Fact]
    public void SewerageOutlet_Prefers_RightDown_Before_Folding_Left()
    {
        var profile = DefaultProfilesFactory.CreateVkSeweragePlanProfile();
        var outletRule = profile.Rules.First(r => r.Id == "vk-sewer-outlets");
        var frame = new ViewCoordinateFrame(
            Vec3.Zero,
            new Vec3(1, 0, 0),
            new Vec3(0, 1, 0),
            new Vec3(0, 0, 1),
            100);
        var planner = new PlacementPlanner(new ShelfSizingService());

        var outletPipe = new ElementDescriptor
        {
            ElementId = 2001,
            CategoryName = "OST_PipeCurves",
            IsLinear = true,
            IsVertical = false,
            HasUnconnectedLowerEnd = true,
            VisibleLengthMm = 2000,
            ScreenAnchorPoint = new Vec2(10.0, 10.0),
            Parameters = new() { ["Имя системы"] = ("К1 1", null), ["Размер"] = ("⌀110", null) }
        };

        var group = new TagTargetGroup
        {
            Rule = outletRule,
            PrimaryElement = outletPipe,
            Elements = new List<ElementDescriptor> { outletPipe }
        };
        var candidates = planner.BuildCandidates(group, ViewCategoryKind.Plan, frame, profile.Geometry);

        var firstIterSectors = candidates
            .Where(c => c.ExtensionIteration == 0 && c.AnchorSlideRank == 0)
            .Select(c => c.Sector)
            .Distinct()
            .ToList();

        Assert.Equal(PlacementSector.RightUp, firstIterSectors[0]);
        Assert.Equal(PlacementSector.RightDown, firstIterSectors[1]);
    }

    [Fact]
    public void SchemaUpgrade_v13_To_v14_Updates_Risers_Lifts_Outlets()
    {
        var v13Store = DefaultProfilesFactory.CreateDefaultStore();
        v13Store.SchemaVersion = 13;
        var plan = v13Store.Profiles.First(p => p.Id == "plan-vk-sewerage");
        var risers = plan.Rules.First(r => r.Id == "vk-sewer-risers");
        risers.FilterConditions.SystemNamePattern = "^(К|K)";
        risers.DeduplicationMode = DeduplicationMode.EveryElement;

        ProfileSerializer.UpgradeStore(v13Store);

        Assert.Equal(DefaultProfilesFactory.CurrentSchemaVersion, v13Store.SchemaVersion);
        var upgradedRisers = plan.Rules.First(r => r.Id == "vk-sewer-risers");
        var upgradedOutlets = plan.Rules.First(r => r.Id == "vk-sewer-outlets");
        Assert.Equal(DeduplicationMode.OnePerRiserColumn, upgradedRisers.DeduplicationMode);
        Assert.Contains("2[ДдDd]", upgradedRisers.FilterConditions.SystemNamePattern);
        Assert.Equal(AutoShelfMode.ByTypeName, upgradedOutlets.AutoShelfMode);
        Assert.Equal(PlacementSector.RightDown, upgradedOutlets.PreferredSectors![1]);
    }

    [Fact]
    public void AxoSewerage_SlabElevationMark_Matches_VR_And_BT_With_Horizontal_Leader()
    {
        var profile = DefaultProfilesFactory.CreateVkSewerageAxonometricProfile();
        var slabRule = profile.Rules.First(r => r.Id == "axo-sewer-slab-elevations");
        var collarRule = profile.Rules.First(r => r.Id == "axo-sewer-firecollars-acc");
        var filter = new RuleFilterEngine();
        var planner = new PlacementPlanner(new ShelfSizingService());
        var frame = new ViewCoordinateFrame(
            Vec3.Zero,
            new Vec3(1, 0, 0),
            new Vec3(0, 1, 0),
            new Vec3(0, 0, 1),
            100);

        var slabCyrillic = new ElementDescriptor
        {
            ElementId = 7001,
            CategoryName = "OST_PipeAccessory",
            FamilyName = "ВР_Перекрытие",
            TypeName = "Перекрытие",
            ScreenAnchorPoint = new Vec2(10.0, 20.0)
        };
        var slabLatin = new ElementDescriptor
        {
            ElementId = 7002,
            CategoryName = "OST_PipeAccessory",
            FamilyName = "BT_Перекрытие",
            TypeName = "Перекрытие",
            ScreenAnchorPoint = new Vec2(10.0, 30.0)
        };
        var slabAlreadyTagged = new ElementDescriptor
        {
            ElementId = 7003,
            CategoryName = "OST_PipeAccessory",
            FamilyName = "ВР_Перекрытие",
            TypeName = "Перекрытие",
            ExistingTagFamiliesOnView = { "ВР_Марка_Арматуры трубопроводов_высотная отметка" }
        };

        Assert.True(filter.Evaluate(slabCyrillic, slabRule, true).IsMatch);
        Assert.True(filter.Evaluate(slabLatin, slabRule, true).IsMatch);
        Assert.False(filter.Evaluate(slabCyrillic, collarRule, true).IsMatch);
        Assert.Equal(SkipReason.AlreadyTagged, filter.Evaluate(slabAlreadyTagged, slabRule, true).SkipReason);

        var group = new TagTargetGroup
        {
            Rule = slabRule,
            PrimaryElement = slabCyrillic,
            Elements = new List<ElementDescriptor> { slabCyrillic }
        };
        var first = planner.BuildCandidates(group, ViewCategoryKind.Axonometric3D, frame, profile.Geometry)[0];
        Assert.Equal(slabCyrillic.ScreenAnchorPoint.Y, first.ElbowScreen.Y, precision: 6);
        Assert.True(first.ElbowScreen.X > slabCyrillic.ScreenAnchorPoint.X);
    }

    [Fact]
    public void SewerageShelfSizing_Calibrates_Tight_Step5_Lengths_And_Excludes_K2D_By_Abbreviation()
    {
        var profile = DefaultProfilesFactory.CreateVkSeweragePlanProfile();
        var riserRule = profile.Rules.First(r => r.Id == "vk-sewer-risers");
        var outletRule = profile.Rules.First(r => r.Id == "vk-sewer-outlets");
        var horizRule = profile.Rules.First(r => r.Id == "vk-sewer-horiz-pipes");
        var equipRule = profile.Rules.First(r => r.Id == "vk-sewer-equipment");
        var shelf = new ShelfSizingService();
        var filter = new RuleFilterEngine();
        var grouping = new GroupingPlanner();

        // Even if Revit system name is generic ("К1 11"), Сокращение для системы="К2Д" must block vk-sewer-risers
        var k2dPumpByAbbr = new ElementDescriptor
        {
            ElementId = 3169340,
            CategoryName = "OST_PipeCurves",
            IsLinear = true,
            IsVertical = true,
            SystemName = "К1 11",
            Parameters = new()
            {
                ["Имя системы"] = ("К1 11", null),
                ["Сокращение для системы"] = ("К2Д", "К2Д"),
                ["ADSK_Номер стояка"] = ("3", null)
            }
        };
        Assert.False(filter.Evaluate(k2dPumpByAbbr, riserRule, true).IsMatch);

        // Gravity riser with wall thickness "⌀110х2.7" needs 15 mm shelf (not cramped 10 mm)
        var gravityRiser = new ElementDescriptor
        {
            ElementId = 2985804,
            CategoryName = "OST_PipeCurves",
            IsLinear = true,
            IsVertical = true,
            Parameters = new()
            {
                ["Сокращение для системы"] = ("К1", "К1"),
                ["Имя системы"] = ("К1 2", null),
                ["ADSK_Номер стояка"] = ("2", null),
                ["Внешний диаметр"] = ("110 мм", null),
                ["Толщина стенки"] = ("2.7 мм", null)
            }
        };
        Assert.Equal("Ст К1-2\n⌀110х2.7", shelf.BuildPreviewText(gravityRiser, riserRule));
        Assert.Equal(15.0, shelf.ComputeTargetStep5ShelfSheetMm(gravityRiser, riserRule));

        // Short horizontal K2D-⌀32 gets 10 mm shelf (not oversized 15 mm) and merges twin pump runs by abbreviation
        var k2dRunA = new ElementDescriptor
        {
            ElementId = 3166785,
            CategoryName = "OST_PipeCurves",
            IsLinear = true,
            IsVertical = false,
            VisibleLengthMm = 3200,
            ModelAnchorPoint = new Vec3(10.0, 0.0, 0.0),
            ScreenAnchorPoint = new Vec2(10.0, 0.0),
            ScreenLineStart = new Vec2(4.0, 0.0),
            ScreenLineEnd = new Vec2(16.0, 0.0),
            Parameters = new()
            {
                ["Имя системы"] = ("К2Д 1", null),
                ["Сокращение для системы"] = ("К2Д", "К2Д"),
                ["Размер"] = ("⌀32", null)
            }
        };
        var k2dRunB = new ElementDescriptor
        {
            ElementId = 3166789,
            CategoryName = "OST_PipeCurves",
            IsLinear = true,
            IsVertical = false,
            VisibleLengthMm = 3200,
            ModelAnchorPoint = new Vec3(10.0, 0.8, 0.0),
            ScreenAnchorPoint = new Vec2(10.0, 0.8),
            ScreenLineStart = new Vec2(4.0, 0.8),
            ScreenLineEnd = new Vec2(16.0, 0.8),
            Parameters = new()
            {
                ["Имя системы"] = ("К2Д 2", null),
                ["Сокращение для системы"] = ("К2Д", "К2Д"),
                ["Размер"] = ("⌀32", null)
            }
        };
        Assert.Equal("К2Д-⌀32", shelf.BuildPreviewText(k2dRunA, horizRule));
        Assert.Equal(10.0, shelf.ComputeTargetStep5ShelfSheetMm(k2dRunA, horizRule));
        var mergedTwin = grouping.BuildGroups(new[] { k2dRunA, k2dRunB }, horizRule);
        Assert.Single(mergedTwin);
        Assert.Equal(2, mergedTwin[0].Elements.Count);

        // Outlet tag compacts from fixed ~30 mm to ~15..20 mm
        var outlet = new ElementDescriptor
        {
            ElementId = 3145377,
            CategoryName = "OST_PipeCurves",
            Parameters = new()
            {
                ["Сокращение для системы"] = ("К1.1", "К1.1"),
                ["Имя системы"] = ("К1.1 2", null),
                ["Размер"] = ("⌀100", null)
            }
        };
        Assert.Equal("Выпуск К1.1-2\n⌀100", shelf.BuildPreviewText(outlet, outletRule));
        Assert.Equal(15.0, shelf.ComputeTargetStep5ShelfSheetMm(outlet, outletRule));

        // Equipment Wilo pump fits within 45..50 mm instead of oversized 55 mm
        var wiloPump = new ElementDescriptor
        {
            ElementId = 3166779,
            CategoryName = "OST_MechanicalEquipment",
            Parameters = new()
            {
                ["ADSK_Наименование"] = ("Дренажные насосы Wilo DRAIN TMT 32M113/7,5Ci", null)
            }
        };
        Assert.True(shelf.ComputeTargetStep5ShelfSheetMm(wiloPump, equipRule) <= 50.0);
    }

    [Fact]
    public void ContinuousPipeCurveSegments_Block_Leader_From_Crossing_Vertical_Trunks()
    {
        var profile = DefaultProfilesFactory.CreateVkSeweragePlanProfile();
        var riserRule = profile.Rules.First(r => r.Id == "vk-sewer-risers");
        var frame = new ViewCoordinateFrame(
            Vec3.Zero,
            new Vec3(1, 0, 0),
            new Vec3(0, 1, 0),
            new Vec3(0, 0, 1),
            100);
        var planner = new PlacementPlanner(new ShelfSizingService());
        var resolver = new CollisionResolver();

        double Sheet(double mm) => frame.SheetMmToModelFeet(mm);

        // Two long vertical pipes on the left (90 mm tall on sheet — previously had 2.6 mm sample gaps!)
        resolver.AddModelCurveSegment(new ModelCurveObstacle(
            501,
            new Segment2D(new Vec2(Sheet(6391.0), Sheet(4870.0)), new Vec2(Sheet(6391.0), Sheet(4962.0))),
            Sheet(0.9),
            "Трубы"));
        resolver.AddModelCurveSegment(new ModelCurveObstacle(
            502,
            new Segment2D(new Vec2(Sheet(6394.0), Sheet(4870.0)), new Vec2(Sheet(6394.0), Sheet(4960.0))),
            Sheet(0.9),
            "Трубы"));

        // Occupied 45-deg RightUp and RightDown boxes in front of the cluster
        resolver.RegisterPlacedTag(601, new Rect2D(Sheet(6403.3), Sheet(4961.7), Sheet(6418.3), Sheet(4971.7)), "Ст К1.1-1");
        resolver.RegisterPlacedTag(602, new Rect2D(Sheet(6404.6), Sheet(4947.4), Sheet(6416.1), Sheet(4957.4)), "Ст К1-2");
        resolver.AddPlacedLeader(new Vec2(Sheet(6399.4), Sheet(4962.8)), new Vec2(Sheet(6403.3), Sheet(4966.7)));
        resolver.AddPlacedLeader(new Vec2(Sheet(6399.5), Sheet(4959.8)), new Vec2(Sheet(6404.6), Sheet(4952.4)));

        var clusteredRiser = new ElementDescriptor
        {
            ElementId = 2989800,
            CategoryName = "OST_PipeCurves",
            IsLinear = true,
            IsVertical = true,
            ScreenAnchorPoint = new Vec2(Sheet(6404.0), Sheet(4959.8)),
            Parameters = new()
            {
                ["Сокращение для системы"] = ("К1", "К1"),
                ["ADSK_Номер стояка"] = ("3", null),
                ["Внешний диаметр"] = ("110 мм", null),
                ["Толщина стенки"] = ("2.7 мм", null)
            }
        };

        var group = new TagTargetGroup
        {
            Rule = riserRule,
            PrimaryElement = clusteredRiser,
            Elements = new List<ElementDescriptor> { clusteredRiser }
        };
        var candidates = planner.BuildCandidates(group, ViewCategoryKind.Plan, frame, profile.Geometry);
        var resolution = resolver.Resolve(candidates, frame, profile.Geometry, null, false, clusteredRiser.ElementId);

        // Must NOT dive into LeftDown across both vertical trunks 501/502 (picks 0-crossing fan angle above/right instead)
        Assert.NotEqual(PlacementSector.LeftDown, resolution.ChosenCandidate.Sector);
        Assert.True(resolution.ChosenCandidate.ElbowScreen.Y >= Sheet(4959.8));
        Assert.False(resolution.HasUnresolvedCollision);
    }

    [Fact]
    public void AxoSewerage_RoofDrains_Use_ShortName_Tag_Without_Double_Tagging()
    {
        var profile = DefaultProfilesFactory.CreateVkSewerageAxonometricProfile();
        var roofDrainRule = profile.Rules.First(r => r.Id == "axo-sewer-roof-drains");
        var equipRule = profile.Rules.First(r => r.Id == "axo-sewer-equipment");
        var filter = new RuleFilterEngine();
        var shelf = new ShelfSizingService();

        var roofDrain = new ElementDescriptor
        {
            ElementId = 8001,
            CategoryName = "OST_MechanicalEquipment",
            FamilyName = "ADSK_Воронка водосточная с электрообогревом",
            TypeName = "DN110_С прижимным фланцем_Q=8_Lпат=102",
            Parameters = new()
            {
                ["ADSK_Наименование краткое"] = (null, "Кровельная воронка"),
                ["ADSK_Наименование"] = (null, "Воронка водосточная с электрообогревом DN110")
            }
        };

        var drainPump = new ElementDescriptor
        {
            ElementId = 8002,
            CategoryName = "OST_MechanicalEquipment",
            FamilyName = "Wilo DRAIN",
            Parameters = new()
            {
                ["ADSK_Наименование"] = ("Дренажные насосы Wilo DRAIN TMT 32M113/7,5Ci", null)
            }
        };

        Assert.True(filter.Evaluate(roofDrain, roofDrainRule, true).IsMatch);
        Assert.False(filter.Evaluate(roofDrain, equipRule, true).IsMatch);
        Assert.False(filter.Evaluate(drainPump, roofDrainRule, true).IsMatch);
        Assert.True(filter.Evaluate(drainPump, equipRule, true).IsMatch);

        Assert.Equal("Кровельная воронка", shelf.BuildPreviewText(roofDrain, roofDrainRule));
        Assert.StartsWith("ADSK_Наименование краткое_", roofDrainRule.TagTypeName);
    }

    [Fact]
    public void SewerageOutlets_PlanAndAxo_Use_VR_BP_Family_For_Outlet_And_Elevation()
    {
        var plan = DefaultProfilesFactory.CreateVkSeweragePlanProfile();
        var axo = DefaultProfilesFactory.CreateVkSewerageAxonometricProfile();

        var planOutlet = plan.Rules.First(r => r.Id == "vk-sewer-outlets");
        var planElev = plan.Rules.First(r => r.Id == "vk-sewer-outlet-elevations");
        var axoOutlet = axo.Rules.First(r => r.Id == "axo-sewer-outlets");
        var axoElev = axo.Rules.First(r => r.Id == "axo-sewer-outlet-elevations");

        foreach (var r in new[] { planOutlet, planElev, axoOutlet, axoElev })
        {
            Assert.Contains("ВР_Марка_Трубы_Сокращение для системы", r.TagFamilyName);
            Assert.Contains("BP_Марка_Трубы_Сокращение для системы", r.TagFamilyName);
            Assert.True(r.AnchorAtTerminalEnd);
        }

        Assert.Equal("Выпуск_Сокращение_Номер выпуска_Диаметр", planOutlet.TagTypeName);
        Assert.Equal("Выпуск_Сокращение_Номер выпуска_Диаметр", axoOutlet.TagTypeName);
        Assert.Equal("Выпуск_на отметке", planElev.TagTypeName);
        Assert.Equal("Выпуск_на отметке", axoElev.TagTypeName);
    }

    [Fact]
    public void AxoSewerage_AirValves_Use_ADSK_Naimenovanie_Without_Valves_Overlap()
    {
        var axo = DefaultProfilesFactory.CreateVkSewerageAxonometricProfile();
        var airValveRule = axo.Rules.First(r => r.Id == "axo-sewer-air-valves");
        var valveRule = axo.Rules.First(r => r.Id == "axo-sewer-valves");
        var filter = new RuleFilterEngine();
        var shelf = new ShelfSizingService();

        var airValve = new ElementDescriptor
        {
            ElementId = 9001,
            CategoryName = "OST_PipeAccessory",
            FamilyName = "ADSK_Воздушный клапан канализационный",
            TypeName = "Воздушный клапан Ø110",
            Parameters = new()
            {
                ["ADSK_Наименование"] = (null, "Воздушный клапан Ø110"),
                ["WM_Марка"] = (null, "ВК")
            }
        };

        var checkValve = new ElementDescriptor
        {
            ElementId = 9002,
            CategoryName = "OST_PipeAccessory",
            FamilyName = "ADSK_Клапан обратный пружинный",
            Parameters = new()
            {
                ["WM_Марка"] = (null, "О.К.")
            }
        };

        Assert.True(filter.Evaluate(airValve, airValveRule, true).IsMatch);
        Assert.False(filter.Evaluate(airValve, valveRule, true).IsMatch);
        Assert.False(filter.Evaluate(checkValve, airValveRule, true).IsMatch);
        Assert.True(filter.Evaluate(checkValve, valveRule, true).IsMatch);

        Assert.Equal("ADSK_M_Арматура трубопроводов", airValveRule.TagFamilyName);
        Assert.StartsWith("ADSK_Наименование_", airValveRule.TagTypeName);
        Assert.Equal("Воздушный клапан Ø110", shelf.BuildPreviewText(airValve, airValveRule));
    }

    [Fact]
    public void TaggingRunReport_Tracks_CreatedTags_And_RuleSummaries()
    {
        var report = new TaggingRunReport { ProfileName = "ВК - Канализация, План" };
        report.AutoCreatedTagTypes.Add("ADSK_M_Трубы_Сокращение для системы: Полка 15");
        report.CreatedTags.Add(new CreatedTagInfo
        {
            ViewId = 3607744,
            TagId = 555001,
            ElementIds = { 3166001 },
            RuleId = "vk-sewer-horizontal",
            PreviewText = "К1-⌀110",
            Sector = "RightUp",
            IsAutoCreatedShelfType = true
        });
        report.RuleSummaries.Add(new RuleExecutionSummary
        {
            RuleId = "vk-sewer-horizontal",
            RuleName = "Горизонтальные трубы",
            MatchedElements = 12,
            TagsCreated = 8,
            SkippedFilteredOut = 40
        });

        Assert.Equal(typeof(TaggingRunReport).Assembly.GetName().Version!.ToString(3), report.PluginVersion);
        Assert.Single(report.CreatedTags);
        Assert.Single(report.RuleSummaries);
        Assert.Single(report.AutoCreatedTagTypes);
    }
}
