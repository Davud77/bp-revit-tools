using System.ComponentModel;

namespace BotPlus.RT.Tags.Core.Models;

/// <summary>
/// Geometry, leader, and collision avoidance settings for a profile.
/// </summary>
public sealed class ProfileGeometrySettings
{
    public double ElbowLengthSheetMm { get; set; } = 1.0;

    // Plan settings
    public double PlanLeaderAngleDegrees { get; set; } = 45.0;
    public double PlanLeaderLengthSheetMm { get; set; } = 7.0;

    // 3D / Axonometric settings
    public double AxoLeaderAngleDegrees { get; set; } = 60.0;
    public double AxoLeaderLengthSheetMm { get; set; } = 12.0;
    public double AxoLadderStepSheetMm { get; set; } = 6.5;

    // Section / Detail settings
    public double SectionColumnOffsetSheetMm { get; set; } = 7.0;
    public double SectionVerticalStepSheetMm { get; set; } = 7.0;

    // Collision avoidance
    public double CollisionBufferSheetMm { get; set; } = 1.0;
    public double ExtensionStepSheetMm { get; set; } = 3.5;
    public int MaxExtensionIterations { get; set; } = 5;

    public List<PlacementSector> SectorSearchOrder { get; set; } = new()
    {
        PlacementSector.RightUp,
        PlacementSector.LeftUp,
        PlacementSector.RightDown,
        PlacementSector.LeftDown
    };

    public bool AvoidExistingTags { get; set; } = true;
    public bool AvoidTextNotes { get; set; } = true;
    public bool AvoidDimensions { get; set; } = true;
    public bool AvoidGrids { get; set; } = true;
    public bool AvoidCropBoxBoundary { get; set; } = true;
    public bool AvoidModelElements { get; set; } = true;

    public CollisionPriorityWeights PriorityWeights { get; set; } = new();
}

/// <summary>
/// Relative penalty weights when no 100%-clean placement exists.
/// Higher weight = higher protection priority (avoided first).
/// </summary>
public sealed class CollisionPriorityWeights
{
    public double TagOverlapsTagOrText { get; set; } = 1000.0;
    public double TagOverlapsRiserOrEquip { get; set; } = 800.0;
    public double TagOutsideCropBox { get; set; } = 500.0;
    public double TagOverlapsPipeOrModel { get; set; } = 250.0;
    public double LeaderCrossesTagOrText { get; set; } = 150.0;
    public double LeaderCrossesAnotherLeader { get; set; } = 120.0;
    public double LeaderCrossesRiser { get; set; } = 90.0;
    public double LeaderCrossesPipeOrModel { get; set; } = 45.0;
    public double ExtensionDistanceStep { get; set; } = 2.0;
    public double SlideFromMidpoint { get; set; } = 0.25;
}

/// <summary>
/// RGB color specification for highlighting unresolved collision tags via OverrideGraphicSettings.
/// </summary>
public sealed class RgbColorSetting
{
    public byte R { get; set; } = 255;
    public byte G { get; set; } = 64;
    public byte B { get; set; } = 64;
}

/// <summary>
/// Complete tagging configuration profile (Plan / Axonometric / Section + Discipline presets).
/// </summary>
public sealed class TaggingProfile : INotifyPropertyChanged
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    private string _name = "Новый профиль";
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Name
    {
        get => _name;
        set
        {
            if (_name == value) return;
            _name = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        }
    }
    public string Discipline { get; set; } = "Общий";
    public string Description { get; set; } = string.Empty;

    public ViewCategoryKind TargetViewKind { get; set; } = ViewCategoryKind.Plan;
    public bool AutoLock3DViews { get; set; } = false;
    public bool IncludeLinkedElements { get; set; } = false;
    public bool SkipAlreadyTaggedByAnyFamily { get; set; }
    public bool SkipAlreadyTaggedBySameFamily { get; set; } = true;

    public RgbColorSetting CollisionHighlightColor { get; set; } = new();
    public ProfileGeometrySettings Geometry { get; set; } = new();
    public List<TaggingRule> Rules { get; set; } = new();
}

/// <summary>
/// Root container persisted to external JSON configuration file.
/// </summary>
public sealed class ProfileConfigurationStore
{
    public int SchemaVersion { get; set; } = 1;
    public string? ActiveProfileId { get; set; }
    public List<TaggingProfile> Profiles { get; set; } = new();
}
