using BotPlus.RT.Tags.Core.Models;
using BotPlus.RT.Tags.Core.Services;
using Xunit;

namespace BotPlus.RT.Tags.Tests;

public sealed class RuleFilterEngineTests
{
    private readonly RuleFilterEngine _sut = new();

    [Fact]
    public void Evaluate_RejectsMissingOrQuestionMarkParameters()
    {
        var rule = new TaggingRule
        {
            Category = "OST_LightingFixtures",
            TagFamilyName = "ADSK_Марка_Светильники",
            FilterConditions = new FilterConditions
            {
                RequiredParameters = new List<ParameterRequirement>
                {
                    new() { ParameterName = "Имя панели", Scope = ParameterScope.InstanceOnly },
                    new() { ParameterName = "ADSK_Марка", Scope = ParameterScope.InstanceOrType }
                }
            }
        };

        var missing = new ElementDescriptor
        {
            ElementId = 1,
            CategoryName = "OST_LightingFixtures",
            Parameters = new() { ["ADSK_Марка"] = (null, "СВ-1") }
        };

        var question = new ElementDescriptor
        {
            ElementId = 2,
            CategoryName = "OST_LightingFixtures",
            Parameters = new()
            {
                ["Имя панели"] = ("?", null),
                ["ADSK_Марка"] = (null, "СВ-1")
            }
        };

        var valid = new ElementDescriptor
        {
            ElementId = 3,
            CategoryName = "OST_LightingFixtures",
            Parameters = new()
            {
                ["Имя панели"] = ("ЩО-1", null),
                ["ADSK_Марка"] = (null, "СВ-1")
            }
        };

        Assert.Equal(SkipReason.MissingRequiredParameter, _sut.Evaluate(missing, rule, true).SkipReason);
        Assert.Equal(SkipReason.EmptyRequiredParameter, _sut.Evaluate(question, rule, true).SkipReason);
        Assert.True(_sut.Evaluate(valid, rule, true).IsMatch);
    }

    [Fact]
    public void Evaluate_DistinguishesCurtainWalls_StructuralFloors_AndNestedComponents()
    {
        var curtainRule = new TaggingRule
        {
            Category = "OST_Walls",
            FilterConditions = new FilterConditions { WallKind = WallKindFilter.ExcludeCurtain }
        };
        var curtainWall = new ElementDescriptor { CategoryName = "OST_Walls", IsCurtainWall = true };
        var basicWall = new ElementDescriptor { CategoryName = "OST_Walls", IsCurtainWall = false };

        Assert.False(_sut.Evaluate(curtainWall, curtainRule, true).IsMatch);
        Assert.True(_sut.Evaluate(basicWall, curtainRule, true).IsMatch);

        var finishFloorRule = new TaggingRule
        {
            Category = "OST_Floors",
            FilterConditions = new FilterConditions { FloorFunction = FloorFunctionFilter.FinishOrNonStructuralOnly }
        };
        var slab = new ElementDescriptor { CategoryName = "OST_Floors", IsStructuralFloor = true };
        var finish = new ElementDescriptor { CategoryName = "OST_Floors", IsStructuralFloor = false };

        Assert.False(_sut.Evaluate(slab, finishFloorRule, true).IsMatch);
        Assert.True(_sut.Evaluate(finish, finishFloorRule, true).IsMatch);

        var nestedRule = new TaggingRule
        {
            Category = "OST_Windows",
            NestedMode = NestedElementMode.OnlyNested
        };
        var window = new ElementDescriptor { CategoryName = "OST_Windows", IsNested = false };
        var sill = new ElementDescriptor { CategoryName = "OST_Windows", IsNested = true };

        Assert.False(_sut.Evaluate(window, nestedRule, true).IsMatch);
        Assert.True(_sut.Evaluate(sill, nestedRule, true).IsMatch);
    }

    [Fact]
    public void Evaluate_SkipsAlreadyTaggedBySameFamily_AndTooShortSegments()
    {
        var rule = new TaggingRule
        {
            Category = "OST_PipeCurves",
            TagFamilyName = "ADSK_Марка_Трубы",
            FilterConditions = new FilterConditions { MinSegmentLengthMm = 400 }
        };

        var shortPipe = new ElementDescriptor
        {
            CategoryName = "OST_PipeCurves",
            IsLinear = true,
            VisibleLengthMm = 250
        };
        var taggedPipe = new ElementDescriptor
        {
            CategoryName = "OST_PipeCurves",
            IsLinear = true,
            VisibleLengthMm = 1200,
            ExistingTagFamiliesOnView = new(StringComparer.OrdinalIgnoreCase) { "ADSK_Марка_Трубы" }
        };

        Assert.Equal(SkipReason.TooShortSegment, _sut.Evaluate(shortPipe, rule, true).SkipReason);
        Assert.Equal(SkipReason.AlreadyTagged, _sut.Evaluate(taggedPipe, rule, true).SkipReason);
    }
}
