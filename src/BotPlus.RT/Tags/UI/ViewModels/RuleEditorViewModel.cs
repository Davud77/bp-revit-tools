using BotPlus.RT.Tags.Core.Models;

namespace BotPlus.RT.Tags.UI.ViewModels;

/// <summary>
/// Editable wrapper around TaggingRule for WPF DataGrid and detail panel binding.
/// </summary>
public sealed class RuleEditorViewModel : ViewModelBase
{
    public TaggingRule Model { get; }

    private readonly IReadOnlyDictionary<string, string[]> _types;
    public string[] AvailableTypes => (Model.TagFamilyName ?? string.Empty)
        .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .SelectMany(f => _types.TryGetValue(f, out var types) ? types : Array.Empty<string>())
        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t).ToArray();

    private readonly TaggingProfile _profile;

    public RuleEditorViewModel(TaggingRule model, IReadOnlyDictionary<string, string[]> types, TaggingProfile profile)
    {
        _profile = profile;
        Model = model;
        _types = types;
    }

    public bool IsEnabled
    {
        get => Model.IsEnabled;
        set { Model.IsEnabled = value; OnPropertyChanged(); }
    }

    public int Priority
    {
        get => Model.Priority;
        set { Model.Priority = value; OnPropertyChanged(); }
    }

    public string Name
    {
        get => Model.Name;
        set { Model.Name = value; OnPropertyChanged(); }
    }

    public string Category
    {
        get => MainViewModel.CategoryLabel(Model.Category);
        set { Model.Category = MainViewModel.CategoryKey(value); OnPropertyChanged(); }
    }

    public string MultiCategoriesText
    {
        get => string.Join(", ", Model.MultiCategories.Select(MainViewModel.CategoryLabel));
        set
        {
            Model.MultiCategories = ParseCsv(value).Select(MainViewModel.CategoryKey).ToList();
            OnPropertyChanged();
        }
    }

    public string? FamilyNamePattern
    {
        get => Model.FilterConditions.FamilyNamePattern;
        set { Model.FilterConditions.FamilyNamePattern = NullIfBlank(value); OnPropertyChanged(); }
    }

    public string? TypeNamePattern
    {
        get => Model.FilterConditions.TypeNamePattern;
        set { Model.FilterConditions.TypeNamePattern = NullIfBlank(value); OnPropertyChanged(); }
    }

    public string? SystemNamePattern
    {
        get => Model.FilterConditions.SystemNamePattern;
        set { Model.FilterConditions.SystemNamePattern = NullIfBlank(value); OnPropertyChanged(); }
    }

    public FilterMatchMode SystemMatchMode
    {
        get => Model.FilterConditions.SystemMatchMode;
        set { Model.FilterConditions.SystemMatchMode = value; OnPropertyChanged(); }
    }

    public double MinSegmentLengthMm
    {
        get => Model.FilterConditions.MinSegmentLengthMm;
        set { Model.FilterConditions.MinSegmentLengthMm = value; OnPropertyChanged(); }
    }

    public SegmentOrientationFilter SegmentOrientation
    {
        get => Model.FilterConditions.SegmentOrientation;
        set { Model.FilterConditions.SegmentOrientation = value; OnPropertyChanged(); }
    }

    internal void RefreshViewDefaults()
    {
        OnPropertyChanged(nameof(LeaderAngleDegrees));
        OnPropertyChanged(nameof(LeaderLengthSheetMm));
    }

    private bool IsAxo => _profile.TargetViewKind == ViewCategoryKind.Axonometric3D;

    public double? LeaderAngleDegrees
    {
        get => Model.LeaderAngleDegrees ?? (IsAxo ? _profile.Geometry.AxoLeaderAngleDegrees : _profile.Geometry.PlanLeaderAngleDegrees);
        set { Model.LeaderAngleDegrees = value; OnPropertyChanged(); }
    }

    public double? LeaderLengthSheetMm
    {
        get => Model.LeaderLengthSheetMm ?? (IsAxo ? _profile.Geometry.AxoLeaderLengthSheetMm : _profile.Geometry.PlanLeaderLengthSheetMm);
        set { Model.LeaderLengthSheetMm = value; OnPropertyChanged(); }
    }

    public double? ElbowLengthSheetMm
    {
        get => Model.ElbowLengthSheetMm ?? _profile.Geometry.ElbowLengthSheetMm;
        set { Model.ElbowLengthSheetMm = value; OnPropertyChanged(); }
    }

    public double? CollisionBufferSheetMm
    {
        get => Model.CollisionBufferSheetMm ?? _profile.Geometry.CollisionBufferSheetMm;
        set { Model.CollisionBufferSheetMm = value; OnPropertyChanged(); }
    }

    public double? ExtensionStepSheetMm
    {
        get => Model.ExtensionStepSheetMm ?? _profile.Geometry.ExtensionStepSheetMm;
        set { Model.ExtensionStepSheetMm = value; OnPropertyChanged(); }
    }

    public int? MaxExtensionIterations
    {
        get => Model.MaxExtensionIterations ?? _profile.Geometry.MaxExtensionIterations;
        set { Model.MaxExtensionIterations = value; OnPropertyChanged(); }
    }

    public double? SectionVerticalStepSheetMm
    {
        get => Model.SectionVerticalStepSheetMm ?? _profile.Geometry.SectionVerticalStepSheetMm;
        set { Model.SectionVerticalStepSheetMm = value; OnPropertyChanged(); }
    }

    public WallKindFilter WallKind
    {
        get => Model.FilterConditions.WallKind;
        set { Model.FilterConditions.WallKind = value; OnPropertyChanged(); }
    }

    public FloorFunctionFilter FloorFunction
    {
        get => Model.FilterConditions.FloorFunction;
        set { Model.FilterConditions.FloorFunction = value; OnPropertyChanged(); }
    }

    public NestedElementMode NestedMode
    {
        get => Model.NestedMode;
        set { Model.NestedMode = value; OnPropertyChanged(); }
    }

    public string TagFamilyName
    {
        get => Model.TagFamilyName;
        set
        {
            if (Model.TagFamilyName == value) return;
            Model.TagFamilyName = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AvailableTypes));
            if (string.IsNullOrWhiteSpace(value) || !_types.TryGetValue(value, out var types)) return;
            if (!types.Contains(Model.TagTypeName, StringComparer.OrdinalIgnoreCase))
                TagTypeName = types.Length == 1 ? types[0] : string.Empty;
            if (!types.Contains(Model.TagTypeLeft, StringComparer.OrdinalIgnoreCase)) TagTypeLeft = null;
            if (!types.Contains(Model.TagTypeRight, StringComparer.OrdinalIgnoreCase)) TagTypeRight = null;
        }
    }

    public string TagTypeName
    {
        get => Model.TagTypeName;
        set { Model.TagTypeName = value; OnPropertyChanged(); }
    }

    public string? TagTypeLeft
    {
        get => Model.TagTypeLeft;
        set { Model.TagTypeLeft = NullIfBlank(value); OnPropertyChanged(); }
    }

    public string? TagTypeRight
    {
        get => Model.TagTypeRight;
        set { Model.TagTypeRight = NullIfBlank(value); OnPropertyChanged(); }
    }

    public bool RespectSectionBox
    {
        get => Model.RespectSectionBox;
        set { Model.RespectSectionBox = value; OnPropertyChanged(); }
    }

    public bool HasLeader
    {
        get => Model.HasLeader;
        set { Model.HasLeader = value; if (!value) CombineTags = false; OnPropertyChanged(); }
    }

    public LeaderEndConditionMode LeaderEndCondition
    {
        get => Model.LeaderEndCondition;
        set { Model.LeaderEndCondition = value; OnPropertyChanged(); }
    }

    public TagOrientationMode LeaderlessOrientation
    {
        get => Model.LeaderlessOrientation;
        set { Model.LeaderlessOrientation = value; OnPropertyChanged(); }
    }

    public int ShelfModeIndex
    {
        get => (int)Model.AutoShelfMode;
        set { if (value is >= 0 and <= 2) { Model.AutoShelfMode = (AutoShelfMode)value; OnPropertyChanged(); } }
    }

    public AutoShelfMode AutoShelfMode
    {
        get => Model.AutoShelfMode;
        set { Model.AutoShelfMode = value; OnPropertyChanged(); }
    }

    public string ShelfLengthParameterName
    {
        get => Model.ShelfLengthParameterName;
        set { Model.ShelfLengthParameterName = value; OnPropertyChanged(); }
    }

    public double FontHeightMm
    {
        get => Model.FontHeightMm;
        set { Model.FontHeightMm = value; OnPropertyChanged(); }
    }

    public double ShelfMarginMm
    {
        get => Model.ShelfMarginMm;
        set { Model.ShelfMarginMm = value; OnPropertyChanged(); }
    }

    public DeduplicationMode DeduplicationMode
    {
        get => Model.DeduplicationMode;
        set
        {
            Model.DeduplicationMode = value;
            if (CombineTags || value == DeduplicationMode.CollectorBranches) HasLeader = true;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CombineTags));
        }
    }

    public bool CombineTags
    {
        get => DeduplicationMode == DeduplicationMode.MultiLeaderGroup;
        set
        {
            if (value != CombineTags)
                DeduplicationMode = value ? DeduplicationMode.MultiLeaderGroup : DeduplicationMode.EveryElement;
        }
    }

    public string GroupingParameterName
    {
        get => Model.GroupingParameterName;
        set { Model.GroupingParameterName = value; OnPropertyChanged(); }
    }

    public bool ScopeDeduplicationByRoom
    {
        get => Model.ScopeDeduplicationByRoom;
        set { Model.ScopeDeduplicationByRoom = value; OnPropertyChanged(); }
    }

    public double MultiLeaderRadiusMm
    {
        get => Model.MultiLeaderRadiusMm;
        set { Model.MultiLeaderRadiusMm = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// Formatted string for editing required parameters, e.g.: "Имя системы:э, ADSK_Марка:э|т, Ширина:т".
    /// </summary>
    public string RequiredParametersText
    {
        get => string.Join(", ", Model.FilterConditions.RequiredParameters.Select(FormatReq));
        set
        {
            Model.FilterConditions.RequiredParameters = ParseRequiredParameters(value);
            OnPropertyChanged();
        }
    }

    public string TextPreviewParametersText
    {
        get => string.Join(", ", Model.TextPreviewParameters);
        set
        {
            Model.TextPreviewParameters = ParseCsv(value);
            OnPropertyChanged();
        }
    }

    private static string FormatReq(ParameterRequirement req)
    {
        var suffix = req.Scope switch
        {
            ParameterScope.InstanceOnly => ":э",
            ParameterScope.TypeOnly => ":т",
            _ => ""
        };
        return $"{req.ParameterName}{suffix}";
    }

    private static List<ParameterRequirement> ParseRequiredParameters(string? raw)
    {
        var list = new List<ParameterRequirement>();
        foreach (var token in ParseCsv(raw))
        {
            var idx = token.LastIndexOf(':');
            if (idx > 0)
            {
                var name = token[..idx].Trim();
                var scopeRaw = token[(idx + 1)..].Trim().ToLowerInvariant();
                var scope = scopeRaw switch
                {
                    "э" or "inst" or "instance" => ParameterScope.InstanceOnly,
                    "т" or "type" => ParameterScope.TypeOnly,
                    _ => ParameterScope.InstanceOrType
                };
                if (!string.IsNullOrWhiteSpace(name))
                {
                    list.Add(new ParameterRequirement { ParameterName = name, Scope = scope });
                }
            }
            else
            {
                list.Add(new ParameterRequirement { ParameterName = token, Scope = ParameterScope.InstanceOrType });
            }
        }
        return list;
    }

    private static List<string> ParseCsv(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new List<string>();
        }
        return raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
