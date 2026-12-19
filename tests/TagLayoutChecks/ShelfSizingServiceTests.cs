using BotPlus.RT.Tags.Core.Models;
using BotPlus.RT.Tags.Core.Services;
using Xunit;

namespace BotPlus.RT.Tags.Tests;

public sealed class ShelfSizingServiceTests
{
    private readonly ShelfSizingService _sut = new();

    [Theory]
    [InlineData("Размер / Расход / Скорость_15", 15.0)]
    [InlineData("Имя системы / Размер_10", 10.0)]
    [InlineData("ADSK_Наименование_85", 85.0)]
    [InlineData("Имя системы_Диаметр_Толщина стенки_20", 20.0)]
    [InlineData("ADSK_Марка / Расход_25", 25.0)]
    [InlineData("Марка_Полка 10 мм", 10.0)]
    [InlineData("Полка 20 мм", 20.0)]
    [InlineData("Полка 35мм", 35.0)]
    [InlineData("Лево_L=25", 25.0)]
    [InlineData("БезПолки", null)]
    public void ParseShelfLengthFromTypeName_ExtractsExpectedMm(string typeName, double? expected)
    {
        var parsed = ShelfSizingService.ParseShelfLengthFromTypeName(typeName);
        Assert.Equal(expected, parsed);
    }

    [Fact]
    public void SelectBestSymbolByShelfLength_PicksSmallestSufficientType()
    {
        var symbols = new List<TagSymbolDescriptor>
        {
            new() { SymbolId = 1, FamilyName = "F", TypeName = "Марка_Полка 10 мм" },
            new() { SymbolId = 2, FamilyName = "F", TypeName = "Марка_Полка 20 мм" },
            new() { SymbolId = 3, FamilyName = "F", TypeName = "Марка_Полка 35 мм" }
        };

        var chosen = _sut.SelectBestSymbolByShelfLength(symbols, requiredShelfMm: 18.5, preferredBaseTypeName: "Марка_Полка 10 мм");
        Assert.NotNull(chosen);
        Assert.Equal(2, chosen!.SymbolId);
    }

    [Fact]
    public void ComputeRequiredShelfSheetMm_AddsMarginAndScalesWithLongFireDamperText()
    {
        var rule = new TaggingRule
        {
            FontHeightMm = 2.5,
            ShelfMarginMm = 2.0,
            TextPreviewParameters = new List<string> { "ADSK_Марка" }
        };

        var shortElem = new ElementDescriptor
        {
            Parameters = new() { ["ADSK_Марка"] = ("П1", null) }
        };
        var longElem = new ElementDescriptor
        {
            Parameters = new() { ["ADSK_Марка"] = ("КПУ-60-3-Н-250*300-1*ф-МН220-ВН-0-РОН130-0-0-0-МРЗ", null) }
        };

        var shortShelf = _sut.ComputeRequiredShelfSheetMm(shortElem, rule);
        var longShelf = _sut.ComputeRequiredShelfSheetMm(longElem, rule);

        Assert.InRange(shortShelf, 3.0, 10.0);
        Assert.True(longShelf > 50.0, $"Expected long shelf > 50mm, got {longShelf}");
    }

    [Theory]
    [InlineData("R", 5.0)]
    [InlineData("ПМ", 5.0)]
    [InlineData("Пр.", 5.0)]
    [InlineData("Воздушный клапан", 20.0)]
    [InlineData("Дренажные насосы Wilo DRAIN TMT 32M113/7,5Ci", 50.0)]
    public void ComputeTargetStep5ShelfSheetMm_MatchesTextLengthInStepsOf5(string text, double expectedStep5Mm)
    {
        var rule = new TaggingRule
        {
            FontHeightMm = 2.5,
            ShelfMarginMm = 1.5,
            AutoShelfMode = AutoShelfMode.ByTypeName,
            TextPreviewParameters = new List<string> { "WM_Марка|ADSK_Марка|ADSK_Наименование" }
        };
        var elem = new ElementDescriptor
        {
            Parameters = new() { ["WM_Марка"] = (text, null) }
        };

        var step5 = _sut.ComputeTargetStep5ShelfSheetMm(elem, rule);
        Assert.Equal(expectedStep5Mm, step5);
    }

    [Theory]
    [InlineData("ADSK_Марка_15", 5.0, "ADSK_Марка_5")]
    [InlineData("ADSK_Марка_15", 10.0, "ADSK_Марка_10")]
    [InlineData("Сокращение_Диаметр_13", 10.0, "Сокращение_Диаметр_10")]
    [InlineData("Марка_Полка 20 мм", 25.0, "Марка_Полка 25 мм")]
    [InlineData("ADSK_Наименование_70", 25.0, "ADSK_Наименование_25")]
    public void BuildTypeNameWithShelfLength_PreservesPrefixAndUpdatesStep5Number(string template, double targetMm, string expectedName)
    {
        var actual = ShelfSizingService.BuildTypeNameWithShelfLength(template, targetMm);
        Assert.Equal(expectedName, actual);
    }
}
