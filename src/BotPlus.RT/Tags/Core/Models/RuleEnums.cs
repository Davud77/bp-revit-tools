using System.Text.Json.Serialization;

namespace BotPlus.RT.Tags.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ViewCategoryKind
{
    Plan,
    Axonometric3D,
    SectionOrDetail
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum NestedElementMode
{
    IgnoreNested,
    OnlyNested,
    All
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LeaderEndConditionMode
{
    Attached,
    Free
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AutoShelfMode
{
    None,
    ByTypeName,
    ByInstanceParameter
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DeduplicationMode
{
    EveryElement,
    OnePerMarkValuePerView,
    MultiLeaderGroup,
    OnePerRiserColumn,
    CollectorBranches
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TagOrientationMode
{
    Horizontal,
    Vertical,
    AlongElement
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WallKindFilter
{
    Any,
    ExcludeCurtain,
    OnlyCurtain
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FloorFunctionFilter
{
    Any,
    StructuralOnly,
    FinishOrNonStructuralOnly
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SegmentOrientationFilter
{
    Any,
    VerticalOnly,
    HorizontalOnly
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FilterMatchMode
{
    Contains,
    Regex,
    Equals
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ParameterScope
{
    InstanceOrType,
    InstanceOnly,
    TypeOnly
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PlacementSector
{
    RightUp,
    LeftUp,
    RightDown,
    LeftDown
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SkipReason
{
    AlreadyTagged,
    MissingRequiredParameter,
    EmptyRequiredParameter,
    FilteredOut,
    TooShortSegment,
    OutsideCropBox,
    TagSymbolNotFound,
    PlacementFailed
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ViewSkipReason
{
    UnsupportedViewType,
    ViewTemplate,
    Unlocked3DViewDeclined,
    NoMatchingRules,
    Error
}
