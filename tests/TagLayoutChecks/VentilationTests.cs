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
        Assert.Equal("ADSK_Марка в рамке_20", rule.TagTypeName.Split('|')[0]);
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
        Assert.StartsWith("ADSK_Марка в рамке", rule.TagTypeName);
        Assert.Equal(43, rule.Priority);
        store.SchemaVersion = 20;
        rule.TagTypeName = "Свой тип";
        ProfileSerializer.UpgradeStore(store);
        Assert.Equal("Свой тип", rule.TagTypeName);
    }
}
