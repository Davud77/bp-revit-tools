namespace BotPlus.RT.Tags.Core.Models;

/// <summary>
/// Describes a single parameter check (either for filtering or required non-empty protection against "?").
/// </summary>
public sealed class ParameterRequirement
{
    public string ParameterName { get; set; } = string.Empty;
    public ParameterScope Scope { get; set; } = ParameterScope.InstanceOrType;

    /// <summary>
    /// Optional expected value when used as a filter condition (empty when used solely as non-empty check).
    /// </summary>
    public string? ExpectedValue { get; set; }
    public FilterMatchMode MatchMode { get; set; } = FilterMatchMode.Contains;

    /// <summary>
    /// When true (in ParameterFilters), matches only if the parameter is absent or empty.
    /// </summary>
    public bool MustBeEmpty { get; set; } = false;
}

/// <summary>
/// Filtering criteria applied to elements of the target category.
/// </summary>
public sealed class FilterConditions
{
    public string? FamilyNamePattern { get; set; }
    public FilterMatchMode FamilyMatchMode { get; set; } = FilterMatchMode.Contains;

    public string? TypeNamePattern { get; set; }
    public FilterMatchMode TypeMatchMode { get; set; } = FilterMatchMode.Contains;

    public string? SystemNamePattern { get; set; }
    public FilterMatchMode SystemMatchMode { get; set; } = FilterMatchMode.Contains;

    /// <summary>
    /// Minimum visible segment length in millimeters (model units) for linear elements (pipes, ducts, cable trays, walls).
    /// 0 disables length filtering.
    /// </summary>
    public double MinSegmentLengthMm { get; set; } = 0.0;

    /// <summary>
    /// Specific filter for OST_Walls (e.g. separating Curtain walls from Basic/Stacked walls).
    /// </summary>
    public WallKindFilter WallKind { get; set; } = WallKindFilter.Any;

    /// <summary>
    /// Specific filter for OST_Floors (separating structural slabs from floor finishes).
    /// </summary>
    public FloorFunctionFilter FloorFunction { get; set; } = FloorFunctionFilter.Any;

    /// <summary>
    /// Specific filter for linear MEP elements (e.g. VerticalOnly to target risers on plan views).
    /// </summary>
    public SegmentOrientationFilter SegmentOrientation { get; set; } = SegmentOrientationFilter.Any;

    /// <summary>
    /// When true, matches only linear pipes/ducts having an unconnected lower endpoint (e.g. sewerage outlets "Выпуск").
    /// </summary>
    public bool RequireUnconnectedLowerEnd { get; set; } = false;

    /// <summary>
    /// Required non-empty parameters checked prior to creating a tag to prevent "?" or empty shelves.
    /// </summary>
    public List<ParameterRequirement> RequiredParameters { get; set; } = new();

    /// <summary>
    /// Optional parameter value filters (element must match all specified conditions).
    /// </summary>
    public List<ParameterRequirement> ParameterFilters { get; set; } = new();
}

/// <summary>
/// Single ADSK tagging rule inside a profile.
/// </summary>
public sealed class TaggingRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Новое правило";
    public bool IsEnabled { get; set; } = true;
    public int Priority { get; set; } = 100;

    /// <summary>
    /// BuiltInCategory name (e.g., "OST_DuctCurves", "OST_PipeCurves", "OST_MechanicalEquipment", or "MultiCategory").
    /// </summary>
    public string Category { get; set; } = "OST_PipeCurves";

    /// <summary>
    /// When Category == "MultiCategory", lists target BuiltInCategory names.
    /// </summary>
    public List<string> MultiCategories { get; set; } = new();

    public FilterConditions FilterConditions { get; set; } = new();
    public NestedElementMode NestedMode { get; set; } = NestedElementMode.IgnoreNested;

    /// <summary>
    /// Tag family and base type name.
    /// </summary>
    public string TagFamilyName { get; set; } = string.Empty;
    public string TagTypeName { get; set; } = string.Empty;

    /// <summary>
    /// Optional directional type names for Left / Right placement.
    /// </summary>
    public string? TagTypeLeft { get; set; }
    public string? TagTypeRight { get; set; }

    // Profiles created before this option have no stored value. Explicit false must survive reload.
    private bool? _respectSectionBox;
    public bool RespectSectionBox
    {
        get => _respectSectionBox ?? Id.EndsWith("-risers", StringComparison.OrdinalIgnoreCase);
        set => _respectSectionBox = value;
    }

    public bool HasLeader { get; set; } = true;
    public LeaderEndConditionMode LeaderEndCondition { get; set; } = LeaderEndConditionMode.Attached;
    public TagOrientationMode LeaderlessOrientation { get; set; } = TagOrientationMode.AlongElement;

    public AutoShelfMode AutoShelfMode { get; set; } = AutoShelfMode.ByTypeName;
    public string ShelfLengthParameterName { get; set; } = "Длина полки";
    public bool ShelfParameterIsModelUnits { get; set; } = false;

    /// <summary>
    /// Parameters concatenated/formatted to estimate rendered tag text width (e.g., ["Имя системы", "Размер"]).
    /// If empty, RequiredParameters are used to estimate text width.
    /// </summary>
    public List<string> TextPreviewParameters { get; set; } = new();
    public double FontHeightMm { get; set; } = 2.5;
    public double ShelfMarginMm { get; set; } = 2.0;

    public DeduplicationMode DeduplicationMode { get; set; } = DeduplicationMode.EveryElement;

    /// <summary>
    /// Parameter name used as key for OnePerMarkValuePerView or MultiLeaderGroup (e.g., "ADSK_Марка", "Имя системы").
    /// </summary>
    public string GroupingParameterName { get; set; } = "ADSK_Марка";
    public bool ScopeDeduplicationByRoom { get; set; } = false;

    /// <summary>
    /// Clustering radius in model millimeters for MultiLeaderGroup mode.
    /// </summary>
    public double MultiLeaderRadiusMm { get; set; } = 1200.0;

    /// <summary>
    /// Optional rule-level override for leader angle (degrees) and base leader length (sheet mm).
    /// Null means inherit from profile/view defaults.
    /// </summary>
    public double? ElbowLengthSheetMm { get; set; }
    public double ResolveElbowLength(ProfileGeometrySettings geometry)
    {
        var mm = ElbowLengthSheetMm ?? geometry.ElbowLengthSheetMm;
        if (!double.IsFinite(mm) || mm <= 0)
            throw new ArgumentOutOfRangeException(nameof(ElbowLengthSheetMm), "Длина локтя должна быть больше нуля.");
        return mm;
    }

    public double? CollisionBufferSheetMm { get; set; }
    public double? ExtensionStepSheetMm { get; set; }
    public int? MaxExtensionIterations { get; set; }
    public double? SectionVerticalStepSheetMm { get; set; }
    public double? LeaderAngleDegrees { get; set; }
    public double? LeaderLengthSheetMm { get; set; }

    /// <summary>
    /// Optional rule-level preferred sector search order (e.g. LeftUp for R, RightDown for ПМ on 3D schemes).
    /// </summary>
    public List<PlacementSector>? PreferredSectors { get; set; }

    /// <summary>
    /// Optional fallback estimated tag box size (sheet mm) before Revit regeneration adjusts exact bbox.
    /// </summary>
    public double EstimatedTagHeightSheetMm { get; set; } = 6.0;

    /// <summary>
    /// When true, places the leader tip on the element's open terminal endpoint rather than midpoint (e.g. "Выпуск").
    /// </summary>
    public bool AnchorAtTerminalEnd { get; set; } = false;
}
