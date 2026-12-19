using BotPlus.RT.Tags.Core.Models;

namespace BotPlus.RT.Tags.Core.Services;

/// <summary>
/// Builds realistic default ADSK/BIM2B profiles for Plan, Axonometric 3D, Section/Detail,
/// and discipline presets (ОВ, ВК, ЭОМ, АР) using exact ADSK_M_* family and type names.
/// </summary>
public static class DefaultProfilesFactory
{
    public const int CurrentSchemaVersion = 21;

    public static ProfileConfigurationStore CreateDefaultStore()
    {
        var seweragePlan = CreateVkSeweragePlanProfile();
        var sewerageAxo = CreateVkSewerageAxonometricProfile();
        var waterPlan = CreateVkWaterPlanProfile();
        var waterAxo = CreateVkWaterAxonometricProfile();
        var ventPlan = CreateOvVentilationPlanProfile();
        var ventAxo = CreateOvVentilationAxonometricProfile();
        var heatingPlan = CreateOvHeatingPlanProfile();
        var heatingAxo = CreateOvHeatingAxonometricProfile();

        return new ProfileConfigurationStore
        {
            SchemaVersion = CurrentSchemaVersion,
            ActiveProfileId = seweragePlan.Id,
            Profiles = new List<TaggingProfile>
            {
                seweragePlan,
                sewerageAxo,
                waterPlan,
                waterAxo,
                ventPlan,
                ventAxo,
                heatingPlan,
                heatingAxo
            }
        };
    }

    public static TaggingProfile CreateVkSeweragePlanProfile() => new()
    {
        Id = "plan-vk-sewerage",
        Name = "ВК - Канализация, План",
        Discipline = "ВК (Канализация)",
        Description = "Стояки, горизонтальные трубы (мульти-выноска на параллельные), прочистки (Пр.), ревизии (R) и оборудование (ADSK_M_Оборудование).",
        TargetViewKind = ViewCategoryKind.Plan,
        AutoLock3DViews = false,
        IncludeLinkedElements = false,
        SkipAlreadyTaggedBySameFamily = true,
        Geometry = new ProfileGeometrySettings
        {
            PlanLeaderAngleDegrees = 45.0,
            PlanLeaderLengthSheetMm = 5.5,
            CollisionBufferSheetMm = 1.0,
            ExtensionStepSheetMm = 3.5,
            MaxExtensionIterations = 4
        },
        Rules = new List<TaggingRule>
        {
            new()
            {
                Id = "vk-sewer-risers",
                Name = "Стояки канализации (самотечные, если заполнен ADSK_Номер стояка)",
                Priority = 10,
                Category = "OST_PipeCurves",
                FilterConditions = new FilterConditions
                {
                    SegmentOrientation = SegmentOrientationFilter.VerticalOnly,
                    MinSegmentLengthMm = 0,
                    SystemNamePattern = "^(?:К|K)(?!2[ДдDd])",
                    SystemMatchMode = FilterMatchMode.Regex,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "Имя системы", Scope = ParameterScope.InstanceOnly },
                        new() { ParameterName = "ADSK_Номер стояка", Scope = ParameterScope.InstanceOnly }
                    },
                    ParameterFilters = new List<ParameterRequirement>
                    {
                        new()
                        {
                            ParameterName = "Сокращение для системы|Имя системы",
                            Scope = ParameterScope.InstanceOrType,
                            ExpectedValue = "^(?!.*(?:К2[Дд]|K2[Dd])).+$",
                            MatchMode = FilterMatchMode.Regex
                        }
                    }
                },
                TagFamilyName = "ADSK_M_Трубы_Сокращение для системы",
                TagTypeName = "Сокращение_Номер стояка_Внешний диаметр_Толщина стенки_13",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 45.0,
                LeaderLengthSheetMm = 5.5,
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "Сокращение для системы|Имя системы", "ADSK_Номер стояка", "Внешний диаметр|Размер", "Толщина стенки" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 2.0,
                EstimatedTagHeightSheetMm = 7.5,
                DeduplicationMode = DeduplicationMode.OnePerRiserColumn
            },
            new()
            {
                Id = "vk-sewer-lifts",
                Name = "Подъемы канализации (без номера стояка, длина > 1 м)",
                Priority = 12,
                Category = "OST_PipeCurves",
                FilterConditions = new FilterConditions
                {
                    SegmentOrientation = SegmentOrientationFilter.VerticalOnly,
                    MinSegmentLengthMm = 1000,
                    SystemNamePattern = "^(К|K)",
                    SystemMatchMode = FilterMatchMode.Regex,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "Имя системы", Scope = ParameterScope.InstanceOnly },
                        new() { ParameterName = "Размер", Scope = ParameterScope.InstanceOnly }
                    },
                    ParameterFilters = new List<ParameterRequirement>
                    {
                        new()
                        {
                            ParameterName = "ADSK_Номер стояка",
                            Scope = ParameterScope.InstanceOnly,
                            MustBeEmpty = true
                        }
                    }
                },
                TagFamilyName = "ADSK_M_Трубы_Сокращение для системы",
                TagTypeName = "Подъем_Сокращение_Номер стояка_Диаметр",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 45.0,
                LeaderLengthSheetMm = 5.5,
                AutoShelfMode = AutoShelfMode.None,
                TextPreviewParameters = new List<string> { "Имя системы", "Размер" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 4.5,
                EstimatedTagHeightSheetMm = 5.5,
                DeduplicationMode = DeduplicationMode.OnePerRiserColumn
            },
            new()
            {
                Id = "vk-sewer-outlets",
                Name = "Выпуски канализации (на нижнем свободном конце трубы)",
                Priority = 15,
                Category = "OST_PipeCurves",
                FilterConditions = new FilterConditions
                {
                    SegmentOrientation = SegmentOrientationFilter.HorizontalOnly,
                    RequireUnconnectedLowerEnd = true,
                    MinSegmentLengthMm = 400,
                    SystemNamePattern = "^(К|K)",
                    SystemMatchMode = FilterMatchMode.Regex,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "Имя системы", Scope = ParameterScope.InstanceOnly },
                        new() { ParameterName = "Размер", Scope = ParameterScope.InstanceOnly }
                    }
                },
                AnchorAtTerminalEnd = true,
                PreferredSectors = new List<PlacementSector>
                {
                    PlacementSector.RightUp,
                    PlacementSector.RightDown,
                    PlacementSector.LeftUp,
                    PlacementSector.LeftDown
                },
                TagFamilyName = "ВР_Марка_Трубы_Сокращение для системы|BP_Марка_Трубы_Сокращение для системы|BP_Mарка_Трубы_Сокращение для системы|ADSK_M_Трубы_Сокращение для системы",
                TagTypeName = "Выпуск_Сокращение_Номер выпуска_Диаметр",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 45.0,
                LeaderLengthSheetMm = 8.0,
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "Сокращение для системы|Имя системы", "ADSK_Номер выпуска|ADSK_Номер стояка|Имя системы", "Размер" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 1.5,
                EstimatedTagHeightSheetMm = 7.5,
                DeduplicationMode = DeduplicationMode.EveryElement
            },
            new()
            {
                Id = "vk-sewer-outlet-elevations",
                Name = "Отметки выпусков канализации (Выпуск на отм.)",
                Priority = 16,
                Category = "OST_PipeCurves",
                FilterConditions = new FilterConditions
                {
                    SegmentOrientation = SegmentOrientationFilter.HorizontalOnly,
                    RequireUnconnectedLowerEnd = true,
                    MinSegmentLengthMm = 400,
                    SystemNamePattern = "^(К|K)",
                    SystemMatchMode = FilterMatchMode.Regex,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "Имя системы", Scope = ParameterScope.InstanceOnly }
                    }
                },
                AnchorAtTerminalEnd = true,
                PreferredSectors = new List<PlacementSector>
                {
                    PlacementSector.LeftUp,
                    PlacementSector.LeftDown,
                    PlacementSector.RightUp,
                    PlacementSector.RightDown
                },
                TagFamilyName = "ВР_Марка_Трубы_Сокращение для системы|BP_Марка_Трубы_Сокращение для системы|BP_Mарка_Трубы_Сокращение для системы|ADSK_M_Трубы_Сокращение для системы",
                TagTypeName = "Выпуск_на отметке",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 45.0,
                LeaderLengthSheetMm = 7.5,
                AutoShelfMode = AutoShelfMode.None,
                FontHeightMm = 2.5,
                ShelfMarginMm = 4.0,
                EstimatedTagHeightSheetMm = 7.5,
                DeduplicationMode = DeduplicationMode.EveryElement
            },
            new()
            {
                Id = "vk-sewer-cleanouts",
                Name = "Прочистки (Пр., группировка парных)",
                IsEnabled = true,
                Priority = 20,
                Category = "OST_PipeFitting",
                FilterConditions = new FilterConditions
                {
                    FamilyNamePattern = "Заглушка|Прочист",
                    FamilyMatchMode = FilterMatchMode.Regex,
                    ParameterFilters = new List<ParameterRequirement>
                    {
                        new()
                        {
                            ParameterName = "WM_Марка|ADSK_Марка",
                            Scope = ParameterScope.InstanceOrType,
                            ExpectedValue = "Пр",
                            MatchMode = FilterMatchMode.Contains
                        }
                    }
                },
                TagFamilyName = "ADSK_M_Несколько категорий",
                TagTypeName = "ADSK_Марка_10",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 45.0,
                LeaderLengthSheetMm = 5.0,
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "WM_Марка|ADSK_Марка" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 1.5,
                EstimatedTagHeightSheetMm = 4.0,
                DeduplicationMode = DeduplicationMode.MultiLeaderGroup,
                GroupingParameterName = "WM_Марка, ADSK_Марка",
                MultiLeaderRadiusMm = 1200.0
            },
            new()
            {
                Id = "vk-sewer-revisions-fitting",
                Name = "Ревизии на стояках (Соед. детали, R)",
                IsEnabled = true,
                Priority = 24,
                Category = "OST_PipeFitting",
                FilterConditions = new FilterConditions
                {
                    FamilyNamePattern = "Ревизи",
                    FamilyMatchMode = FilterMatchMode.Contains,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "WM_Марка|ADSK_Марка", Scope = ParameterScope.InstanceOrType }
                    }
                },
                TagFamilyName = "ADSK_M_Несколько категорий",
                TagTypeName = "ADSK_Марка_10",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 45.0,
                LeaderLengthSheetMm = 5.0,
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "WM_Марка|ADSK_Марка" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 1.5,
                EstimatedTagHeightSheetMm = 4.0,
                DeduplicationMode = DeduplicationMode.MultiLeaderGroup,
                GroupingParameterName = "WM_Марка, ADSK_Марка",
                MultiLeaderRadiusMm = 1200.0
            },
            new()
            {
                Id = "vk-sewer-revisions",
                Name = "Ревизии (Арматура, R)",
                IsEnabled = true,
                Priority = 25,
                Category = "OST_PipeAccessory",
                FilterConditions = new FilterConditions
                {
                    FamilyNamePattern = "Ревизи",
                    FamilyMatchMode = FilterMatchMode.Contains,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "WM_Марка|ADSK_Марка", Scope = ParameterScope.InstanceOrType }
                    }
                },
                TagFamilyName = "ADSK_M_Арматура трубопроводов",
                TagTypeName = "ADSK_Марка_5",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 45.0,
                LeaderLengthSheetMm = 5.0,
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "WM_Марка|ADSK_Марка" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 1.5,
                EstimatedTagHeightSheetMm = 4.0,
                DeduplicationMode = DeduplicationMode.MultiLeaderGroup,
                GroupingParameterName = "WM_Марка, ADSK_Марка",
                MultiLeaderRadiusMm = 1200.0
            },
            new()
            {
                Id = "vk-sewer-equipment",
                Name = "Оборудование ВК (насосы, установки)",
                IsEnabled = true,
                Priority = 30,
                Category = "OST_MechanicalEquipment",
                FilterConditions = new FilterConditions
                {
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "ADSK_Наименование", Scope = ParameterScope.InstanceOrType }
                    }
                },
                TagFamilyName = "ADSK_M_Оборудование",
                TagTypeName = "ADSK_Наименование_70",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 45.0,
                LeaderLengthSheetMm = 7.0,
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "ADSK_Наименование" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 1.5,
                EstimatedTagHeightSheetMm = 4.5,
                DeduplicationMode = DeduplicationMode.MultiLeaderGroup,
                GroupingParameterName = "ADSK_Наименование",
                MultiLeaderRadiusMm = 1800.0
            },
            new()
            {
                Id = "vk-sewer-horiz-pipes",
                Name = "Горизонтальные участки канализации (от 2 м, 1 марка на магистраль)",
                IsEnabled = true,
                Priority = 40,
                Category = "OST_PipeCurves",
                FilterConditions = new FilterConditions
                {
                    SegmentOrientation = SegmentOrientationFilter.HorizontalOnly,
                    SystemNamePattern = "^(К|K)",
                    SystemMatchMode = FilterMatchMode.Regex,
                    MinSegmentLengthMm = 2000,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "Имя системы", Scope = ParameterScope.InstanceOnly },
                        new() { ParameterName = "Размер", Scope = ParameterScope.InstanceOnly }
                    }
                },
                TagFamilyName = "ADSK_M_Трубы_Сокращение для системы",
                TagTypeName = "Сокращение_Диаметр_13",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 45.0,
                LeaderLengthSheetMm = 6.0,
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "Сокращение для системы|Имя системы", "Размер" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 1.2,
                EstimatedTagHeightSheetMm = 4.5,
                DeduplicationMode = DeduplicationMode.MultiLeaderGroup,
                GroupingParameterName = "Сокращение для системы, Размер",
                MultiLeaderRadiusMm = 550.0
            },
            new()
            {
                Id = "vk-sewer-slopes",
                Name = "Уклоны канализации (выключено по умолч.)",
                IsEnabled = false,
                Priority = 50,
                Category = "OST_PipeCurves",
                FilterConditions = new FilterConditions
                {
                    SegmentOrientation = SegmentOrientationFilter.HorizontalOnly,
                    SystemNamePattern = "^(К|K)",
                    SystemMatchMode = FilterMatchMode.Regex,
                    MinSegmentLengthMm = 600,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "Уклон", Scope = ParameterScope.InstanceOnly }
                    }
                },
                TagFamilyName = "ADSK_M_Трубы_Уклоны",
                TagTypeName = "Фактический_0,00X_Знак справа",
                TagTypeLeft = "Фактический_0,00X_Знак слева",
                TagTypeRight = "Фактический_0,00X_Знак справа",
                HasLeader = false,
                LeaderlessOrientation = TagOrientationMode.AlongElement,
                AutoShelfMode = AutoShelfMode.None,
                DeduplicationMode = DeduplicationMode.EveryElement
            }
        }
    };

    public static TaggingProfile CreateVkSewerageAxonometricProfile() => new()
    {
        Id = "axo-vk-sewerage",
        Name = "ВК - Канализация, Аксонометрия",
        Discipline = "ВК (Канализация)",
        Description = "Схемы К1/К1.1/К2/К2Д: основание стояка (Ст К1-N), R слева, ПМ справа, высотные отметки на ВР_Перекрытие, магистрали подвала, прочистки, арматура и насосы.",
        TargetViewKind = ViewCategoryKind.Axonometric3D,
        AutoLock3DViews = true,
        IncludeLinkedElements = false,
        SkipAlreadyTaggedBySameFamily = true,
        Geometry = new ProfileGeometrySettings
        {
            AxoLeaderAngleDegrees = 60.0,
            AxoLeaderLengthSheetMm = 6.0,
            AxoLadderStepSheetMm = 4.5,
            CollisionBufferSheetMm = 1.0,
            ExtensionStepSheetMm = 3.5,
            MaxExtensionIterations = 7
        },
        Rules = new List<TaggingRule>
        {
            new()
            {
                Id = "axo-sewer-risers",
                Name = "Стояки (одна марка в основании стояка)",
                Priority = 10,
                Category = "OST_PipeCurves",
                FilterConditions = new FilterConditions
                {
                    SegmentOrientation = SegmentOrientationFilter.VerticalOnly,
                    MinSegmentLengthMm = 1000,
                    SystemNamePattern = "^(К|K)",
                    SystemMatchMode = FilterMatchMode.Regex,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "Имя системы", Scope = ParameterScope.InstanceOnly }
                    }
                },
                TagFamilyName = "ADSK_M_Трубы_Сокращение для системы",
                TagTypeName = "Сокращение_Номер стояка_Внешний диаметр_Толщина стенки_13",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 45.0,
                LeaderLengthSheetMm = 6.5,
                PreferredSectors = new List<PlacementSector>
                {
                    PlacementSector.RightDown,
                    PlacementSector.LeftDown,
                    PlacementSector.RightUp,
                    PlacementSector.LeftUp
                },
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "Сокращение для системы|Имя системы", "Размер" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 1.5,
                EstimatedTagHeightSheetMm = 5.5,
                DeduplicationMode = DeduplicationMode.OnePerRiserColumn,
                GroupingParameterName = "ADSK_Номер стояка"
            },
            new()
            {
                Id = "axo-sewer-outlets",
                Name = "Выпуски канализации (Выпуск К-N / Диаметр)",
                Priority = 15,
                Category = "OST_PipeCurves",
                FilterConditions = new FilterConditions
                {
                    SegmentOrientation = SegmentOrientationFilter.HorizontalOnly,
                    RequireUnconnectedLowerEnd = true,
                    MinSegmentLengthMm = 400,
                    SystemNamePattern = "^(К|K)",
                    SystemMatchMode = FilterMatchMode.Regex,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "Имя системы", Scope = ParameterScope.InstanceOnly },
                        new() { ParameterName = "Размер", Scope = ParameterScope.InstanceOnly }
                    }
                },
                AnchorAtTerminalEnd = true,
                PreferredSectors = new List<PlacementSector>
                {
                    PlacementSector.LeftDown,
                    PlacementSector.RightDown,
                    PlacementSector.LeftUp,
                    PlacementSector.RightUp
                },
                TagFamilyName = "ВР_Марка_Трубы_Сокращение для системы|BP_Марка_Трубы_Сокращение для системы|BP_Mарка_Трубы_Сокращение для системы|ADSK_M_Трубы_Сокращение для системы",
                TagTypeName = "Выпуск_Сокращение_Номер выпуска_Диаметр",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 45.0,
                LeaderLengthSheetMm = 7.5,
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "Сокращение для системы|Имя системы", "ADSK_Номер выпуска|ADSK_Номер стояка|Имя системы", "Размер" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 1.5,
                EstimatedTagHeightSheetMm = 5.5,
                DeduplicationMode = DeduplicationMode.EveryElement
            },
            new()
            {
                Id = "axo-sewer-outlet-elevations",
                Name = "Отметки выпусков канализации (Выпуск на отм.)",
                Priority = 16,
                Category = "OST_PipeCurves",
                FilterConditions = new FilterConditions
                {
                    SegmentOrientation = SegmentOrientationFilter.HorizontalOnly,
                    RequireUnconnectedLowerEnd = true,
                    MinSegmentLengthMm = 400,
                    SystemNamePattern = "^(К|K)",
                    SystemMatchMode = FilterMatchMode.Regex,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "Имя системы", Scope = ParameterScope.InstanceOnly }
                    }
                },
                AnchorAtTerminalEnd = true,
                PreferredSectors = new List<PlacementSector>
                {
                    PlacementSector.RightUp,
                    PlacementSector.RightDown,
                    PlacementSector.LeftUp,
                    PlacementSector.LeftDown
                },
                TagFamilyName = "ВР_Марка_Трубы_Сокращение для системы|BP_Марка_Трубы_Сокращение для системы|BP_Mарка_Трубы_Сокращение для системы|ADSK_M_Трубы_Сокращение для системы",
                TagTypeName = "Выпуск_на отметке",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 45.0,
                LeaderLengthSheetMm = 7.5,
                AutoShelfMode = AutoShelfMode.None,
                FontHeightMm = 2.5,
                ShelfMarginMm = 4.0,
                EstimatedTagHeightSheetMm = 6.0,
                DeduplicationMode = DeduplicationMode.EveryElement
            },
            new()
            {
                Id = "axo-sewer-revisions-fitting",
                Name = "Ревизии на стояках (Соед. детали, R слева)",
                Priority = 20,
                Category = "OST_PipeFitting",
                FilterConditions = new FilterConditions
                {
                    FamilyNamePattern = "Ревизи",
                    FamilyMatchMode = FilterMatchMode.Contains,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "WM_Марка|ADSK_Марка", Scope = ParameterScope.InstanceOrType }
                    }
                },
                TagFamilyName = "ADSK_M_Несколько категорий",
                TagTypeName = "ADSK_Марка_10",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 60.0,
                LeaderLengthSheetMm = 5.5,
                PreferredSectors = new List<PlacementSector>
                {
                    PlacementSector.LeftUp,
                    PlacementSector.LeftDown,
                    PlacementSector.RightUp,
                    PlacementSector.RightDown
                },
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "WM_Марка|ADSK_Марка" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 1.5,
                EstimatedTagHeightSheetMm = 4.0,
                DeduplicationMode = DeduplicationMode.EveryElement
            },
            new()
            {
                Id = "axo-sewer-revisions-acc",
                Name = "Ревизии (Арматура, R слева)",
                Priority = 22,
                Category = "OST_PipeAccessory",
                FilterConditions = new FilterConditions
                {
                    FamilyNamePattern = "Ревизи",
                    FamilyMatchMode = FilterMatchMode.Contains,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "WM_Марка|ADSK_Марка", Scope = ParameterScope.InstanceOrType }
                    }
                },
                TagFamilyName = "ADSK_M_Арматура трубопроводов",
                TagTypeName = "ADSK_Марка_5",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 60.0,
                LeaderLengthSheetMm = 5.5,
                PreferredSectors = new List<PlacementSector>
                {
                    PlacementSector.LeftUp,
                    PlacementSector.LeftDown,
                    PlacementSector.RightUp,
                    PlacementSector.RightDown
                },
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "WM_Марка|ADSK_Марка" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 1.5,
                EstimatedTagHeightSheetMm = 4.0,
                DeduplicationMode = DeduplicationMode.EveryElement
            },
            new()
            {
                Id = "axo-sewer-firecollars-acc",
                Name = "Противопожарные муфты (Арматура, ПМ справа)",
                Priority = 25,
                Category = "OST_PipeAccessory",
                FilterConditions = new FilterConditions
                {
                    FamilyNamePattern = "Муфт|ПМ",
                    FamilyMatchMode = FilterMatchMode.Regex,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "WM_Марка|ADSK_Марка", Scope = ParameterScope.InstanceOrType }
                    }
                },
                TagFamilyName = "ADSK_M_Арматура трубопроводов",
                TagTypeName = "ADSK_Марка_5",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 60.0,
                LeaderLengthSheetMm = 5.5,
                PreferredSectors = new List<PlacementSector>
                {
                    PlacementSector.RightDown,
                    PlacementSector.RightUp,
                    PlacementSector.LeftDown,
                    PlacementSector.LeftUp
                },
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "WM_Марка|ADSK_Марка" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 1.5,
                EstimatedTagHeightSheetMm = 4.0,
                DeduplicationMode = DeduplicationMode.EveryElement
            },
            new()
            {
                Id = "axo-sewer-firecollars-fitting",
                Name = "Противопожарные муфты (Соед. детали, ПМ справа)",
                Priority = 27,
                Category = "OST_PipeFitting",
                FilterConditions = new FilterConditions
                {
                    FamilyNamePattern = "Муфт|ПМ",
                    FamilyMatchMode = FilterMatchMode.Regex,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "WM_Марка|ADSK_Марка", Scope = ParameterScope.InstanceOrType }
                    }
                },
                TagFamilyName = "ADSK_M_Несколько категорий",
                TagTypeName = "ADSK_Марка_10",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 60.0,
                LeaderLengthSheetMm = 5.5,
                PreferredSectors = new List<PlacementSector>
                {
                    PlacementSector.RightDown,
                    PlacementSector.RightUp,
                    PlacementSector.LeftDown,
                    PlacementSector.LeftUp
                },
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "WM_Марка|ADSK_Марка" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 1.5,
                EstimatedTagHeightSheetMm = 4.0,
                DeduplicationMode = DeduplicationMode.EveryElement
            },
            new()
            {
                Id = "axo-sewer-slab-elevations",
                Name = "Отметки перекрытий на стояках (ВР_Перекрытие)",
                Priority = 28,
                Category = "OST_PipeAccessory",
                FilterConditions = new FilterConditions
                {
                    FamilyNamePattern = "(?:ВР|BP|BT)_Перекрытие|^Перекрытие$",
                    FamilyMatchMode = FilterMatchMode.Regex
                },
                TagFamilyName = "ВР_Марка_Арматуры трубопроводов_высотная отметка|BP_Марка_Арматуры трубопроводов_высотная отметка|WM_ВК_Марка_Арматуры трубопроводов_высотная отметка",
                TagTypeName = "Высотная отметка|WM Высотная отметка",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 0.0,
                LeaderLengthSheetMm = 8.0,
                PreferredSectors = new List<PlacementSector>
                {
                    PlacementSector.RightUp,
                    PlacementSector.RightDown,
                    PlacementSector.LeftUp,
                    PlacementSector.LeftDown
                },
                AutoShelfMode = AutoShelfMode.None,
                FontHeightMm = 2.5,
                ShelfMarginMm = 4.0,
                EstimatedTagHeightSheetMm = 6.0,
                DeduplicationMode = DeduplicationMode.EveryElement
            },
            new()
            {
                Id = "axo-sewer-cleanouts",
                Name = "Прочистки (Пр., подвал/горизонт.)",
                Priority = 30,
                Category = "OST_PipeFitting",
                FilterConditions = new FilterConditions
                {
                    FamilyNamePattern = "Заглушка|Прочист",
                    FamilyMatchMode = FilterMatchMode.Regex,
                    ParameterFilters = new List<ParameterRequirement>
                    {
                        new()
                        {
                            ParameterName = "WM_Марка|ADSK_Марка",
                            Scope = ParameterScope.InstanceOrType,
                            ExpectedValue = "Пр",
                            MatchMode = FilterMatchMode.Contains
                        }
                    }
                },
                TagFamilyName = "ADSK_M_Несколько категорий",
                TagTypeName = "ADSK_Марка_10",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 45.0,
                LeaderLengthSheetMm = 5.5,
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "WM_Марка|ADSK_Марка" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 1.5,
                EstimatedTagHeightSheetMm = 4.0,
                DeduplicationMode = DeduplicationMode.MultiLeaderGroup,
                GroupingParameterName = "WM_Марка, ADSK_Марка",
                MultiLeaderRadiusMm = 1200.0
            },
            new()
            {
                Id = "axo-sewer-air-valves",
                Name = "Воздушные клапаны (ADSK_Наименование)",
                Priority = 33,
                Category = "OST_PipeAccessory",
                FilterConditions = new FilterConditions
                {
                    FamilyNamePattern = "Воздушн",
                    FamilyMatchMode = FilterMatchMode.Contains,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "ADSK_Наименование", Scope = ParameterScope.InstanceOrType }
                    }
                },
                TagFamilyName = "ADSK_M_Арматура трубопроводов",
                TagTypeName = "ADSK_Наименование_40",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 45.0,
                LeaderLengthSheetMm = 6.5,
                PreferredSectors = new List<PlacementSector>
                {
                    PlacementSector.LeftUp,
                    PlacementSector.RightUp,
                    PlacementSector.LeftDown,
                    PlacementSector.RightDown
                },
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "ADSK_Наименование" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 1.5,
                EstimatedTagHeightSheetMm = 4.5,
                DeduplicationMode = DeduplicationMode.EveryElement
            },
            new()
            {
                Id = "axo-sewer-valves",
                Name = "Арматура на схеме (краны К.Ш., обратные клапаны О.К.)",
                Priority = 35,
                Category = "OST_PipeAccessory",
                FilterConditions = new FilterConditions
                {
                    FamilyNamePattern = "^(?!.*Воздушн).*(?:Кран|Клапан|Обратн|К\\.Ш|О\\.К)",
                    FamilyMatchMode = FilterMatchMode.Regex,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "WM_Марка|ADSK_Марка", Scope = ParameterScope.InstanceOrType }
                    }
                },
                TagFamilyName = "ADSK_M_Арматура трубопроводов",
                TagTypeName = "ADSK_Марка_15",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 45.0,
                LeaderLengthSheetMm = 6.0,
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "WM_Марка|ADSK_Марка" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 1.5,
                EstimatedTagHeightSheetMm = 4.0,
                DeduplicationMode = DeduplicationMode.EveryElement
            },
            new()
            {
                Id = "axo-sewer-roof-drains",
                Name = "Кровельные воронки (ADSK_Наименование краткое)",
                Priority = 38,
                Category = "OST_MechanicalEquipment",
                FilterConditions = new FilterConditions
                {
                    FamilyNamePattern = "Воронк",
                    FamilyMatchMode = FilterMatchMode.Contains,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "ADSK_Наименование краткое", Scope = ParameterScope.InstanceOrType }
                    }
                },
                TagFamilyName = "ADSK_M_Оборудование",
                TagTypeName = "ADSK_Наименование краткое_30",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 45.0,
                LeaderLengthSheetMm = 6.5,
                PreferredSectors = new List<PlacementSector>
                {
                    PlacementSector.LeftUp,
                    PlacementSector.LeftDown,
                    PlacementSector.RightUp,
                    PlacementSector.RightDown
                },
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "ADSK_Наименование краткое" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 1.5,
                EstimatedTagHeightSheetMm = 4.5,
                DeduplicationMode = DeduplicationMode.MultiLeaderGroup,
                GroupingParameterName = "ADSK_Наименование краткое",
                MultiLeaderRadiusMm = 1500.0
            },
            new()
            {
                Id = "axo-sewer-equipment",
                Name = "Оборудование (насосы, воздушные клапаны)",
                Priority = 40,
                Category = "OST_MechanicalEquipment",
                FilterConditions = new FilterConditions
                {
                    FamilyNamePattern = "^(?!.*Воронк).*$",
                    FamilyMatchMode = FilterMatchMode.Regex,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "ADSK_Наименование", Scope = ParameterScope.InstanceOrType }
                    }
                },
                TagFamilyName = "ADSK_M_Оборудование",
                TagTypeName = "ADSK_Наименование_70",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 45.0,
                LeaderLengthSheetMm = 7.0,
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "ADSK_Наименование" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 1.5,
                EstimatedTagHeightSheetMm = 4.5,
                DeduplicationMode = DeduplicationMode.MultiLeaderGroup,
                GroupingParameterName = "ADSK_Наименование",
                MultiLeaderRadiusMm = 1800.0
            },
            new()
            {
                Id = "axo-sewer-horiz-pipes",
                Name = "Горизонтальные магистрали и отводы на схеме (от 1.5 м)",
                Priority = 50,
                Category = "OST_PipeCurves",
                FilterConditions = new FilterConditions
                {
                    SegmentOrientation = SegmentOrientationFilter.HorizontalOnly,
                    SystemNamePattern = "^(К|K)",
                    SystemMatchMode = FilterMatchMode.Regex,
                    MinSegmentLengthMm = 1500,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "Имя системы", Scope = ParameterScope.InstanceOnly },
                        new() { ParameterName = "Размер", Scope = ParameterScope.InstanceOnly }
                    }
                },
                TagFamilyName = "ADSK_M_Трубы_Сокращение для системы",
                TagTypeName = "Сокращение_Диаметр_13",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 60.0,
                LeaderLengthSheetMm = 6.5,
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "Сокращение для системы|Имя системы", "Размер" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 1.2,
                EstimatedTagHeightSheetMm = 4.5,
                DeduplicationMode = DeduplicationMode.MultiLeaderGroup,
                GroupingParameterName = "Сокращение для системы, Размер",
                MultiLeaderRadiusMm = 550.0
            },
            new()
            {
                Id = "axo-sewer-slopes",
                Name = "Уклоны на схеме (выключено по умолч.)",
                IsEnabled = false,
                Priority = 60,
                Category = "OST_PipeCurves",
                FilterConditions = new FilterConditions
                {
                    SegmentOrientation = SegmentOrientationFilter.HorizontalOnly,
                    SystemNamePattern = "^(К|K)",
                    SystemMatchMode = FilterMatchMode.Regex,
                    MinSegmentLengthMm = 1000,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "Уклон", Scope = ParameterScope.InstanceOnly }
                    }
                },
                TagFamilyName = "ADSK_M_Трубы_Уклоны",
                TagTypeName = "Фактический_0,00X_Знак справа",
                TagTypeLeft = "Фактический_0,00X_Знак слева",
                TagTypeRight = "Фактический_0,00X_Знак справа",
                HasLeader = false,
                LeaderlessOrientation = TagOrientationMode.AlongElement,
                AutoShelfMode = AutoShelfMode.None,
                DeduplicationMode = DeduplicationMode.EveryElement
            }
        }
    };

    private const string WaterSystemRegex = "^(В|B|Т3|T3|Т4|T4|ВП|ПВ|П)";
    private const string HeatingSystemRegex = "^(Т1|T1|Т2|T2|О|O|Heat|Тепл)";
    private const string HeatingRadiatorRegex = "Радиатор|Конвектор|Отопит|KPZ|Kermi|Rifar|FKO|FTV|БР|Prado|Purmo|Vogel";
    private const string HeatingCollectorRegex = "Коллектор|Шкаф|Гребенк|Узел|Насос|Теплообм|ИТП";
    internal const string VentEquipmentRegex = "Вент|ПВУ|ПВ|ВУ|LITENED|VOC|VDC|VOP|VRN|FRU|EA|Шумогл|Калориф|Агрегат";

    private static ProfileGeometrySettings CreateMepPlanGeometry(double leaderLengthMm = 5.5) => new()
    {
        PlanLeaderAngleDegrees = 45.0,
        PlanLeaderLengthSheetMm = leaderLengthMm,
        CollisionBufferSheetMm = 1.0,
        ExtensionStepSheetMm = 3.5,
        MaxExtensionIterations = 7
    };

    private static ProfileGeometrySettings CreateMepAxoGeometry(double leaderLengthMm = 6.0, double ladderStepMm = 4.5) => new()
    {
        AxoLeaderAngleDegrees = 60.0,
        AxoLeaderLengthSheetMm = leaderLengthMm,
        AxoLadderStepSheetMm = ladderStepMm,
        CollisionBufferSheetMm = 1.0,
        ExtensionStepSheetMm = 3.5,
        MaxExtensionIterations = 7
    };

    private static TaggingRule CreatePipeRiserRule(
        string id,
        string name,
        string systemRegex,
        double minLengthMm,
        DeduplicationMode dedup,
        List<PlacementSector>? preferredSectors = null,
        double leaderAngle = 45.0,
        double leaderLengthMm = 5.5) => new()
        {
            Id = id,
            Name = name,
            Priority = 10,
            Category = "OST_PipeCurves",
            FilterConditions = new FilterConditions
            {
                SegmentOrientation = SegmentOrientationFilter.VerticalOnly,
                MinSegmentLengthMm = minLengthMm,
                SystemNamePattern = systemRegex,
                SystemMatchMode = FilterMatchMode.Regex,
                RequiredParameters = new List<ParameterRequirement>
                {
                    new() { ParameterName = "Имя системы", Scope = ParameterScope.InstanceOnly }
                }
            },
            TagFamilyName = "ADSK_M_Трубы_Сокращение для системы",
            TagTypeName = "Сокращение_Номер стояка_Внешний диаметр_Толщина стенки_13",
            HasLeader = true,
            LeaderEndCondition = LeaderEndConditionMode.Free,
            LeaderAngleDegrees = leaderAngle,
            LeaderLengthSheetMm = leaderLengthMm,
            PreferredSectors = preferredSectors,
            AutoShelfMode = AutoShelfMode.ByTypeName,
            TextPreviewParameters = new List<string> { "Сокращение для системы|Имя системы", "Размер" },
            FontHeightMm = 2.5,
            ShelfMarginMm = 1.5,
            EstimatedTagHeightSheetMm = 5.5,
            DeduplicationMode = dedup,
            GroupingParameterName = dedup == DeduplicationMode.OnePerRiserColumn ? "ADSK_Номер стояка" : string.Empty
        };

    private static TaggingRule CreatePipeHorizRule(
        string id,
        string name,
        int priority,
        string systemRegex,
        double minLengthMm,
        string tagTypeName = "Сокращение_Диаметр_13",
        double leaderAngle = 45.0,
        double leaderLengthMm = 6.0,
        double multiLeaderRadiusMm = 450.0,
        bool isEnabled = true) => new()
        {
            Id = id,
            Name = name,
            IsEnabled = isEnabled,
            Priority = priority,
            Category = "OST_PipeCurves",
            FilterConditions = new FilterConditions
            {
                SegmentOrientation = SegmentOrientationFilter.HorizontalOnly,
                SystemNamePattern = systemRegex,
                SystemMatchMode = FilterMatchMode.Regex,
                MinSegmentLengthMm = minLengthMm,
                RequiredParameters = new List<ParameterRequirement>
                {
                    new() { ParameterName = "Имя системы", Scope = ParameterScope.InstanceOnly },
                    new() { ParameterName = "Размер", Scope = ParameterScope.InstanceOnly }
                }
            },
            TagFamilyName = "ADSK_M_Трубы_Сокращение для системы",
            TagTypeName = tagTypeName,
            HasLeader = true,
            LeaderEndCondition = LeaderEndConditionMode.Free,
            LeaderAngleDegrees = leaderAngle,
            LeaderLengthSheetMm = leaderLengthMm,
            AutoShelfMode = AutoShelfMode.ByTypeName,
            TextPreviewParameters = new List<string> { "Сокращение для системы|Имя системы", "Размер" },
            FontHeightMm = 2.5,
            ShelfMarginMm = 1.5,
            EstimatedTagHeightSheetMm = 4.5,
            DeduplicationMode = DeduplicationMode.MultiLeaderGroup,
            GroupingParameterName = "Имя системы, Размер",
            MultiLeaderRadiusMm = multiLeaderRadiusMm
        };

    private static TaggingRule CreatePipeValveRule(
        string id,
        string name,
        int priority,
        string familyRegex,
        List<PlacementSector>? preferredSectors = null,
        double leaderAngle = 45.0,
        bool isEnabled = true) => new()
        {
            Id = id,
            Name = name,
            IsEnabled = isEnabled,
            Priority = priority,
            Category = "OST_PipeAccessory",
            FilterConditions = new FilterConditions
            {
                FamilyNamePattern = familyRegex,
                FamilyMatchMode = FilterMatchMode.Regex,
                RequiredParameters = new List<ParameterRequirement>
                {
                    new() { ParameterName = "WM_Марка|ADSK_Марка|ADSK_Наименование краткое", Scope = ParameterScope.InstanceOrType }
                }
            },
            TagFamilyName = "ADSK_M_Арматура трубопроводов",
            TagTypeName = "ADSK_Марка_15",
            HasLeader = true,
            LeaderEndCondition = LeaderEndConditionMode.Free,
            LeaderAngleDegrees = leaderAngle,
            LeaderLengthSheetMm = 5.5,
            PreferredSectors = preferredSectors,
            AutoShelfMode = AutoShelfMode.ByTypeName,
            TextPreviewParameters = new List<string> { "WM_Марка|ADSK_Марка|ADSK_Наименование краткое" },
            FontHeightMm = 2.5,
            ShelfMarginMm = 1.5,
            EstimatedTagHeightSheetMm = 4.0,
            DeduplicationMode = DeduplicationMode.EveryElement
        };

    private static TaggingRule CreateEquipRule(
        string id,
        string name,
        int priority,
        string? familyRegex,
        DeduplicationMode dedup = DeduplicationMode.MultiLeaderGroup,
        double multiLeaderRadiusMm = 1500.0,
        double leaderAngle = 45.0) => new()
        {
            Id = id,
            Name = name,
            Priority = priority,
            Category = "OST_MechanicalEquipment",
            FilterConditions = new FilterConditions
            {
                FamilyNamePattern = familyRegex,
                FamilyMatchMode = string.IsNullOrWhiteSpace(familyRegex) ? FilterMatchMode.Contains : FilterMatchMode.Regex,
                RequiredParameters = new List<ParameterRequirement>
                {
                    new() { ParameterName = "ADSK_Наименование|ADSK_Марка", Scope = ParameterScope.InstanceOrType }
                }
            },
            TagFamilyName = "ADSK_M_Оборудование",
            TagTypeName = "ADSK_Наименование_70",
            HasLeader = true,
            LeaderEndCondition = LeaderEndConditionMode.Free,
            LeaderAngleDegrees = leaderAngle,
            LeaderLengthSheetMm = 6.5,
            AutoShelfMode = AutoShelfMode.ByTypeName,
            TextPreviewParameters = new List<string> { "ADSK_Наименование|ADSK_Марка" },
            FontHeightMm = 2.5,
            ShelfMarginMm = 2.0,
            EstimatedTagHeightSheetMm = 4.5,
            DeduplicationMode = dedup,
            GroupingParameterName = dedup == DeduplicationMode.MultiLeaderGroup ? "ADSK_Наименование" : string.Empty,
            MultiLeaderRadiusMm = multiLeaderRadiusMm
        };

    private static TaggingRule CreateRadiatorRule(
        string id,
        string name,
        int priority,
        List<PlacementSector>? preferredSectors = null,
        double leaderAngle = 45.0) => new()
        {
            Id = id,
            Name = name,
            Priority = priority,
            Category = "OST_MechanicalEquipment",
            FilterConditions = new FilterConditions
            {
                FamilyNamePattern = HeatingRadiatorRegex,
                FamilyMatchMode = FilterMatchMode.Regex,
                RequiredParameters = new List<ParameterRequirement>
                {
                    new() { ParameterName = "ADSK_Марка|ADSK_Наименование", Scope = ParameterScope.InstanceOrType }
                }
            },
            TagFamilyName = "ADSK_M_Оборудование_Отопительный прибор",
            TagTypeName = "ADSK_Марка / ADSK_Тепловая мощность_20",
            HasLeader = true,
            LeaderEndCondition = LeaderEndConditionMode.Free,
            LeaderAngleDegrees = leaderAngle,
            LeaderLengthSheetMm = 5.5,
            PreferredSectors = preferredSectors,
            AutoShelfMode = AutoShelfMode.ByTypeName,
            TextPreviewParameters = new List<string> { "ADSK_Марка|ADSK_Наименование", "ADSK_Тепловая мощность" },
            FontHeightMm = 2.5,
            ShelfMarginMm = 1.5,
            EstimatedTagHeightSheetMm = 5.5,
            DeduplicationMode = DeduplicationMode.EveryElement
        };

    private static TaggingRule CreateDuctCurveRule(
        string id,
        string name,
        int priority,
        SegmentOrientationFilter orientation,
        double minLengthMm,
        string tagTypeName,
        DeduplicationMode dedup,
        List<PlacementSector>? preferredSectors = null,
        double leaderAngle = 45.0,
        double leaderLengthMm = 5.5,
        bool isEnabled = true) => new()
        {
            Id = id,
            Name = name,
            IsEnabled = isEnabled,
            Priority = priority,
            Category = "OST_DuctCurves",
            FilterConditions = new FilterConditions
            {
                SegmentOrientation = orientation,
                MinSegmentLengthMm = minLengthMm,
                RequiredParameters = new List<ParameterRequirement>
                {
                    new() { ParameterName = "Имя системы", Scope = ParameterScope.InstanceOnly },
                    new() { ParameterName = "Размер", Scope = ParameterScope.InstanceOnly }
                }
            },
            TagFamilyName = "ADSK_M_Воздуховоды",
            TagTypeName = tagTypeName,
            HasLeader = true,
            LeaderEndCondition = LeaderEndConditionMode.Free,
            LeaderAngleDegrees = leaderAngle,
            LeaderLengthSheetMm = leaderLengthMm,
            PreferredSectors = preferredSectors,
            AutoShelfMode = AutoShelfMode.ByTypeName,
            TextPreviewParameters = new List<string> { "Имя системы", "Размер" },
            FontHeightMm = 2.5,
            ShelfMarginMm = 1.5,
            EstimatedTagHeightSheetMm = 5.0,
            DeduplicationMode = dedup,
            GroupingParameterName = dedup switch
            {
                DeduplicationMode.MultiLeaderGroup => "Имя системы, Размер",
                DeduplicationMode.OnePerRiserColumn => "Имя системы",
                _ => string.Empty
            },
            MultiLeaderRadiusMm = 600.0
        };

    public static TaggingProfile CreateVkWaterPlanProfile() => new()
    {
        Id = "plan-vk-water",
        Name = "ВК - Водоснабжение, План",
        Discipline = "ВК (Водоснабжение / АУПТ)",
        Description = "Стояки В1/Т3/Т4/В2, поэтажные ветки и подвальные магистрали, узлы УВП, пожарные краны ПК, коллекторы и насосные станции.",
        TargetViewKind = ViewCategoryKind.Plan,
        AutoLock3DViews = false,
        IncludeLinkedElements = false,
        SkipAlreadyTaggedBySameFamily = true,
        Geometry = CreateMepPlanGeometry(),
        Rules = new List<TaggingRule>
        {
            CreatePipeRiserRule(
                "vk-water-plan-risers",
                "Стояки В1/Т3/Т4/В2 (Сокращение + Номер стояка + Диаметр)",
                WaterSystemRegex,
                minLengthMm: 800,
                DeduplicationMode.EveryElement),
            CreatePipeValveRule(
                "vk-water-plan-uvp",
                "Узлы УВП, пожарные краны ПК и запорная арматура",
                priority: 20,
                familyRegex: "УВП|Счетчик|Счётчик|Узел|Водомер|Пожарн|ПК|Кран|Задвиж|Затвор|Редуктор|Обратн|К\\.Ш|З\\.Д|О\\.К"),
            CreateEquipRule(
                "vk-water-plan-equip",
                "Коллекторы, насосные установки и резервуары",
                priority: 25,
                familyRegex: null),
            CreatePipeHorizRule(
                "vk-water-plan-horiz-pipes",
                "Магистрали и поэтажные подводки (от 1.4 м, группировка параллельных)",
                priority: 35,
                systemRegex: WaterSystemRegex,
                minLengthMm: 1400),
            new()
            {
                Id = "vk-water-plan-plumbing",
                Name = "Сантехприборы (выкл. по умолч.)",
                IsEnabled = false,
                Priority = 45,
                Category = "OST_PlumbingFixtures",
                FilterConditions = new FilterConditions
                {
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "Комментарии к типоразмеру|ADSK_Марка", Scope = ParameterScope.InstanceOrType }
                    }
                },
                TagFamilyName = "ADSK_M_Сантехприборы",
                TagTypeName = "Комментарий к типоразмеру с полкой",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                AutoShelfMode = AutoShelfMode.None,
                TextPreviewParameters = new List<string> { "Комментарии к типоразмеру|ADSK_Марка" },
                DeduplicationMode = DeduplicationMode.OnePerMarkValuePerView,
                GroupingParameterName = "Комментарии к типоразмеру"
            },
            new()
            {
                Id = "vk-water-plan-insulation",
                Name = "Изоляция трубопроводов (выкл. по умолч.)",
                IsEnabled = false,
                Priority = 55,
                Category = "OST_PipeInsulations",
                FilterConditions = new FilterConditions
                {
                    MinSegmentLengthMm = 1500,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "Толщина изоляции", Scope = ParameterScope.InstanceOnly }
                    }
                },
                TagFamilyName = "ADSK_M_Изоляция труб",
                TagTypeName = "Толщина изоляции_10",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                AutoShelfMode = AutoShelfMode.ByTypeName,
                DeduplicationMode = DeduplicationMode.OnePerMarkValuePerView,
                GroupingParameterName = "Толщина изоляции"
            }
        }
    };

    public static TaggingProfile CreateVkWaterAxonometricProfile() => new()
    {
        Id = "axo-vk-water",
        Name = "ВК - Водоснабжение, Аксонометрия",
        Discipline = "ВК (Водоснабжение / АУПТ)",
        Description = "Схемы В1/Т3/Т4/В2 и подвала: лесенка стояков, магистральные пучки, задвижки З.Д., УВП и коллекторы.",
        TargetViewKind = ViewCategoryKind.Axonometric3D,
        AutoLock3DViews = true,
        IncludeLinkedElements = false,
        SkipAlreadyTaggedBySameFamily = true,
        Geometry = CreateMepAxoGeometry(),
        Rules = new List<TaggingRule>
        {
            CreatePipeRiserRule(
                "axo-water-risers",
                "Стояки В1/Т3/Т4/В2 (одна марка на ствол)",
                WaterSystemRegex,
                minLengthMm: 800,
                DeduplicationMode.OnePerRiserColumn,
                preferredSectors: new List<PlacementSector>
                {
                    PlacementSector.RightUp,
                    PlacementSector.LeftUp,
                    PlacementSector.RightDown,
                    PlacementSector.LeftDown
                },
                leaderAngle: 60.0,
                leaderLengthMm: 6.5),
            CreatePipeValveRule(
                "axo-water-valves",
                "Арматура и узлы на схеме (З.Д., УВП, ПК, К.Ш.)",
                priority: 20,
                familyRegex: "УВП|Счетчик|Счётчик|Узел|Пожарн|ПК|Кран|Задвиж|Затвор|Редуктор|Обратн|К\\.Ш|З\\.Д|О\\.К",
                preferredSectors: new List<PlacementSector>
                {
                    PlacementSector.LeftUp,
                    PlacementSector.RightUp,
                    PlacementSector.LeftDown,
                    PlacementSector.RightDown
                },
                leaderAngle: 60.0),
            CreateEquipRule(
                "axo-water-equip",
                "Коллекторные узлы и насосные установки",
                priority: 30,
                familyRegex: null,
                leaderAngle: 45.0),
            CreatePipeHorizRule(
                "axo-water-horiz-pipes",
                "Горизонтальные магистрали и ветки от коллектора (от 1.0 м)",
                priority: 40,
                systemRegex: WaterSystemRegex,
                minLengthMm: 1000,
                leaderAngle: 60.0,
                leaderLengthMm: 6.5)
        }
    };

    public static TaggingProfile CreateOvVentilationPlanProfile() => new()
    {
        Id = "plan-ov-vent",
        Name = "ОВ - Вентиляция, План",
        Discipline = "ОВ (Вентиляция / ДУ)",
        Description = "Вертикальные шахты, горизонтальные воздуховоды и ответвления, клапаны КПУ и KVR, вентустановки и вентиляторы.",
        TargetViewKind = ViewCategoryKind.Plan,
        AutoLock3DViews = false,
        IncludeLinkedElements = false,
        SkipAlreadyTaggedBySameFamily = true,
        Geometry = CreateMepPlanGeometry(),
        Rules = new List<TaggingRule>
        {
            CreateDuctCurveRule(
                "ov-vent-plan-risers",
                "Вертикальные шахты и опуски (Имя системы / Размер)",
                priority: 10,
                SegmentOrientationFilter.VerticalOnly,
                minLengthMm: 800,
                tagTypeName: "Имя системы / Размер_15",
                DeduplicationMode.EveryElement),
            new()
            {
                Id = "ov-vent-plan-acc",
                Name = "Арматура воздуховодов (КПУ, дроссель-клапаны KVR, КЛАБ)",
                Priority = 20,
                Category = "OST_DuctAccessory",
                FilterConditions = new FilterConditions
                {
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "WM_Марка|ADSK_Марка|ADSK_Наименование краткое|ADSK_Наименование", Scope = ParameterScope.InstanceOrType }
                    }
                },
                TagFamilyName = "ADSK_M_Арматура воздуховодов",
                TagTypeName = "ADSK_Марка_15",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 45.0,
                LeaderLengthSheetMm = 5.5,
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "WM_Марка|ADSK_Марка|ADSK_Наименование" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 1.5,
                EstimatedTagHeightSheetMm = 4.5,
                DeduplicationMode = DeduplicationMode.EveryElement
            },
            CreateEquipRule(
                "ov-vent-plan-equip",
                "Вентиляторы и вентустановки (VOC, VDC, VRN, FRU, LITENED)",
                priority: 25,
                familyRegex: VentEquipmentRegex),
            CreateDuctCurveRule(
                "ov-vent-plan-ducts",
                "Горизонтальные магистрали и ответвления (от 1.2 м, группировка)",
                priority: 35,
                SegmentOrientationFilter.HorizontalOnly,
                minLengthMm: 1200,
                tagTypeName: "Имя системы / Размер_15",
                DeduplicationMode.MultiLeaderGroup),
            new()
            {
                Id = "ov-vent-plan-terminals",
                Name = "Воздухораспределители / решетки (выкл. по умолч.)",
                IsEnabled = false,
                Priority = 40,
                Category = "OST_DuctTerminal",
                FilterConditions = new FilterConditions
                {
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "ADSK_Марка|ADSK_Наименование краткое", Scope = ParameterScope.InstanceOrType }
                    }
                },
                TagFamilyName = "ADSK_M_Воздухораспределители",
                TagTypeName = "ADSK_Марка / Расход_25",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "ADSK_Марка" },
                DeduplicationMode = DeduplicationMode.EveryElement
            },
            new()
            {
                Id = "ov-vent-plan-flex",
                Name = "Гибкие воздуховоды (выкл. по умолч.)",
                IsEnabled = false,
                Priority = 45,
                Category = "OST_FlexDuctCurves",
                FilterConditions = new FilterConditions
                {
                    MinSegmentLengthMm = 400,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "Диаметр", Scope = ParameterScope.InstanceOnly }
                    }
                },
                TagFamilyName = "ADSK_M_Гибкие воздуховоды",
                TagTypeName = "Диаметр",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                AutoShelfMode = AutoShelfMode.None,
                DeduplicationMode = DeduplicationMode.EveryElement
            },
            new()
            {
                Id = "ov-vent-plan-incontour",
                Name = "Воздуховоды в контуре (Имя системы, выкл. по умолч.)",
                IsEnabled = false,
                Priority = 50,
                Category = "OST_DuctCurves",
                FilterConditions = new FilterConditions
                {
                    SegmentOrientation = SegmentOrientationFilter.HorizontalOnly,
                    MinSegmentLengthMm = 1200,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "Имя системы", Scope = ParameterScope.InstanceOnly }
                    }
                },
                TagFamilyName = "ADSK_M_Воздуховоды_Имя системы",
                TagTypeName = "Имя системы",
                HasLeader = false,
                LeaderlessOrientation = TagOrientationMode.AlongElement,
                AutoShelfMode = AutoShelfMode.None,
                DeduplicationMode = DeduplicationMode.EveryElement
            }
        }
    };

    private static TaggingRule VentilationEquipment()
    {
        var rule = CreateEquipRule("axo-vent-equip", "Оборудование вентиляции · ADSK_Марка в рамке", 25,
            VentEquipmentRegex + "|ВКОП|КРОВ|ВКР|ВКП|ВЦ[0-9_-]|ВЕЗА", DeduplicationMode.EveryElement);
        rule.TagFamilyName = "ADSK_M_Оборудование_Отопительный прибор|ADSK_M_Оборудование";
        rule.TagTypeName = "ADSK_Марка в рамке_20|ADSK_Марка_20";
        rule.FilterConditions.RequiredParameters = [new() { ParameterName = "ADSK_Марка", Scope = ParameterScope.InstanceOrType }];
        rule.TextPreviewParameters = ["ADSK_Марка"];
        rule.GroupingParameterName = "ADSK_Марка";
        rule.EstimatedTagHeightSheetMm = 5.5;
        return rule;
    }

    public static TaggingProfile CreateOvVentilationAxonometricProfile() => new()
    {
        Id = "axo-ov-vent",
        Name = "ОВ - Вентиляция, Аксонометрия",
        Discipline = "ОВ (Вентиляция / ДУ)",
        Description = "Схемы В/П/ДУ и поэтажные схемы: одна марка на вертикальный ствол, КПУ/КЛАБ, вентустановки, диффузоры и ветки.",
        TargetViewKind = ViewCategoryKind.Axonometric3D,
        AutoLock3DViews = true,
        IncludeLinkedElements = false,
        SkipAlreadyTaggedBySameFamily = true,
        Geometry = CreateMepAxoGeometry(leaderLengthMm: 6.5, ladderStepMm: 5.0),
        Rules = new List<TaggingRule>
        {
            CreateDuctCurveRule(
                "axo-vent-risers",
                "Вертикальные стволы/шахты (одна марка на ствол)",
                priority: 10,
                SegmentOrientationFilter.VerticalOnly,
                minLengthMm: 1000,
                tagTypeName: "Имя системы / Размер_15",
                DeduplicationMode.OnePerRiserColumn,
                preferredSectors: new List<PlacementSector>
                {
                    PlacementSector.RightUp,
                    PlacementSector.RightDown,
                    PlacementSector.LeftUp,
                    PlacementSector.LeftDown
                },
                leaderAngle: 60.0,
                leaderLengthMm: 6.5),
            new()
            {
                Id = "axo-vent-acc",
                Name = "Клапаны КПУ / КЛАБ / дроссели (автоподбор до 85 мм)",
                Priority = 20,
                Category = "OST_DuctAccessory",
                FilterConditions = new FilterConditions
                {
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "ADSK_Наименование|ADSK_Наименование краткое|ADSK_Марка", Scope = ParameterScope.InstanceOrType }
                    }
                },
                TagFamilyName = "ADSK_M_Арматура воздуховодов",
                TagTypeName = "ADSK_Наименование_85",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 60.0,
                LeaderLengthSheetMm = 6.0,
                PreferredSectors = new List<PlacementSector>
                {
                    PlacementSector.LeftUp,
                    PlacementSector.LeftDown,
                    PlacementSector.RightUp,
                    PlacementSector.RightDown
                },
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "ADSK_Наименование|ADSK_Наименование краткое|ADSK_Марка" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 1.5,
                EstimatedTagHeightSheetMm = 4.5,
                DeduplicationMode = DeduplicationMode.EveryElement
            },
            VentilationEquipment(),
            new()
            {
                Id = "axo-vent-terminals",
                Name = "Диффузоры и клапаны ДУ (ADSK_M_Воздухораспределители)",
                Priority = 30,
                Category = "OST_DuctTerminal",
                FilterConditions = new FilterConditions
                {
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "ADSK_Наименование краткое|ADSK_Марка", Scope = ParameterScope.InstanceOrType }
                    }
                },
                TagFamilyName = "ADSK_M_Воздухораспределители",
                TagTypeName = "ADSK_Марка / Расход_25",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 60.0,
                LeaderLengthSheetMm = 5.0,
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "ADSK_Наименование краткое|ADSK_Марка" },
                FontHeightMm = 2.5,
                ShelfMarginMm = 1.5,
                EstimatedTagHeightSheetMm = 4.0,
                DeduplicationMode = DeduplicationMode.EveryElement
            },
            CreateDuctCurveRule(
                "axo-vent-branches",
                "Горизонтальные ветки и магистрали (Имя системы / Размер)",
                priority: 40,
                SegmentOrientationFilter.HorizontalOnly,
                minLengthMm: 1000,
                tagTypeName: "Имя системы / Размер_15",
                DeduplicationMode.MultiLeaderGroup,
                leaderAngle: 60.0,
                leaderLengthMm: 6.5),
            CreateDuctCurveRule(
                "axo-vent-size-only",
                "Только сечение (для поэтажных схем, выкл. по умолч.)",
                priority: 45,
                SegmentOrientationFilter.HorizontalOnly,
                minLengthMm: 800,
                tagTypeName: "Размер_10",
                DeduplicationMode.EveryElement,
                leaderAngle: 60.0,
                leaderLengthMm: 5.5,
                isEnabled: false)
        }
    };

    public static TaggingProfile CreateOvHeatingPlanProfile() => new()
    {
        Id = "plan-ov-heating",
        Name = "ОВ - Отопление, План",
        Discipline = "ОВ (Отопление)",
        Description = "Радиаторы и конвекторы у окон, коллекторы на этажах, стояки Т1/Т2, магистральные трубы и арматура ИТП/подвала.",
        TargetViewKind = ViewCategoryKind.Plan,
        AutoLock3DViews = false,
        IncludeLinkedElements = false,
        SkipAlreadyTaggedBySameFamily = true,
        Geometry = CreateMepPlanGeometry(),
        Rules = new List<TaggingRule>
        {
            CreateRadiatorRule(
                "ov-heat-plan-radiators",
                "Отопительные приборы (радиаторы, конвекторы)",
                priority: 10),
            CreateEquipRule(
                "ov-heat-plan-collectors",
                "Коллекторы, шкафы и узлы ИТП",
                priority: 15,
                familyRegex: HeatingCollectorRegex,
                dedup: DeduplicationMode.EveryElement),
            CreatePipeRiserRule(
                "ov-heat-plan-risers",
                "Стояки отопления Т1/Т2 (Сокращение + Номер стояка + Диаметр)",
                HeatingSystemRegex,
                minLengthMm: 800,
                DeduplicationMode.EveryElement),
            CreatePipeHorizRule(
                "ov-heat-plan-horiz-pipes",
                "Магистрали и поэтажные подводки (от 1.8 м, Сокращение + Диаметр)",
                priority: 30,
                systemRegex: HeatingSystemRegex,
                minLengthMm: 1800),
            CreatePipeHorizRule(
                "ov-heat-plan-horiz-diam-only",
                "Только диаметр (для поэтажной лучевой разводки, выкл. по умолч.)",
                priority: 35,
                systemRegex: HeatingSystemRegex,
                minLengthMm: 1500,
                tagTypeName: "Диаметр_13",
                isEnabled: false),
            CreatePipeValveRule(
                "ov-heat-plan-valves",
                "Балансировочная и запорная арматура подвала (выкл. по умолч.)",
                priority: 40,
                familyRegex: "Баланс|Запорн|Кран|Шаров|Воздухоотв|Фильтр|Клапан|Н\\.О|С\\.К|К\\.Ш",
                isEnabled: false)
        }
    };

    public static TaggingProfile CreateOvHeatingAxonometricProfile() => new()
    {
        Id = "axo-ov-heating",
        Name = "ОВ - Отопление, Аксонометрия",
        Discipline = "ОВ (Отопление)",
        Description = "Схемы стояков и поэтажные схемы: основание стояка, приборы справа, арматура (Н.О./С.К.) слева, коллекторы и ветки.",
        TargetViewKind = ViewCategoryKind.Axonometric3D,
        AutoLock3DViews = true,
        IncludeLinkedElements = false,
        SkipAlreadyTaggedBySameFamily = true,
        Geometry = CreateMepAxoGeometry(),
        Rules = new List<TaggingRule>
        {
            CreatePipeRiserRule(
                "axo-heat-risers",
                "Стояки Т1/Т2 (одна марка в основании стояка)",
                HeatingSystemRegex,
                minLengthMm: 900,
                DeduplicationMode.OnePerRiserColumn,
                preferredSectors: new List<PlacementSector>
                {
                    PlacementSector.RightDown,
                    PlacementSector.LeftDown,
                    PlacementSector.RightUp,
                    PlacementSector.LeftUp
                },
                leaderAngle: 60.0,
                leaderLengthMm: 6.5),
            CreateRadiatorRule(
                "axo-heat-radiators",
                "Отопительные приборы по этажам (справа: Марка / Мощность)",
                priority: 20,
                preferredSectors: new List<PlacementSector>
                {
                    PlacementSector.RightUp,
                    PlacementSector.RightDown,
                    PlacementSector.LeftUp,
                    PlacementSector.LeftDown
                },
                leaderAngle: 45.0),
            CreatePipeValveRule(
                "axo-heat-valves",
                "Арматура на стояках слева (Н.О., С.К., краны, фильтры)",
                priority: 25,
                familyRegex: "Баланс|Запорн|Кран|Шаров|Воздухоотв|Фильтр|Клапан|Н\\.О|С\\.К|К\\.Ш",
                preferredSectors: new List<PlacementSector>
                {
                    PlacementSector.LeftUp,
                    PlacementSector.LeftDown,
                    PlacementSector.RightUp,
                    PlacementSector.RightDown
                },
                leaderAngle: 60.0),
            CreateEquipRule(
                "axo-heat-collectors",
                "Коллекторы, насосы и теплообменники",
                priority: 30,
                familyRegex: HeatingCollectorRegex,
                dedup: DeduplicationMode.EveryElement),
            CreatePipeHorizRule(
                "axo-heat-horiz-pipes",
                "Горизонтальные ветки и магистрали (от 1.2 м)",
                priority: 40,
                systemRegex: HeatingSystemRegex,
                minLengthMm: 1200,
                leaderAngle: 60.0,
                leaderLengthMm: 6.0),
            new()
            {
                Id = "axo-heat-fittings",
                Name = "Переходы на стояках (выкл. по умолч.)",
                IsEnabled = false,
                Priority = 50,
                Category = "OST_PipeFitting",
                FilterConditions = new FilterConditions
                {
                    FamilyNamePattern = "Переход",
                    FamilyMatchMode = FilterMatchMode.Contains,
                    RequiredParameters = new List<ParameterRequirement>
                    {
                        new() { ParameterName = "ADSK_Наименование|ADSK_Марка", Scope = ParameterScope.InstanceOrType }
                    }
                },
                TagFamilyName = "ADSK_M_Несколько категорий",
                TagTypeName = "ADSK_Наименование_20",
                HasLeader = true,
                LeaderEndCondition = LeaderEndConditionMode.Free,
                LeaderAngleDegrees = 60.0,
                AutoShelfMode = AutoShelfMode.ByTypeName,
                TextPreviewParameters = new List<string> { "ADSK_Наименование|ADSK_Марка" },
                DeduplicationMode = DeduplicationMode.EveryElement
            }
        }
    };

}
