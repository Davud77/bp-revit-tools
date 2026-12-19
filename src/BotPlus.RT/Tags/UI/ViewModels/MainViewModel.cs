using System.Collections.ObjectModel;
using System.Windows;
using BotPlus.RT.Tags.Core.Models;
using BotPlus.RT.Tags.Core.Services;
using BotPlus.RT.Tags.RevitApi;

namespace BotPlus.RT.Tags.UI.ViewModels;

public sealed class MainViewModel : ViewModelBase
{
    private readonly ProfileConfigurationStore _store;
    private readonly ProfileSerializer _serializer;

    private TaggingProfile? _selectedProfile;
    private RuleEditorViewModel? _selectedRule;

    public ObservableCollection<TaggingProfile> Profiles { get; } = new();
    public ObservableCollection<RuleEditorViewModel> Rules { get; } = new();
    private readonly IReadOnlyDictionary<string, string[]> _types;
    public IReadOnlyList<string> AvailableTagFamilies { get; }

    public string ActiveViewName { get; }
    public int SelectedBrowserViewsCount { get; }
    public bool HasSelectedBrowserViews => SelectedBrowserViewsCount > 0;
    public string SelectedViewsButtonText => $"Выбранные виды ({SelectedBrowserViewsCount})";

    private readonly Dictionary<string, string> _targets = new();
    private string _status = "Выберите профиль и запустите расстановку";
    public string Status { get => _status; internal set => SetProperty(ref _status, value); }
    public string TargetLabel => SelectedProfile != null && _targets.TryGetValue(SelectedProfile.Id, out var label)
        ? label : ActiveViewName;
    public bool CanUpdate => SelectedProfile != null && _targets.ContainsKey(SelectedProfile.Id);
    internal event Action<ExecutionScopeMode>? Requested;

    internal void RememberRun(string label)
    {
        _targets[SelectedProfile!.Id] = label;
        OnPropertyChanged(nameof(TargetLabel));
        OnPropertyChanged(nameof(CanUpdate));
        RelayCommand.RaiseCanExecuteChanged();
    }

    public static IReadOnlyList<string> StandardCategories { get; } = new[]
    {
        "OST_DuctCurves",
        "OST_FlexDuctCurves",
        "OST_DuctAccessory",
        "OST_DuctTerminal",
        "OST_DuctFitting",
        "OST_DuctInsulations",
        "OST_PipeCurves",
        "OST_FlexPipeCurves",
        "OST_PipeAccessory",
        "OST_PipeFitting",
        "OST_PipeInsulations",
        "OST_PlumbingFixtures",
        "OST_MechanicalEquipment",
        "OST_Sprinklers",
        "OST_LightingFixtures",
        "OST_ElectricalFixtures",
        "OST_ElectricalEquipment",
        "OST_CableTray",
        "OST_Conduit",
        "OST_Walls",
        "OST_Floors",
        "OST_Doors",
        "OST_Windows",
        "OST_Rooms",
        "OST_MEPSpaces",
        "OST_GenericModel",
        "MultiCategory"
    };

    public static Array NestedModes => Enum.GetValues(typeof(NestedElementMode));
    public static Array LeaderEndModes => Enum.GetValues(typeof(LeaderEndConditionMode));
    public static Array OrientationModes => Enum.GetValues(typeof(TagOrientationMode));
    public static Array ShelfModes => Enum.GetValues(typeof(AutoShelfMode));
    public static IReadOnlyDictionary<DeduplicationMode, string> DeduplicationModes { get; } =
        new Dictionary<DeduplicationMode, string>
        {
            [DeduplicationMode.EveryElement] = "Отдельная марка для каждого элемента",
            [DeduplicationMode.OnePerMarkValuePerView] = "Одна марка на каждое значение параметра",
            [DeduplicationMode.OnePerRiserColumn] = "Одна марка на стояк",
            [DeduplicationMode.MultiLeaderGroup] = "Общая марка с несколькими выносками"
        };
    public static Array WallKinds => Enum.GetValues(typeof(WallKindFilter));
    public static Array FloorFunctions => Enum.GetValues(typeof(FloorFunctionFilter));
    public static Array SegmentOrientations => Enum.GetValues(typeof(SegmentOrientationFilter));

    public MainViewModel(
        ProfileConfigurationStore store,
        ProfileSerializer serializer,
        string activeViewName,
        int selectedBrowserViewsCount,
        IReadOnlyDictionary<string, string[]> availableTagFamilies)
    {
        _store = store;
        _serializer = serializer;
        ActiveViewName = activeViewName;
        SelectedBrowserViewsCount = selectedBrowserViewsCount;
        _types = availableTagFamilies;
        AvailableTagFamilies = _types.Keys.OrderBy(n => n).ToArray();

        foreach (var p in _store.Profiles)
        {
            Profiles.Add(p);
        }

        SelectedProfile = Profiles.FirstOrDefault(p => p.Id == _store.ActiveProfileId) ?? Profiles.FirstOrDefault();

        AddProfileCommand = new RelayCommand(AddProfile);
        DuplicateProfileCommand = new RelayCommand(DuplicateProfile, () => SelectedProfile != null);
        EditProfileCommand = new RelayCommand(EditProfile, () => SelectedProfile != null);
        DeleteProfileCommand = new RelayCommand(DeleteProfile, () => SelectedProfile != null && Profiles.Count > 1);
        SaveProfilesCommand = new RelayCommand(SaveProfiles);

        AddRuleCommand = new RelayCommand(AddRule, () => SelectedProfile != null);
        DuplicateRuleCommand = new RelayCommand(DuplicateRule, () => SelectedProfile != null && SelectedRule != null);
        DeleteRuleCommand = new RelayCommand(DeleteRule, () => SelectedProfile != null && SelectedRule != null);

        RunActiveViewCommand = new RelayCommand(() => Requested?.Invoke(ExecutionScopeMode.ActiveView), () => SelectedProfile != null);
        RunSelectedViewsCommand = new RelayCommand(() => Requested?.Invoke(ExecutionScopeMode.SelectedViewsInBrowser), () => SelectedProfile != null && HasSelectedBrowserViews);
        ClearHighlightCommand = new RelayCommand(() => Requested?.Invoke(ExecutionScopeMode.ClearHighlight));
        UpdateCommand = new RelayCommand(() => Requested?.Invoke(ExecutionScopeMode.Update), () => CanUpdate);
    }

    public TaggingProfile? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (SetProperty(ref _selectedProfile, value))
            {
                _store.ActiveProfileId = value?.Id;
                OnPropertyChanged(nameof(TargetLabel));
                OnPropertyChanged(nameof(CanUpdate));
                Status = CanUpdate ? "Измените настройки и нажмите «Обновить»" : "Запустите расстановку для выбранного профиля";
                ReloadRulesCollection();
                NotifyProfilePropertiesChanged();
            }
        }
    }

    public RuleEditorViewModel? SelectedRule
    {
        get => _selectedRule;
        set
        {
            SetProperty(ref _selectedRule, value);
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    // Profile-level properties surfaced cleanly for XAML binding
    public string ProfileName
    {
        get => SelectedProfile?.Name ?? string.Empty;
        set { if (SelectedProfile != null) { SelectedProfile.Name = value; OnPropertyChanged(); } }
    }

    public bool AutoLock3DViews
    {
        get => SelectedProfile?.AutoLock3DViews ?? false;
        set { if (SelectedProfile != null) { SelectedProfile.AutoLock3DViews = value; OnPropertyChanged(); } }
    }

    public bool IncludeLinkedElements
    {
        get => SelectedProfile?.IncludeLinkedElements ?? false;
        set { if (SelectedProfile != null) { SelectedProfile.IncludeLinkedElements = value; OnPropertyChanged(); } }
    }

    public int SkipTaggedMode
    {
        get => SelectedProfile?.SkipAlreadyTaggedByAnyFamily == true ? 2 :
            SelectedProfile?.SkipAlreadyTaggedBySameFamily == true ? 1 : 0;
        set
        {
            if (SelectedProfile == null || value is < 0 or > 2) return;
            SelectedProfile.SkipAlreadyTaggedByAnyFamily = value == 2;
            SelectedProfile.SkipAlreadyTaggedBySameFamily = value == 1;
            OnPropertyChanged();
        }
    }

    public double LeaderAngleDegrees
    {
        get
        {
            if (SelectedProfile == null) return 45.0;
            return SelectedProfile.TargetViewKind == ViewCategoryKind.Axonometric3D
                ? SelectedProfile.Geometry.AxoLeaderAngleDegrees
                : SelectedProfile.Geometry.PlanLeaderAngleDegrees;
        }
        set
        {
            if (SelectedProfile == null) return;
            if (SelectedProfile.TargetViewKind == ViewCategoryKind.Axonometric3D)
                SelectedProfile.Geometry.AxoLeaderAngleDegrees = value;
            else
                SelectedProfile.Geometry.PlanLeaderAngleDegrees = value;
            OnPropertyChanged();
        }
    }

    public double LeaderLengthSheetMm
    {
        get
        {
            if (SelectedProfile == null) return 12.0;
            return SelectedProfile.TargetViewKind == ViewCategoryKind.Axonometric3D
                ? SelectedProfile.Geometry.AxoLeaderLengthSheetMm
                : SelectedProfile.Geometry.PlanLeaderLengthSheetMm;
        }
        set
        {
            if (SelectedProfile == null) return;
            if (SelectedProfile.TargetViewKind == ViewCategoryKind.Axonometric3D)
                SelectedProfile.Geometry.AxoLeaderLengthSheetMm = value;
            else
                SelectedProfile.Geometry.PlanLeaderLengthSheetMm = value;
            OnPropertyChanged();
        }
    }

    public double CollisionBufferSheetMm
    {
        get => SelectedProfile?.Geometry.CollisionBufferSheetMm ?? 1.5;
        set { if (SelectedProfile != null) { SelectedProfile.Geometry.CollisionBufferSheetMm = value; OnPropertyChanged(); } }
    }

    public double ExtensionStepSheetMm
    {
        get => SelectedProfile?.Geometry.ExtensionStepSheetMm ?? 5.0;
        set { if (SelectedProfile != null) { SelectedProfile.Geometry.ExtensionStepSheetMm = value; OnPropertyChanged(); } }
    }

    public int MaxExtensionIterations
    {
        get => SelectedProfile?.Geometry.MaxExtensionIterations ?? 4;
        set { if (SelectedProfile != null) { SelectedProfile.Geometry.MaxExtensionIterations = value; OnPropertyChanged(); } }
    }

    public double SectionVerticalStepSheetMm
    {
        get => SelectedProfile?.Geometry.SectionVerticalStepSheetMm ?? 7.5;
        set { if (SelectedProfile != null) { SelectedProfile.Geometry.SectionVerticalStepSheetMm = value; OnPropertyChanged(); } }
    }

    public string CollisionColorHex
    {
        get
        {
            if (SelectedProfile == null) return "#FF4040";
            var c = SelectedProfile.CollisionHighlightColor;
            return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        }
        set
        {
            if (SelectedProfile == null || string.IsNullOrWhiteSpace(value)) return;
            var hex = value.Trim().TrimStart('#');
            if (hex.Length == 6 &&
                byte.TryParse(hex[..2], System.Globalization.NumberStyles.HexNumber, null, out var r) &&
                byte.TryParse(hex[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g) &&
                byte.TryParse(hex[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b))
            {
                SelectedProfile.CollisionHighlightColor = new RgbColorSetting { R = r, G = g, B = b };
                OnPropertyChanged();
            }
        }
    }

    public RelayCommand AddProfileCommand { get; }
    public RelayCommand DuplicateProfileCommand { get; }
    public RelayCommand EditProfileCommand { get; }
    public RelayCommand DeleteProfileCommand { get; }
    public RelayCommand SaveProfilesCommand { get; }

    public RelayCommand AddRuleCommand { get; }
    public RelayCommand DuplicateRuleCommand { get; }
    public RelayCommand DeleteRuleCommand { get; }

    public RelayCommand RunActiveViewCommand { get; }
    public RelayCommand RunSelectedViewsCommand { get; }
    public RelayCommand ClearHighlightCommand { get; }
    public RelayCommand UpdateCommand { get; }

    private void ReloadRulesCollection()
    {
        Rules.Clear();
        if (SelectedProfile != null)
        {
            foreach (var r in SelectedProfile.Rules.OrderBy(r => r.Priority))
            {
                Rules.Add(new RuleEditorViewModel(r, _types));
            }
        }
        SelectedRule = Rules.FirstOrDefault();
    }

    private void NotifyProfilePropertiesChanged()
    {
        OnPropertyChanged(nameof(ProfileName));
        OnPropertyChanged(nameof(AutoLock3DViews));
        OnPropertyChanged(nameof(IncludeLinkedElements));
        OnPropertyChanged(nameof(SkipTaggedMode));
        OnPropertyChanged(nameof(LeaderAngleDegrees));
        OnPropertyChanged(nameof(LeaderLengthSheetMm));
        OnPropertyChanged(nameof(CollisionBufferSheetMm));
        OnPropertyChanged(nameof(ExtensionStepSheetMm));
        OnPropertyChanged(nameof(MaxExtensionIterations));
        OnPropertyChanged(nameof(SectionVerticalStepSheetMm));
        OnPropertyChanged(nameof(CollisionColorHex));
        RelayCommand.RaiseCanExecuteChanged();
    }

    internal Func<string, string, ViewCategoryKind, (string Name, ViewCategoryKind Kind)?>? RequestProfileDetails { get; set; }

    private void AddProfile()
    {
        if (RequestProfileDetails?.Invoke("Новый профиль", $"Профиль {Profiles.Count + 1}", ViewCategoryKind.Plan) is not { } details) return;
        SelectNewProfile(new TaggingProfile { Name = details.Name, TargetViewKind = details.Kind });
    }

    private void DuplicateProfile()
    {
        if (SelectedProfile is not { } source ||
            RequestProfileDetails?.Invoke("Копирование профиля", $"{source.Name} (копия)", source.TargetViewKind) is not { } details) return;
        var copy = _serializer.ImportProfileFromJson(_serializer.ExportProfileToJson(source));
        copy.Id = Guid.NewGuid().ToString("N")[..8];
        copy.Name = details.Name;
        copy.TargetViewKind = details.Kind;
        SelectNewProfile(copy);
    }

    private void SelectNewProfile(TaggingProfile profile)
    {
        _store.Profiles.Add(profile);
        Profiles.Add(profile);
        SelectedProfile = profile;
    }

    private void EditProfile()
    {
        if (SelectedProfile is not { } profile ||
            RequestProfileDetails?.Invoke("Редактирование профиля", profile.Name, profile.TargetViewKind) is not { } details) return;
        profile.Name = details.Name;
        profile.TargetViewKind = details.Kind;
        NotifyProfilePropertiesChanged();
    }

    private void DeleteProfile()
    {
        if (SelectedProfile == null || Profiles.Count <= 1) return;
        var toRemove = SelectedProfile;
        var idx = Profiles.IndexOf(toRemove);
        _store.Profiles.Remove(toRemove);
        Profiles.Remove(toRemove);
        SelectedProfile = Profiles[Math.Max(0, idx - 1)];
    }

    private void SaveProfiles()
    {
        _serializer.SaveStore(_store);
        MessageBox.Show("Настройки профилей сохранены.", "BotPlus RT · Марки", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void AddRule()
    {
        if (SelectedProfile == null) return;
        var rule = new TaggingRule
        {
            AutoShelfMode = AutoShelfMode.None,
            Name = $"Новое правило ({SelectedProfile.Rules.Count + 1})",
            Priority = (SelectedProfile.Rules.Count + 1) * 10
        };
        SelectedProfile.Rules.Add(rule);
        var vm = new RuleEditorViewModel(rule, _types);
        Rules.Add(vm);
        SelectedRule = vm;
    }

    private void DuplicateRule()
    {
        if (SelectedProfile == null || SelectedRule == null) return;
        var src = SelectedRule.Model;
        var copy = new TaggingRule
        {
            Name = $"{src.Name} (копия)",
            IsEnabled = src.IsEnabled,
            Priority = src.Priority + 1,
            Category = src.Category,
            MultiCategories = new List<string>(src.MultiCategories),
            NestedMode = src.NestedMode,
            TagFamilyName = src.TagFamilyName,
            TagTypeName = src.TagTypeName,
            TagTypeLeft = src.TagTypeLeft,
            TagTypeRight = src.TagTypeRight,
            ElbowLengthSheetMm = src.ElbowLengthSheetMm,
            LeaderLengthSheetMm = src.LeaderLengthSheetMm,
            LeaderAngleDegrees = src.LeaderAngleDegrees,
            HasLeader = src.HasLeader,
            LeaderEndCondition = src.LeaderEndCondition,
            LeaderlessOrientation = src.LeaderlessOrientation,
            AutoShelfMode = src.AutoShelfMode,
            ShelfLengthParameterName = src.ShelfLengthParameterName,
            ShelfParameterIsModelUnits = src.ShelfParameterIsModelUnits,
            TextPreviewParameters = new List<string>(src.TextPreviewParameters),
            FontHeightMm = src.FontHeightMm,
            ShelfMarginMm = src.ShelfMarginMm,
            DeduplicationMode = src.DeduplicationMode,
            GroupingParameterName = src.GroupingParameterName,
            ScopeDeduplicationByRoom = src.ScopeDeduplicationByRoom,
            MultiLeaderRadiusMm = src.MultiLeaderRadiusMm,
            FilterConditions = new FilterConditions
            {
                FamilyNamePattern = src.FilterConditions.FamilyNamePattern,
                FamilyMatchMode = src.FilterConditions.FamilyMatchMode,
                TypeNamePattern = src.FilterConditions.TypeNamePattern,
                TypeMatchMode = src.FilterConditions.TypeMatchMode,
                SystemNamePattern = src.FilterConditions.SystemNamePattern,
                SystemMatchMode = src.FilterConditions.SystemMatchMode,
                MinSegmentLengthMm = src.FilterConditions.MinSegmentLengthMm,
                WallKind = src.FilterConditions.WallKind,
                FloorFunction = src.FilterConditions.FloorFunction,
                RequiredParameters = src.FilterConditions.RequiredParameters
                    .Select(r => new ParameterRequirement { ParameterName = r.ParameterName, Scope = r.Scope })
                    .ToList()
            }
        };
        SelectedProfile.Rules.Add(copy);
        var vm = new RuleEditorViewModel(copy, _types);
        Rules.Add(vm);
        SelectedRule = vm;
    }

    private void DeleteRule()
    {
        if (SelectedProfile == null || SelectedRule == null) return;
        SelectedProfile.Rules.Remove(SelectedRule.Model);
        Rules.Remove(SelectedRule);
        SelectedRule = Rules.FirstOrDefault();
    }
}
