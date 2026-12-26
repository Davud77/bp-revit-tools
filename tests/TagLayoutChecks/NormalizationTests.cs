using BotPlus.RT.Tags.Core.Geometry;
using BotPlus.RT.Tags.Core.Models;
using BotPlus.RT.Tags.Core.Services;
using Xunit;

namespace BotPlus.RT.Tags.Tests;

public class NormalizationTests
{
    [Theory]
    [InlineData(15, -8.5, -12, -2)]
    [InlineData(20, -11, -14, -2)]
    [InlineData(15, 8.5, 11.5, 16)]
    [InlineData(20, 11, 14, 21)]
    [InlineData(25, 13.5, 25.2, 26)]
    public void AxonometricPipeShelfStartsAtInsertionPoint(double width, double old, double end, double expected)
    {
        const string family = "ADSK_M_Трубы_Сокращение для системы";
        var head = new Vec2(0, 0);
        var box = TagNormalization.ShelfBounds(new Rect2D(-width, -3, width, 3), head, width, family);
        Assert.Equal(0, box.MinX);
        Assert.Equal(width, box.MaxX);
        var result = TagNormalization.ShelfElbow(new Vec2(old, 0), head, box, end, 1);
        Assert.Equal(new Vec2(expected, 0), result);
        Assert.Equal(result, TagNormalization.ShelfElbow(result, head, box, end, 1));
    }

    [Fact]
    public void RealLineTakesPrecedenceAndRadiatorRemainsCentered()
    {
        var head = new Vec2(0, 0);
        var measured = new Rect2D(0, -4, 33, 4);
        var equipment = TagNormalization.ShelfBounds(measured, head, 30, "ADSK_M_Оборудование");
        Assert.Equal(-15, equipment.MinX);
        Assert.Equal(15, equipment.MaxX);
        var mirrored = TagNormalization.ShelfBounds(measured, head, 20, "ADSK_M_Трубы_Сокращение для системы", -20);
        Assert.Equal(-20, mirrored.MinX);
        Assert.Equal(0, mirrored.MaxX);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BothBranchesExitAtOuterEdges(bool left)
    {
        var candidate = new PlacementCandidate
        {
            AnchorScreen = new Vec2(4, 3), ElbowScreen = new Vec2(7, 9), HeadScreen = new Vec2(0, 0),
            TagBoxScreen = new Rect2D(-10, -3, 10, 3), IsLeftSide = left, Sector = default, ExtensionIteration = 0
        };
        var shelf = TagNormalization.ShelfBounds(candidate.TagBoxScreen, candidate.HeadScreen, 20, "ADSK_M_Трубы_Сокращение для системы");
        var aligned = TagNormalization.AlignShelf(candidate, candidate.HeadScreen, shelf, 1);
        Assert.Equal(aligned.HeadScreen.X, aligned.TagBoxScreen.MinX);
        Assert.Equal(new Vec2(aligned.TagBoxScreen.MinX - 1, 9), aligned.BranchElbow(-100));
        Assert.Equal(new Vec2(aligned.TagBoxScreen.MaxX + 1, 9), aligned.BranchElbow(100));
        Assert.Equal(aligned.ElbowScreen, aligned.BranchElbow(left ? 100 : -100));
    }

    [Theory]
    [InlineData(10.38838594, 13.30293694, 16)]
    [InlineData(10.38838594, 1, -1)]
    [InlineData(2, 14, 16)]
    [InlineData(15, 20, 16)]
    [InlineData(-0.4, -2, -0.4)]
    [InlineData(17, 18, 17)]
    [InlineData(23, 18, 17)]
    [InlineData(17.01, 18, 17)]
    [InlineData(16.5, 18, 16.5)]
    public void RiserKneeOutsideShelf(double knee, double pipe, double expected)
    {
        foreach (var scale in new[] { 1, 50, 100, 200 })
        {
            var mm = UnitConvert.MmToFeet(scale);
            var head = new Vec2(-423.5, 10);
            var box = new Rect2D(head.X - 0.1 * mm, 9, head.X + 15.1 * mm, 11);
            var shelf = TagNormalization.ShelfBounds(box, head, 15 * mm);
            Vec2 Fix(Vec2 old) => TagNormalization.ShelfElbow(old, head, shelf, head.X + pipe * mm, mm);
            var result = Fix(new Vec2(head.X + knee * mm, head.Y));
            Assert.Equal(expected, (result.X - head.X) / mm, 8);
            Assert.Equal(head.Y, result.Y);
            Assert.Equal(result, Fix(result));
        }
    }

    [Fact]
    public void ShelfOriginMayBeInCenterOrAtRight()
    {
        var box = new Rect2D(-10, -3, 10, 3);
        foreach (var x in new[] { -10, 0, 10 })
            Assert.Equal(box, TagNormalization.ShelfBounds(box, new Vec2(x, 0), 20));
    }

    [Theory]
    [InlineData(20, null)]
    [InlineData(30, 27.5)]
    [InlineData(25, 23.8)]
    public void BothObliqueEquipmentSizingPathsConvergeOnSameType(int current, double? projected)
    {
        var target = TagNormalization.LabelShelfMm("9 секций, 1350 Вт", 2.5, projected, true);
        Assert.Equal(25, target);
        Assert.Equal("ADSK_Марка_25", TagNormalization.TypeName($"ADSK_Марка_{current}", target));
        Assert.Equal(30, TagNormalization.LabelShelfMm("9 секций, 1350 Вт", 2.5, 27.5, false));
    }

    [Fact]
    public void RadiatorLabelMeasurementOverridesCharacterEstimate()
    {
        const string text = "9 секций, 1350 Вт";
        Assert.Equal(20d, new TagNormalization().TargetMm(text));
        Assert.Equal(25d, TagNormalization.ShelfForWidth(23.9));
        Assert.Equal(25d, TagNormalization.ShelfForWidth(24));
        Assert.Equal(30d, TagNormalization.ShelfForWidth(24.1));
        Assert.Equal("ADSK_Марка_25", TagNormalization.TypeName("ADSK_Марка_20", 25));
    }

    [Fact]
    public void PipeTagExcludesLeaderAndKeepsShortHorizontalSegments()
    {
        var head = Vec2.Zero;
        var width = new ShelfSizingService().EstimateTextWidthSheetMm("Т11");
        var isolated = new Rect2D(-2.05, -1.25, 2.05, 1.25);
        var elbow = new Vec2(10.595568, 0);
        Assert.Equal(isolated, TagNormalization.TextOnlyBounds(isolated, head, width));
        Assert.Equal(new Vec2(4.05, 0), TagNormalization.HorizontalElbow(elbow, head, isolated, TagNormalization.MaxElbowLengthMm));
        var inflated = new Rect2D(-2.05, -4.25, 14.84, 1.25);
        var corrected = TagNormalization.TextOnlyBounds(inflated, head, width);
        Assert.True(TagNormalization.HorizontalElbow(elbow, head, corrected, TagNormalization.MaxElbowLengthMm).X <= 4.05);
        var shortElbow = new Vec2(3, 0);
        Assert.Equal(shortElbow, TagNormalization.HorizontalElbow(shortElbow, head, corrected, TagNormalization.MaxElbowLengthMm));
    }

    [Theory]
    [InlineData(-11, 2, -11)]
    [InlineData(12, 2, 12)]
    [InlineData(12.01, 2, 12)]
    [InlineData(25, 2, 12)]
    [InlineData(-30, 2, -12)]
    [InlineData(11, -9, 11)]
    [InlineData(-22, 7, -12)]
    [InlineData(0, 17, 12)]
    [InlineData(-4, 17, -12)]
    public void ElbowStaysHorizontalAndWithinTwoSheetMillimeters(double x, double y, double expected)
    {
        foreach (var scale in new[] { 1, 50, 100, 200 })
        {
            var frame = new ViewCoordinateFrame(new(0,0,0), new(1,0,0), new(0,0,1), new(0,-1,0), scale);
            var mm = frame.SheetMmToModelFeet(1);
            var head = new Vec2(0, 2 * mm);
            var box = new Rect2D(-10 * mm, 0, 10 * mm, 4 * mm);
            Vec2 Fix(Vec2 point) => TagNormalization.HorizontalElbow(point, head, box, TagNormalization.MaxElbowLengthMm * mm);
            var original = new Vec2(x * mm, y * mm);
            var result = Fix(original);
            Assert.Equal(expected, result.X / mm, 8);
            Assert.Equal(head.Y, result.Y);
            Assert.Equal(result, Fix(result));
            if (y == 2 && Math.Abs(x) <= 12) Assert.Equal(original, result);
        }
    }

    [Theory]
    [InlineData(false, false, "Другой", true)]
    [InlineData(true, false, "Другой", true)]
    [InlineData(true, false, "ВР", false)]
    [InlineData(false, true, "Другой", false)]
    [InlineData(false, true, null, true)]
    public void ExistingMarkModes(bool same, bool any, string? family, bool expected)
    {
        var element = new ElementDescriptor { CategoryName = "OST_PipeCurves" };
        if (family != null) element.ExistingTagFamiliesOnView.Add(family);
        var rule = new TaggingRule { TagFamilyName = "ADSK|ВР" };
        var result = new RuleFilterEngine().Evaluate(element, rule, same, any);
        Assert.Equal(expected, result.IsMatch);
        if (!expected) Assert.Equal(SkipReason.AlreadyTagged, result.SkipReason);
    }

    [Fact]
    public void SkipModeSurvivesProfileExport()
    {
        var serializer = new ProfileSerializer();
        var profile = new TaggingProfile { SkipAlreadyTaggedByAnyFamily = true, SkipAlreadyTaggedBySameFamily = false };
        var restored = serializer.ImportProfileFromJson(serializer.ExportProfileToJson(profile));
        Assert.True(restored.SkipAlreadyTaggedByAnyFamily);
        Assert.False(restored.SkipAlreadyTaggedBySameFamily);
    }

    [Fact]
    public void SizeUsesLongestLineAndRejectsUnknownText()
    {
        var policy = new TagNormalization();
        Assert.Null(policy.TargetMm("К1-?"));
        Assert.Null(policy.TargetMm(" "));
        Assert.Equal(5d, policy.TargetMm("ПМ"));
        var width = policy.TargetMm("Вентилятор канальный")!.Value;
        Assert.Equal(width, policy.TargetMm("Вентилятор канальный\nВ1"));
        Assert.Equal(0d, width % 5);
    }

    [Theory]
    [InlineData("АААА", 2, 5)]
    [InlineData("АААА", 2.5, 10)]
    [InlineData("АААААААА", 2.5, 15)]
    [InlineData("АААААААА\nАА", 2.25, 10)]
    public void AddsOneMillimeterBeforeRounding(string text, double font, double expected) =>
        Assert.Equal(expected, new TagNormalization().TargetMm(text, font));

    [Theory]
    [InlineData("25", "15")]
    [InlineData("Марка", "Марка_15")]
    [InlineData("Слева_20", "Слева_15")]
    [InlineData("Справа Полка 10 мм", "Справа Полка 15 мм")]
    public void NewTypePreservesSeries(string original, string expected)
    {
        Assert.Equal(expected, TagNormalization.TypeName(original, 15));
        Assert.Equal(15d, TagNormalization.EncodedLength(expected));
        Assert.Equal(expected, TagNormalization.TypeName(expected, 15));
    }
}
