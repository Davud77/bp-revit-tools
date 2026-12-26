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

    public string ActiveViewName { get; private set; }
    public int SelectedBrowserViewsCount { get; private set; }
    public bool HasSelectedBrowserViews => SelectedBrowserViewsCount > 0;
    public bool FromSheet { get; private set; }
    public string SelectedViewsButtonText => FromSheet ? $"На выбранных экранах ({SelectedBrowserViewsCount})" : $"На выбранных видах ({SelectedBrowserViewsCount})";

    internal void SetViewSelection(string label,int count,bool fromSheet)
    {
        ActiveViewName=label;
        SelectedBrowserViewsCount=count;
        FromSheet=fromSheet;
        _targets.Clear();
        Status=string.Empty;
        foreach (var name in new[]{nameof(ActiveViewName),nameof(TargetLabel),nameof(SelectedBrowserViewsCount),
            nameof(HasSelectedBrowserViews),nameof(FromSheet),nameof(SelectedViewsButtonText),nameof(CanUpdate)})
            OnPropertyChanged(name);
        RelayCommand.RaiseCanExecuteChanged();
    }

    private readonly Dictionary<string, string> _targets = new();
    private string _status = string.Empty;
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

    private static readonly Dictionary<string, string> CategoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["OST_DuctCurves"] = "Воздуховоды",
        ["OST_FlexDuctCurves"] = "Гибкие воздуховоды",
        ["OST_DuctAccessory"] = "Арматура воздуховодов",
        ["OST_DuctTerminal"] = "Воздухораспределители",
        ["OST_DuctFitting"] = "Соединительные детали воздуховодов",
        ["OST_DuctInsulations"] = "Изоляция воздуховодов",
        ["OST_PipeCurves"] = "Трубы",
        ["OST_FlexPipeCurves"] = "Гибкие трубы",
        ["OST_PipeAccessory"] = "Арматура трубопроводов",
        ["OST_PipeFitting"] = "Соединительные детали трубопроводов",
        ["OST_PipeInsulations"] = "Изоляция труб",
        ["OST_PlumbingFixtures"] = "Сантехнические приборы",
        ["OST_MechanicalEquipment"] = "Оборудование",
        ["OST_Sprinklers"] = "Спринклеры",
        ["OST_LightingFixtures"] = "Осветительные приборы",
        ["OST_ElectricalFixtures"] = "Электрические приборы",
        ["OST_ElectricalEquipment"] = "Электрооборудование",
        ["OST_CableTray"] = "Кабельные лотки",
        ["OST_Conduit"] = "Короба",
        ["OST_Walls"] = "Стены",
        ["OST_Floors"] = "Перекрытия",
        ["OST_Doors"] = "Двери",
        ["OST_Windows"] = "Окна",
        ["OST_Rooms"] = "Помещения",
        ["OST_MEPSpaces"] = "Пространства",
        ["OST_GenericModel"] = "Обобщённые модели",
        ["MultiCategory"] = "Несколько категорий",
    };

    private static readonly Dictionary<string, string> CategoryKeys =
        CategoryNames.ToDictionary(p => p.Value, p => p.Key, StringComparer.OrdinalIgnoreCase);
    public static IReadOnlyList<string> StandardCategories { get; } = CategoryNames.Values.ToArray();
    internal static string CategoryLabel(string key) => CategoryNames.GetValueOrDefault(key, key);
    internal static string CategoryKey(string label) => CategoryKeys.GetValueOrDefault(label.Trim(), label.Trim());

    public sealed record Option<T>(T Key, string Value)
    {
        public override string ToString() => Value;
    }

    public static Option<NestedElementMode>[] NestedModes { get; } =
    [
        new(NestedElementMode.IgnoreNested, "Не учитывать вложенные"),
        new(NestedElementMode.OnlyNested, "Только вложенные"),
        new(NestedElementMode.All, "Все семейства"),
    ];

    public static Option<LeaderEndConditionMode>[] LeaderEndModes { get; } =
    [
        new(LeaderEndConditionMode.Attached, "Конец на элементе"),
        new(LeaderEndConditionMode.Free, "Свободный конец"),
    ];

    public static Option<TagOrientationMode>[] OrientationModes { get; } =
    [
        new(TagOrientationMode.Horizontal, "Горизонтально"),
        new(TagOrientationMode.Vertical, "Вертикально"),
        new(TagOrientationMode.AlongElement, "Вдоль элемента"),
    ];

    public static Option<WallKindFilter>[] WallKinds { get; } =
    [
        new(WallKindFilter.Any, "Все стены"),
        new(WallKindFilter.ExcludeCurtain, "Без витражей"),
        new(WallKindFilter.OnlyCurtain, "Только витражи"),
    ];

    public static Option<FloorFunctionFilter>[] FloorFunctions { get; } =
    [
        new(FloorFunctionFilter.Any, "Все перекрытия"),
        new(FloorFunctionFilter.StructuralOnly, "Только несущие"),
        new(FloorFunctionFilter.FinishOrNonStructuralOnly, "Отделочные и ненесущие"),
    ];

    public static Option<SegmentOrientationFilter>[] SegmentOrientations { get; } =
    [
        new(SegmentOrientationFilter.Any, "Все направления"),
        new(SegmentOrientationFilter.VerticalOnly, "Только вертикальные"),
        new(SegmentOrientationFilter.HorizontalOnly, "Только горизонтальные"),
    ];

    public static Option<DeduplicationMode>[] DeduplicationModes { get; } =
    [
        new(DeduplicationMode.EveryElement, "Отдельная марка для каждого элемента"),
        new(DeduplicationMode.OnePerMarkValuePerView, "Одна марка на каждое значение параметра"),
        new(DeduplicationMode.OnePerRiserColumn, "Одна марка на стояк"),
        new(DeduplicationMode.CollectorBranches, "От коллектора — концы веток и смены диаметра"),
        new(DeduplicationMode.MultiLeaderGroup, "Общая марка с несколькими выносками"),
    ];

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

        RunActiveViewCommand = new RelayCommand(() => Requested?.Invoke(ExecutionScopeMode.ActiveView), () => SelectedProfile != null && !FromSheet && !HasSelectedBrowserViews);
        RunSelectedViewsCommand = new RelayCommand(() => Requested?.Invoke(ExecutionScopeMode.SelectedViewsInBrowser), () => SelectedProfile != null && HasSelectedBrowserViews);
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
                Status = CanUpdate ? "Измените настройки и нажмите «Обновить»" : string.Empty;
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
    public RelayCommand UpdateCommand { get; }

    private void ReloadRulesCollection()
    {
        Rules.Clear();
        if (SelectedProfile != null)
        {
            foreach (var r in SelectedProfile.Rules.OrderBy(r => r.Priority))
            {
                Rules.Add(new RuleEditorViewModel(r, _types, SelectedProfile));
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
        SelectedRule?.RefreshViewDefaults();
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
        var vm = new RuleEditorViewModel(rule, _types, SelectedProfile);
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
            CollisionBufferSheetMm = src.CollisionBufferSheetMm,
            ExtensionStepSheetMm = src.ExtensionStepSheetMm,
            MaxExtensionIterations = src.MaxExtensionIterations,
            SectionVerticalStepSheetMm = src.SectionVerticalStepSheetMm,
            ElbowLengthSheetMm = src.ElbowLengthSheetMm,
            LeaderLengthSheetMm = src.LeaderLengthSheetMm,
            LeaderAngleDegrees = src.LeaderAngleDegrees,
            RespectSectionBox = src.RespectSectionBox,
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
        var vm = new RuleEditorViewModel(copy, _types, SelectedProfile);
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
