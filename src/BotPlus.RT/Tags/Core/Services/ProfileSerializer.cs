using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using BotPlus.RT.Tags.Core.Models;

namespace BotPlus.RT.Tags.Core.Services;

/// <summary>
/// Handles reading, writing, importing, and exporting ADSK tagging profiles in JSON format.
/// </summary>
public sealed class ProfileSerializer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.BasicLatin, UnicodeRanges.Cyrillic, UnicodeRanges.GeneralPunctuation)
    };

    public static string GetDefaultStorePath()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
        {
            appData = AppContext.BaseDirectory;
        }
        return Path.Combine(appData, "BotPlus RT", "Tags", "profiles.json");
    }

    public ProfileConfigurationStore LoadOrCreateDefault(string? filePath = null)
    {
        var path = string.IsNullOrWhiteSpace(filePath) ? GetDefaultStorePath() : filePath;
        if (File.Exists(path))
        {
            try
            {
                var json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<ProfileConfigurationStore>(json, JsonOptions);
                if (loaded is { Profiles.Count: > 0 })
                {
                    if (loaded.SchemaVersion < DefaultProfilesFactory.CurrentSchemaVersion)
                    {
                        UpgradeStore(loaded);
                        SaveStore(loaded, path);
                    }
                    return loaded;
                }
            }
            catch
            {
                // Fall back to default profiles if local store is corrupted
            }
        }

        var store = DefaultProfilesFactory.CreateDefaultStore();
        SaveStore(store, path);
        return store;
    }

    private static readonly HashSet<string> RetiredBuiltInProfileIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "plan-ov-vk",
        "axo-ov-vk",
        "section-detail-node",
        "plan-eom-ar"
    };

    private static readonly HashSet<string> LegacyBuiltInProfileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "План (ВК — Канализация)",
        "Аксонометрия (ВК — Канализация)",
        "План (ВК1 — Водоснабжение)",
        "Аксонометрия (ВК1 — Водоснабжение)",
        "План (ОВ2 — Вентиляция)",
        "Аксонометрия (ОВ2 — Вентиляция)",
        "План (ОВ1 — Отопление)",
        "Аксонометрия (ОВ1 — Отопление)"
    };

    public static void UpgradeStore(ProfileConfigurationStore store)
    {
        store.Profiles.RemoveAll(p => RetiredBuiltInProfileIds.Contains(p.Id));

        var defaults = DefaultProfilesFactory.CreateDefaultStore();
        var existingProfilesById = store.Profiles.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var defProfile in defaults.Profiles)
        {
            if (!existingProfilesById.TryGetValue(defProfile.Id, out var existingProfile))
            {
                store.Profiles.Add(defProfile);
                continue;
            }

            if (LegacyBuiltInProfileNames.Contains(existingProfile.Name))
            {
                existingProfile.Name = defProfile.Name;
            }

            if (store.SchemaVersion < 20 &&
                string.Equals(existingProfile.Id, "plan-vk-sewerage", StringComparison.OrdinalIgnoreCase))
            {
                existingProfile.Geometry.MaxExtensionIterations = defProfile.Geometry.MaxExtensionIterations;
            }

            var existingRuleIds = existingProfile.Rules
                .Select(r => r.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var defRule in defProfile.Rules)
            {
                if (!existingRuleIds.Contains(defRule.Id))
                {
                    existingProfile.Rules.Add(defRule);
                }
                else
                {
                    var idx = existingProfile.Rules.FindIndex(r =>
                        string.Equals(r.Id, defRule.Id, StringComparison.OrdinalIgnoreCase));
                    if (idx >= 0)
                    {
                        if (store.SchemaVersion < 24 && existingProfile.Id == "axo-ov-vent")
                            UpgradeVentilation(existingProfile.Rules[idx], defRule);

                        if (store.SchemaVersion < 23 && existingProfile.Id == "plan-vk-water" &&
                            defRule.Id == "vk-water-plan-horiz-pipes" &&
                            existingProfile.Rules[idx].DeduplicationMode == DeduplicationMode.MultiLeaderGroup)
                            existingProfile.Rules[idx].DeduplicationMode = DeduplicationMode.CollectorBranches;

                        if (store.SchemaVersion < 22 && existingProfile.Id == "plan-vk-water")
                        {
                            var old = existingProfile.Rules[idx];
                            var filter = old.FilterConditions;
                            if (defRule.Id == "vk-water-plan-uvp" && old.Category == "OST_PipeAccessory" &&
                                filter.FamilyNamePattern?.StartsWith("УВП|Счетчик|Счётчик|Узел|Водомер|") == true)
                            {
                                old.Name = defRule.Name;
                                old.Category = defRule.Category;
                                old.FilterConditions = defRule.FilterConditions;
                                old.TagFamilyName = defRule.TagFamilyName;
                                old.TagTypeName = defRule.TagTypeName;
                                old.TextPreviewParameters = defRule.TextPreviewParameters;
                            }
                            if (defRule.Id == "vk-water-plan-horiz-pipes" && old.Name == "Магистрали и поэтажные подводки (от 1.4 м, группировка параллельных)")
                                old.Name = defRule.Name;
                            if (defRule.Id == "vk-water-plan-equip" && string.IsNullOrWhiteSpace(filter.FamilyNamePattern))
                            {
                                filter.FamilyNamePattern = defRule.FilterConditions.FamilyNamePattern;
                                filter.FamilyMatchMode = FilterMatchMode.Regex;
                            }
                            if (defRule.Id == "vk-water-plan-risers" && filter.MinSegmentLengthMm == 800 &&
                                old.DeduplicationMode == DeduplicationMode.EveryElement)
                            {
                                old.DeduplicationMode = defRule.DeduplicationMode;
                                old.GroupingParameterName = defRule.GroupingParameterName;
                                filter.MinSegmentLengthMm = defRule.FilterConditions.MinSegmentLengthMm;
                            }
                        }
                        else if (store.SchemaVersion < 21 && existingProfile.Id == "axo-ov-vent" && defRule.Id == "axo-vent-equip")
                        {
                            var old = existingProfile.Rules[idx];
                            if (old.FilterConditions.FamilyNamePattern == DefaultProfilesFactory.VentEquipmentRegex)
                                old.FilterConditions.FamilyNamePattern = defRule.FilterConditions.FamilyNamePattern;
                            if (old.TagFamilyName == "ADSK_M_Оборудование" && old.TagTypeName == "ADSK_Наименование_70" &&
                                old.TextPreviewParameters.SequenceEqual(["ADSK_Наименование|ADSK_Марка"]) &&
                                old.FilterConditions.RequiredParameters.Count == 1 &&
                                old.FilterConditions.RequiredParameters[0].ParameterName == "ADSK_Наименование|ADSK_Марка")
                            {
                                old.TagFamilyName = defRule.TagFamilyName;
                                old.TagTypeName = defRule.TagTypeName;
                                old.TextPreviewParameters = defRule.TextPreviewParameters;
                                old.FilterConditions.RequiredParameters = defRule.FilterConditions.RequiredParameters;
                                if (old.Name == "Вентустановки и вентиляторы (LITENED, VOP, VOC, VRN)") old.Name = defRule.Name;
                                if (old.GroupingParameterName == "ADSK_Наименование")
                                {
                                    old.GroupingParameterName = defRule.GroupingParameterName;
                                    if (old.DeduplicationMode == DeduplicationMode.MultiLeaderGroup && old.MultiLeaderRadiusMm == 1500)
                                        old.DeduplicationMode = defRule.DeduplicationMode;
                                }
                            }
                        }
                        else if ((store.SchemaVersion < 12 &&
                             string.Equals(defRule.Id, "vk-sewer-risers", StringComparison.OrdinalIgnoreCase)) ||
                            (store.SchemaVersion < 14 &&
                             (string.Equals(defRule.Id, "vk-sewer-risers", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(defRule.Id, "vk-sewer-lifts", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(defRule.Id, "vk-sewer-outlets", StringComparison.OrdinalIgnoreCase))) ||
                            (store.SchemaVersion < 15 &&
                             (string.Equals(defRule.Id, "vk-sewer-risers", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(defRule.Id, "vk-sewer-outlets", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(defRule.Id, "vk-sewer-equipment", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(defRule.Id, "vk-sewer-horiz-pipes", StringComparison.OrdinalIgnoreCase))) ||
                            (store.SchemaVersion < 17 &&
                             string.Equals(defRule.Id, "axo-sewer-equipment", StringComparison.OrdinalIgnoreCase)) ||
                            (store.SchemaVersion < 18 &&
                             string.Equals(defRule.Id, "vk-sewer-outlets", StringComparison.OrdinalIgnoreCase)) ||
                            (store.SchemaVersion < 19 &&
                             string.Equals(defRule.Id, "axo-sewer-valves", StringComparison.OrdinalIgnoreCase)) ||
                            (store.SchemaVersion < 20 &&
                             (string.Equals(defRule.Id, "vk-sewer-risers", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(defRule.Id, "vk-sewer-outlets", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(defRule.Id, "vk-sewer-outlet-elevations", StringComparison.OrdinalIgnoreCase))))
                        {
                            existingProfile.Rules[idx] = defRule;
                        }
                        else if (store.SchemaVersion < 13)
                        {
                            existingProfile.Rules[idx].TextPreviewParameters = defRule.TextPreviewParameters.ToList();
                        }
                    }
                }
            }

            existingProfile.Rules = existingProfile.Rules.OrderBy(r => r.Priority).ToList();
        }

        if (string.IsNullOrWhiteSpace(store.ActiveProfileId) ||
            !store.Profiles.Any(p => string.Equals(p.Id, store.ActiveProfileId, StringComparison.OrdinalIgnoreCase)))
        {
            store.ActiveProfileId = defaults.ActiveProfileId;
        }

        store.SchemaVersion = DefaultProfilesFactory.CurrentSchemaVersion;
    }

    private static void UpgradeVentilation(TaggingRule rule, TaggingRule defaults)
    {
        if (rule.Id == "axo-vent-equip" &&
            rule.TagFamilyName == "ADSK_M_Оборудование_Отопительный прибор|ADSK_M_Оборудование" &&
            rule.TagTypeName == "ADSK_Марка в рамке_20|ADSK_Марка_20")
        {
            rule.TagFamilyName = defaults.TagFamilyName;
            rule.TagTypeName = defaults.TagTypeName;
            if (rule.Name == "Оборудование вентиляции · ADSK_Марка в рамке") rule.Name = defaults.Name;
            return;
        }

        if (rule.TagFamilyName != defaults.TagFamilyName) return;
        if (rule.Id == "axo-vent-branches" && rule.FilterConditions.MinSegmentLengthMm == 1000)
            rule.FilterConditions.MinSegmentLengthMm = defaults.FilterConditions.MinSegmentLengthMm;

        string oldParameter;
        if (rule.Id == "axo-vent-acc" && rule.TagTypeName == "ADSK_Наименование_85")
        {
            rule.TagTypeName = defaults.TagTypeName;
            if (rule.Name == "Клапаны КПУ / КЛАБ / дроссели (автоподбор до 85 мм)") rule.Name = defaults.Name;
            oldParameter = "ADSK_Наименование|ADSK_Наименование краткое|ADSK_Марка";
        }
        else if (rule.Id == "axo-vent-terminals" && rule.TagTypeName == defaults.TagTypeName)
            oldParameter = "ADSK_Наименование краткое|ADSK_Марка";
        else return;

        if (rule.TextPreviewParameters.SequenceEqual([oldParameter]))
            rule.TextPreviewParameters = defaults.TextPreviewParameters;
        if (rule.FilterConditions.RequiredParameters is [{ Scope: ParameterScope.InstanceOrType,
            MustBeEmpty: false, ParameterName: var name, ExpectedValue: null or "" }] && name == oldParameter)
            rule.FilterConditions.RequiredParameters = defaults.FilterConditions.RequiredParameters;
    }

    public void SaveStore(ProfileConfigurationStore store, string? filePath = null)
    {
        var path = string.IsNullOrWhiteSpace(filePath) ? GetDefaultStorePath() : filePath;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(store, JsonOptions);
        File.WriteAllText(path, json);
    }

    public string ExportProfileToJson(TaggingProfile profile) =>
        JsonSerializer.Serialize(profile, JsonOptions);

    public TaggingProfile ImportProfileFromJson(string json)
    {
        var profile = JsonSerializer.Deserialize<TaggingProfile>(json, JsonOptions)
                      ?? throw new InvalidDataException("Не удалось разобрать JSON-профиль.");

        if (string.IsNullOrWhiteSpace(profile.Id))
        {
            profile.Id = Guid.NewGuid().ToString("N")[..8];
        }
        if (string.IsNullOrWhiteSpace(profile.Name))
        {
            profile.Name = "Импортированный профиль";
        }
        return profile;
    }
}
