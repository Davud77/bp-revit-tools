using BotPlus.RT.Tags.Core.Models;
using BotPlus.RT.Tags.Core.Services;
using Xunit;

namespace BotPlus.RT.Tags.Tests;

public class VentilationTests
{
    [Theory]
    [InlineData("ВЕЗА_ВКОП")]
    [InlineData("ВЕЗА_КРОВ-ДУ")]
    public void RoofEquipmentUsesItsMark(string family)
    {
        var rule = DefaultProfilesFactory.CreateOvVentilationAxonometricProfile().Rules.Single(r => r.Id == "axo-vent-equip");
        var element = new ElementDescriptor { FamilyName = family, CategoryName = rule.Category };
        element.Parameters["ADSK_Марка"] = ("ВКОП-112-00220/4-03", null);
        element.Parameters["ADSK_Наименование"] = ("Вентилятор", null);
        var filter = new RuleFilterEngine();
        Assert.True(filter.Evaluate(element, rule, true).IsMatch);
        Assert.Equal("ВКОП-112-00220/4-03", new ShelfSizingService().BuildPreviewText(element, rule));
        Assert.Equal(DeduplicationMode.EveryElement, rule.DeduplicationMode);
        Assert.Equal("ADSK_M_Оборудование", rule.TagFamilyName);
        Assert.Equal("ADSK_Марка_15", rule.TagTypeName);
        element.Parameters.Remove("ADSK_Марка");
        Assert.False(filter.Evaluate(element, rule, true).IsMatch);
    }

    [Theory]
    [InlineData("ДП 1")]
    [InlineData("ДП 3")]
    [InlineData("ДП 6")]
    public void ConcatenatedDuctLabelsAreSizedByLongestRow(string system)
    {
        var rule = DefaultProfilesFactory.CreateOvVentilationAxonometricProfile().Rules.Single(r => r.Id == "axo-vent-risers");
        var element = new ElementDescriptor();
        element.Parameters["Имя системы"] = (system,null);
        element.Parameters["Размер"] = ("1200x250",null);
        Assert.Equal(15, new ShelfSizingService().ComputeTargetStep5ShelfSheetMm(element, rule));
        Assert.Equal(15d, TagNormalization.DuctShelfMm(rule.TagFamilyName,"Имя системы / Размер_25",
            system + "1200x250", system, "1200x250", 2.5));
        Assert.Null(TagNormalization.DuctShelfMm(rule.TagFamilyName,rule.TagTypeName,
            system + "1200x250 extra", system, "1200x250", 2.5));
    }

    [Fact]
    public void UpgradeOnlyReplacesBuiltInEquipmentSettings()
    {
        var store = DefaultProfilesFactory.CreateDefaultStore();
        var rule = store.Profiles.Single(p => p.Id == "axo-ov-vent").Rules.Single(r => r.Id == "axo-vent-equip");
        store.SchemaVersion = 20;
        rule.TagFamilyName = "ADSK_M_Оборудование";
        rule.TagTypeName = "ADSK_Наименование_70";
        rule.TextPreviewParameters = ["ADSK_Наименование|ADSK_Марка"];
        rule.FilterConditions.RequiredParameters[0].ParameterName = rule.TextPreviewParameters[0];
        rule.FilterConditions.FamilyNamePattern = DefaultProfilesFactory.VentEquipmentRegex;
        rule.Priority = 43;
        ProfileSerializer.UpgradeStore(store);
        Assert.Contains("ВКОП", rule.FilterConditions.FamilyNamePattern);
        Assert.Equal("ADSK_Марка_15", rule.TagTypeName);
        Assert.Equal(43, rule.Priority);
        store.SchemaVersion = 20;
        rule.TagTypeName = "Свой тип";
        ProfileSerializer.UpgradeStore(store);
        Assert.Equal("Свой тип", rule.TagTypeName);
    }

    [Theory]
    [InlineData(300, true)]
    [InlineData(453, true)]
    [InlineData(200, false)]
    public void SupplyDuctLengths(double length, bool match)
    {
        var rule = DefaultProfilesFactory.CreateOvVentilationAxonometricProfile().Rules.Single(r => r.Id == "axo-vent-branches");
        var duct = new ElementDescriptor { CategoryName = rule.Category, IsLinear = true, VisibleLengthMm = length };
        duct.Parameters["Размер"] = ("500x300", null);
        duct.Parameters["Имя системы"] = ("ПЕ 1", null);
        Assert.Equal(match, new RuleFilterEngine().Evaluate(duct, rule, true).IsMatch);
    }

    [Fact]
    public void UnmarkedGrilleUsesItsTypeAndDamperUsesMark()
    {
        var rules = DefaultProfilesFactory.CreateOvVentilationAxonometricProfile().Rules;
        var terminal = rules.Single(r => r.Id == "axo-vent-terminals");
        var grille = new ElementDescriptor { CategoryName = terminal.Category, TypeName = "РЕШЕТКА РН" };
        grille.Parameters["ADSK_Марка"] = ("", null);
        grille.Parameters["Расход"] = ("0 м³/ч", null);
        Assert.True(new RuleFilterEngine().Evaluate(grille, terminal, true).IsMatch);
        Assert.True(ShelfSizingService.UseTerminalTypeName(grille, terminal));
        Assert.Equal(grille.TypeName, new ShelfSizingService().BuildPreviewText(grille, terminal));
        grille.Parameters["ADSK_Марка"] = ("Р1", null);
        Assert.False(ShelfSizingService.UseTerminalTypeName(grille, terminal));
        var accessory = rules.Single(r => r.Id == "axo-vent-acc");
        var damper = new ElementDescriptor { CategoryName = accessory.Category };
        damper.Parameters["ADSK_Марка"] = (null, "CHR 50-30");
        Assert.True(new RuleFilterEngine().Evaluate(damper, accessory, true).IsMatch);
        Assert.Equal("ADSK_Марка_15", accessory.TagTypeName);
        Assert.Equal("CHR 50-30", new ShelfSizingService().BuildPreviewText(damper, accessory));
    }

    [Fact]
    public void UpgradeVentilation23PreservesCustomSettings()
    {
        var store = DefaultProfilesFactory.CreateDefaultStore();
        store.SchemaVersion = 23;
        var rules = store.Profiles.Single(p => p.Id == "axo-ov-vent").Rules.ToDictionary(r => r.Id);
        var equipment = rules["axo-vent-equip"];
        equipment.TagFamilyName = "ADSK_M_Оборудование_Отопительный прибор|ADSK_M_Оборудование";
        equipment.TagTypeName = "ADSK_Марка в рамке_20|ADSK_Марка_20";
        var terminal = rules["axo-vent-terminals"];
        terminal.FilterConditions.RequiredParameters = [new() { ParameterName = "ADSK_Наименование краткое|ADSK_Марка" }];
        rules["axo-vent-acc"].TagTypeName = "Свой тип";
        rules["axo-vent-branches"].FilterConditions.MinSegmentLengthMm = 700;
        ProfileSerializer.UpgradeStore(store);
        Assert.Equal("ADSK_M_Оборудование", equipment.TagFamilyName);
        Assert.Equal("ADSK_Марка_15", equipment.TagTypeName);
        Assert.Empty(terminal.FilterConditions.RequiredParameters);
        Assert.Equal("Свой тип", rules["axo-vent-acc"].TagTypeName);
        Assert.Equal(700, rules["axo-vent-branches"].FilterConditions.MinSegmentLengthMm);
    }
}
