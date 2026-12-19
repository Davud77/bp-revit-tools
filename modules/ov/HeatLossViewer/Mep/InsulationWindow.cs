using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using BotPlus.Shared;
using Binding = System.Windows.Data.Binding;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using DataGrid = System.Windows.Controls.DataGrid;
using Grid = System.Windows.Controls.Grid;
using MenuItem = System.Windows.Controls.MenuItem;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace HeatLossViewer.Mep;

internal sealed class InsulationRow : INotifyPropertyChanged
{
    string type = InsulationPolicy.NoInsulation, thickness = "", insulationName = InsulationPolicy.DefaultNameTemplate;
    public string Name { get; init; } = "";
    internal string SystemKey { get; init; } = "";
    public string SystemName => SystemKey.Length == 0 ? InsulationPolicy.AllSystemsLabel : SystemKey;
    public int Count { get; init; }
    public string Sizes { get; init; } = "";
    public string Insulated { get; init; } = "";
    public string Type { get => type; set { type = value ?? InsulationPolicy.NoInsulation; Edited = true; Changed(); } }
    public string Thickness { get => thickness; set { thickness = value ?? ""; Edited = true; Changed(); } }
    public string InsulationName { get => insulationName; set { insulationName = value ?? ""; Edited = true; Changed(); } }
    public bool Active => Type != InsulationPolicy.NoInsulation && Type != InsulationPolicy.Mixed;
    /// <summary>Строка изменена пользователем: только такие строки записываются в правила (строка «— разные» без правки не трогает системы).</summary>
    internal bool Edited { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged;
    void Changed() => PropertyChanged?.Invoke(this, new(null));
}

/// <summary>
/// Изоляция труб: слева — системы (можно отметить несколько или «Все системы»), справа — все уникальные трубы отмеченных
/// систем по ADSK_Наименование, у каждой свой тип и толщина изоляции. У каждой строки своя система.
/// «OK» сохраняет правила в проект и сразу строит изоляцию; новые трубы получают её автоматически.
/// </summary>
internal sealed class InsulationWindow : Window
{
    readonly IInsulationModel model;
    readonly InsulationSettings settings;
    readonly StackPanel systemList = new();
    readonly List<(string System, CheckBox Box)> systemBoxes = [];
    readonly ComboBox bulkType = new() { MinWidth = 220 };
    readonly TextBox bulkThickness = new() { Width = 60, Text = InsulationPolicy.DefaultThicknessMm.ToString(), VerticalContentAlignment = VerticalAlignment.Center };
    readonly CheckBox auto = new() { Content = "Автоматически изолировать новые и изменённые элементы", Margin = new Thickness(0, 0, 0, 4) };
    readonly CheckBox preserve = new() { Content = "Не восстанавливать изоляцию, снятую вручную", Margin = new Thickness(0, 4, 0, 0) };
    readonly List<(InsulationCategories Category, MenuItem Item)> categoryChoices = [];
    readonly Dictionary<DataGridColumn, Action<InsulationRow, InsulationRow>> fillColumns = [];
    readonly DataGrid grid = new() { AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, SelectionMode = DataGridSelectionMode.Extended, HeadersVisibility = DataGridHeadersVisibility.Column };
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    readonly TextBlock caption = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly ObservableCollection<InsulationRow> rows = [];
    readonly List<string> typeChoices;
    List<string> current = [];
    bool switching;
    internal InsulationSettings? Result { get; private set; }
    readonly string defaultsPath;
    readonly bool editingDefaults;
    InsulationDefaults defaults;
    internal bool DeleteRequested { get; private set; }
    internal IReadOnlyList<InsulationRow> Rows => rows;
    internal IReadOnlyList<string> Selected => current;
    /// <summary>Сообщение об ошибке ввода; проверки подменяют, чтобы не открывать модальное окно.</summary>
    internal Action<string> Warn;

    internal InsulationWindow(IInsulationModel model, InsulationSettings settings, IReadOnlyCollection<string>? initialSystems, Func<InsulationSelection, int>? prepare = null, bool revitSelection = false, bool newProject = false, InsulationDefaults? profile = null, string? defaultsPath = null)
    {
        this.model = model; this.settings = settings;
        Warn = text => MessageBox.Show(this, text, Title);
        Title = "Менеджер изоляций"; Width = Math.Min(1660, SystemParameters.WorkArea.Width); Height = 660; MinWidth = 1200; MinHeight = 460; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        typeChoices = [InsulationPolicy.NoInsulation, .. model.InsulationTypes()];
        foreach (var r in settings.Rules.Where(r => r.InsulationType != null && !typeChoices.Contains(r.InsulationType!, StringComparer.CurrentCultureIgnoreCase)))
            typeChoices.Add(r.InsulationType!);

        editingDefaults = profile != null;
        if (editingDefaults) Title = "Настройки изоляции • Значения по умолчанию";
        this.defaultsPath = defaultsPath ?? InsulationDefaults.FileName;
        try { defaults = profile ?? InsulationDefaults.Read(model.InsulationTypes(), this.defaultsPath); }
        catch (Exception ex)
        {
            defaults = InsulationDefaults.Factory(model.InsulationTypes());
            Loaded += (_, _) => Warn("Не удалось прочитать настройки. Загружены исходные значения. " + ex.Message);
        }
        if (newProject) CopyOptions(defaults.Values);

        var root = new Grid { Margin = new Thickness(12) }; Content = root;
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
            root.RowDefinitions.Add(new RowDefinition { Height = h });
        int line = 0;
        void Add(UIElement e) { Grid.SetRow(e, line++); Grid.SetColumn(e, 1); root.Children.Add(e); }

        // Системы: «Все системы» исключает остальные, остальные можно отмечать вместе.
        var left = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
        var leftTitle = new TextBlock { Text = "Системы:", Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(leftTitle, Dock.Top); left.Children.Add(leftTitle);
        var leftTools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var none = new Button { Content = "Снять все", Padding = new Thickness(8, 1, 8, 1) };
        none.Click += (_, _) => SelectSystems();
        leftTools.Children.Add(none);
        DockPanel.SetDock(leftTools, Dock.Bottom); left.Children.Add(leftTools);
        var frame = new Border { BorderThickness = new Thickness(1), Child = new ScrollViewer { Content = systemList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(6, 4, 6, 4) } };
        frame.Themed(Border.BorderBrushProperty, "BP.Border");
        left.Children.Add(frame);
        Grid.SetRowSpan(left, 4); root.Children.Add(left);

        var head = new DockPanel();
        var hint = new TextBlock { Text = "Каждая строка относится к одной системе.", Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        if (editingDefaults) hint.Text = "Ветви с числовым суффиксом используют настройки основной системы (В1.1 → В1).";
        DockPanel.SetDock(hint, Dock.Right); head.Children.Add(hint);
        head.Children.Add(caption);
        Add(head);

        var bulk = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 8) };
        bulk.Children.Add(new TextBlock { Text = "Всем трубам:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        bulk.Children.Add(bulkType);
        bulk.Children.Add(new TextBlock { Text = "толщина, мм:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0) });
        bulk.Children.Add(bulkThickness);
        var all = new Button { Content = "Задать всем", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 2, 10, 2) };
        all.Click += (_, _) => SetAll(bulkType.SelectedItem as string, bulkThickness.Text, grid.SelectedItems.Count > 1 ? grid.SelectedItems.OfType<InsulationRow>().ToList() : null);
        bulk.Children.Add(all);
        bulk.Children.Add(new TextBlock { Text = "(или выделенным строкам)", Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
        Add(bulk);
        bulkType.ItemsSource = typeChoices.Skip(1).ToList();
        SetBulk();
        void SetBulk()
        {
            bulkThickness.Text = defaults.Thickness.ToString();
            if (editingDefaults && !typeChoices.Contains(defaults.BulkType)) bulkType.ItemsSource = typeChoices.Skip(1).Append(defaults.BulkType).ToList();
            bulkType.SelectedItem = defaults.BulkType;
            if (bulkType.SelectedIndex < 0) bulkType.SelectedIndex = 0;
        }

        grid.ItemsSource = rows;
        grid.Columns.Add(new DataGridTextColumn { Header = new TextBlock { Text = InsulationEngineNames.Name }, Binding = new Binding(nameof(InsulationRow.Name)), IsReadOnly = true, Width = 330 });
        var systemStyle = new Style(typeof(TextBlock), DataGridTextColumn.DefaultElementStyle);
        systemStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        systemStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(nameof(InsulationRow.SystemName))));
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Система", Binding = new Binding(nameof(InsulationRow.SystemName)), ElementStyle = systemStyle,
            IsReadOnly = true, Width = 185
        });
        grid.Columns.Add(new DataGridTextColumn { Header = "Труб", Binding = new Binding(nameof(InsulationRow.Count)), IsReadOnly = true, Width = 52 });
        grid.Columns.Add(new DataGridTextColumn { Header = "Ø, мм", Binding = new Binding(nameof(InsulationRow.Sizes)), IsReadOnly = true, Width = 70 });
        grid.Columns.Add(new DataGridTextColumn { Header = "Изолировано", Binding = new Binding(nameof(InsulationRow.Insulated)), IsReadOnly = true, Width = 92 });
        void EditColumn(DataGridColumn column, Action<InsulationRow, InsulationRow> copy)
        {
            grid.Columns.Add(column);
            fillColumns.Add(column, copy);
        }
        var typeBox = new FrameworkElementFactory(typeof(ComboBox));
        typeBox.SetValue(ItemsControl.ItemsSourceProperty, typeChoices);
        typeBox.SetValue(FrameworkElement.HorizontalAlignmentProperty, System.Windows.HorizontalAlignment.Stretch);
        typeBox.SetValue(ComboBox.IsSynchronizedWithCurrentItemProperty, false);
        typeBox.SetBinding(Selector.SelectedItemProperty, new Binding(nameof(InsulationRow.Type))
            { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        EditColumn(new DataGridTemplateColumn
        {
            Header = "Тип изоляции", Width = 230, IsReadOnly = true, CellTemplate = new DataTemplate { VisualTree = typeBox }
        }, (source, target) => { if (source.Type != InsulationPolicy.Mixed) target.Type = source.Type; });
        EditColumn(new DataGridTextColumn { Header = "Толщина, мм", Binding = new Binding(nameof(InsulationRow.Thickness))
            { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 96 }, (source, target) => target.Thickness = source.Thickness);
        EditColumn(new DataGridTextColumn { Header = new TextBlock { Text = InsulationEngineNames.Name + " изоляции" },
            Binding = new Binding(nameof(InsulationRow.InsulationName)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 270 },
            (source, target) => target.InsulationName = source.InsulationName);
        if (editingDefaults)
        {
            foreach (var column in grid.Columns.Skip(2).Take(3)) column.Visibility = Visibility.Collapsed;
            grid.Columns[5].Width = 310;
            grid.Columns[7].Width = new DataGridLength(1, DataGridLengthUnitType.Star);
        }
        grid.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is not DependencyObject part || FillHandle.Ancestor<ComboBox>(part) == null
                || FillHandle.Ancestor<DataGridCell>(part) is not { DataContext: InsulationRow row } cell) return;
            if (Keyboard.Modifiers == ModifierKeys.None && !grid.SelectedItems.Contains(row)) grid.SelectedItem = row;
            grid.CurrentCell = new DataGridCellInfo(row, cell.Column);
        };
        new FillHandle(grid, fillColumns.ContainsKey, (column, source, targets) =>
            Fill(column, (InsulationRow)source, targets.OfType<InsulationRow>())).Attach();
        Add(grid);

        var options = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        options.Children.Add(new TextBlock { Text = "В наименовании изоляции «" + InsulationPolicy.DiameterToken + "» заменяется диаметром трубы; пустое поле — наименование не заполняется.", Opacity = 0.7, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap });
        options.Children.Add(CategoriesField());
        options.Children.Add(auto);
        options.Children.Add(preserve);
        Grid.SetRow(options, 3); Grid.SetColumn(options, 1); root.Children.Add(options); line++;
        var bottom = new StackPanel();
        bottom.Children.Add(status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 85, Margin = new Thickness(0, 0, 8, 0) };
        ok.Themed(BackgroundProperty, "BP.Accent"); ok.Foreground = System.Windows.Media.Brushes.White;
        ok.ToolTip = "Сохранить правила и построить изоляцию для выбранных категорий.";
        var cancel = new Button { Content = "Отмена", IsCancel = true, MinWidth = 85 };
        if (editingDefaults)
        {
            ok.Content = "Сохранить";
            ok.ToolTip = "Сохранить значения по умолчанию для всех проектов.";
        }
        else
        {
            var configure = new Button { Content = "Настройки…", Margin = new Thickness(0, 0, 8, 0) };
            configure.Click += (_, _) =>
            {
                var editor = CreateEditor();
                if (editor.ShowDialog() != true) return;
                defaults = editor.defaults;
                SetBulk();
            };
            buttons.Children.Add(configure);
            var apply = new Button { Content = "Подставить значения по умолчанию", Margin = new Thickness(0, 0, 16, 0),
                ToolTip = "Подставить настройки и значения для выделенных строк или, без выделения, для всех строк таблицы. Проверьте перед OK." };
            apply.Click += (_, _) => ApplyDefaults();
            buttons.Children.Add(apply);
            var delete = new Button { Content = "Удалить выделенную изоляцию…", IsEnabled = false, Margin = new Thickness(0, 0, 12, 0),
                ToolTip = "Выделите строки труб. Учитываются отмеченные системы, категории и исходное выделение Revit." };
            grid.SelectionChanged += (_, _) => delete.IsEnabled = prepare != null && grid.SelectedItems.Count > 0;
            void RequestRemoval(InsulationCategories categories, bool byCategory)
            {
                var selected = grid.SelectedItems.OfType<InsulationRow>().Select(r => (r.SystemKey, r.Name)).ToList();
                bool whole = byCategory && selected.Count == 0;
                if (prepare == null || current.Count == 0 || !whole && selected.Count == 0) return;
                if (categories == InsulationCategories.None) { Warn("Выберите категории в меню «Что изолировать»."); return; }
                int count = prepare(new(selected, categories, whole ? current.ToArray() : null));
                if (count == 0) { Warn("В выбранной области нет изоляции для удаления."); return; }
                string labels = string.Join(", ", CategoryLabels.Where(c => categories.HasFlag(c.Category)).Select(c => c.Label));
                string scope = whole ? (current.Contains("") ? "Все системы проекта" : "Системы: " + string.Join(", ", current))
                    : $"Выделено строк: {selected.Count}. " + string.Join(", ", selected.Select(r => r.SystemKey).Distinct());
                var confirm = MessageBox.Show(this,
                    $"Удалить изоляцию? Экземпляров: {count}.\nКатегории: {labels}\n{scope}\n"
                    + (revitSelection ? "Только в исходном выделении Revit.\n" : "")
                    + "Зависимые марки могут удалиться. Изменения правил в этом окне не сохранятся."
                    + (settings.Auto && !settings.PreserveManualRemovals ? " При изменении элементов изоляция может восстановиться." : ""),
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (confirm != MessageBoxResult.Yes) return;
                DeleteRequested = true;
                DialogResult = true;
            }
            delete.Click += (_, _) => RequestRemoval(Categories(), false);
            var menu = CategoryMenu();
            var removeCategory = new Button
            {
                Content = "Удалить изоляцию по категории ▾", ContextMenu = menu, Margin = new Thickness(0, 0, 8, 0),
                ToolTip = "Выберите категорию. Без выделения строк удаление действует на отмеченные системы. Учитывается выделение Revit."
            };
            foreach (var (category, label) in CategoryLabels)
            {
                var item = new MenuItem { Style = menu.ItemContainerStyle, Header = label };
                item.Click += (_, _) => RequestRemoval(category, true);
                menu.Items.Add(item);
            }
            removeCategory.Click += (_, _) => { menu.PlacementTarget = removeCategory; menu.IsOpen = true; };
            removeCategory.IsEnabled = false;
            rows.CollectionChanged += (_, _) => removeCategory.IsEnabled = prepare != null && rows.Count > 0;
            buttons.Children.Add(removeCategory);
            buttons.Children.Add(delete);
        }
        ok.Click += (_, _) => Accept();
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        bottom.Children.Add(buttons);
        Grid.SetRow(bottom, 4); Grid.SetColumnSpan(bottom, 2); root.Children.Add(bottom);

        auto.IsChecked = settings.Auto;
        preserve.IsChecked = settings.PreserveManualRemovals;
        preserve.ToolTip = "После сохранения настройки BotPlus запоминает изолированные элементы. "
            + "Если затем снять с них изоляцию вручную, она не восстановится при построении.";
        // Только системы, в которых есть трубы; число труб — после имени.
        foreach (var (name, count) in new[] { ("", model.Pipes([""]).Sum(g => g.Count)) }.Concat(model.Systems().Select(s => (s, model.Pipes([s]).Sum(g => g.Count)))))
        {
            if (!editingDefaults && name.Length > 0 && count == 0) continue;
            var label = new TextBlock { Text = name.Length == 0 ? InsulationPolicy.AllSystemsLabel : name };
            var number = new System.Windows.Documents.Run($"  {count}") { FontWeight = FontWeights.Normal };
            number.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "BP.Muted");
            if (!editingDefaults) label.Inlines.Add(number);
            var box = new CheckBox { Content = label, Tag = name, Margin = new Thickness(0, 2, 0, 2) };
            if (name.Length == 0) box.FontWeight = FontWeights.SemiBold;
            if (settings.Rules.Any(r => r.InsulationType != null && r.System == name)) box.ToolTip = "Есть правила изоляции";
            string key = name;
            box.Checked += (_, _) => Toggle(key, true);
            box.Unchecked += (_, _) => Toggle(key, false);
            systemBoxes.Add((name, box)); systemList.Children.Add(box);
        }
        var start = initialSystems?.Where(s => systemBoxes.Any(b => b.System == s)).ToList() is { Count: > 0 } picked ? picked
            : systemBoxes.Where(b => b.System.Length > 0 && settings.Rules.Any(r => r.InsulationType != null && r.System == b.System)).Select(b => b.System).Take(1).ToList() is { Count: > 0 } ruled ? ruled
            : [""];
        SelectSystems([.. start]);
        var available = model.InsulationTypes();
        if (editingDefaults && settings.Rules.Any(r => r.InsulationType != null && !available.Contains(r.InsulationType)))
            status.Text = "Некоторых типов нет в проекте. Выберите для этих строк доступный тип изоляции.";
        else if (model.InsulationTypes().Count == 0)
            status.Text = "В проекте нет типов изоляции труб. Создайте их в Revit («Изоляция труб» в диспетчере проекта) или загрузите из шаблона.";
        BotPlusTheme.Apply(this);
    }

    internal InsulationWindow CreateEditor()
    {
        var copy = defaults.Values.Clone();
        return new InsulationWindow(new DefaultModel(model, copy), copy, current.Count == 1 ? [InsulationDefaults.ProfileSystem(current[0])] : [""], profile: new InsulationDefaults
            { Values = copy, BulkType = defaults.BulkType, Thickness = defaults.Thickness }, defaultsPath: defaultsPath) { Owner = this };
    }

    sealed class DefaultModel(IInsulationModel project, InsulationSettings values) : IInsulationModel
    {
        public IReadOnlyList<string> Systems() => project.Systems().Select(InsulationDefaults.ProfileSystem)
            .Append(InsulationDefaults.ReturnWater).Concat(values.Rules.Select(r => r.System)).Where(s => s.Length > 0)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        public IReadOnlyList<string> InsulationTypes() => project.InsulationTypes();
        public IReadOnlyList<PipeGroup> Pipes(IReadOnlyCollection<string> systems)
        {
            var members = systems.Contains("") ? systems : project.Systems()
                .Where(s => systems.Contains(InsulationDefaults.ProfileSystem(s), StringComparer.CurrentCultureIgnoreCase)).ToList();
            return systems.SelectMany(InsulationDefaults.Profiles)
                .SelectMany(profile => values.Rules.Where(r => profile.Equals(r.System, StringComparison.OrdinalIgnoreCase)))
                .Select(r => new PipeGroup(r.Name, 0, "", 0))
                .Concat(members.Count == 0 ? [] : project.Pipes(members))
                .DistinctBy(g => InsulationDefaults.Key(g.Name)).ToList();
        }
    }

    void CopyOptions(InsulationSettings source)
    {
        settings.Auto = source.Auto;
        settings.PreserveManualRemovals = source.PreserveManualRemovals;
        settings.Categories = source.Categories;
    }

    internal void ApplyDefaults()
    {
        if (current.Count == 0) { Warn("Отметьте систему для подстановки значений."); return; }
        var targets = (grid.SelectedItems.Count == 0 ? rows.AsEnumerable() : grid.SelectedItems.OfType<InsulationRow>()).ToList();
        if (Store() is { } error) { Warn(error); return; }
        auto.IsChecked = defaults.Values.Auto;
        preserve.IsChecked = defaults.Values.PreserveManualRemovals;
        foreach (var choice in categoryChoices) choice.Item.IsChecked = defaults.Values.Categories.HasFlag(choice.Category);
        int changed = 0, missing = 0;
        var types = model.InsulationTypes();
        foreach (var row in targets)
        {
            var rule = defaults.Find(row.SystemKey, row.Name) ?? defaults.Find("", row.Name);
            if (rule == null) continue;
            if (rule.InsulationType != null && !types.Contains(rule.InsulationType)) { missing++; continue; }
            settings.Put(row.SystemKey, row.Name, rule.InsulationType, rule.ThicknessMm, rule.NameTemplate);
            changed++;
        }
        Load();
        status.Text = $"Подставлено правил: {changed}. Нет типа в проекте: {missing}. Проверьте категории и флажки перед OK.";
    }

    InsulationCategories Categories() => categoryChoices.Where(choice => choice.Item.IsChecked)
        .Aggregate(InsulationCategories.None, (categories, choice) => categories | choice.Category);

    ContextMenu CategoryMenu()
    {
        // The popup has its own visual tree. Use the window palette and draw the check marks explicitly.
        var menu = (ContextMenu)System.Windows.Markup.XamlReader.Parse("""
            <ContextMenu xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Placement="Bottom">
              <ContextMenu.Template>
                <ControlTemplate TargetType="ContextMenu">
                  <Border Background="{DynamicResource BP.Panel}" BorderBrush="{DynamicResource BP.Border}"
                          BorderThickness="1" Padding="3">
                    <ItemsPresenter/>
                  </Border>
                </ControlTemplate>
              </ContextMenu.Template>
              <ContextMenu.ItemContainerStyle>
                <Style TargetType="MenuItem">
                  <Setter Property="Foreground" Value="{DynamicResource BP.CategoryText}"/>
                  <Setter Property="Template">
                    <Setter.Value>
                      <ControlTemplate TargetType="MenuItem">
                        <Border x:Name="row" Background="Transparent" Padding="8,6,14,6">
                          <DockPanel>
                            <Path x:Name="tick" Width="14" Margin="0,0,8,0" VerticalAlignment="Center"
                                  Data="M 1,5 L 5,9 L 13,1" Stroke="{TemplateBinding Foreground}"
                                  StrokeThickness="2" Visibility="Hidden"/>
                            <TextBlock Text="{TemplateBinding Header}" Foreground="{TemplateBinding Foreground}"/>
                          </DockPanel>
                        </Border>
                        <ControlTemplate.Triggers>
                          <Trigger Property="IsChecked" Value="True">
                            <Setter TargetName="tick" Property="Visibility" Value="Visible"/>
                          </Trigger>
                          <Trigger Property="IsHighlighted" Value="True">
                            <Setter TargetName="row" Property="Background" Value="{DynamicResource BP.Selected}"/>
                          </Trigger>
                        </ControlTemplate.Triggers>
                      </ControlTemplate>
                    </Setter.Value>
                  </Setter>
                </Style>
              </ContextMenu.ItemContainerStyle>
            </ContextMenu>
            """);
        menu.Opened += (_, _) =>
        {
            foreach (var key in new[] { "BP.Panel", "BP.Border", "BP.Selected" })
                menu.Resources[key] = Resources[key];
            menu.Resources["BP.CategoryText"] = BotPlusTheme.DetectDark() ? System.Windows.Media.Brushes.White : Resources["BP.Text"];
        };
        return menu;
    }

    static readonly (InsulationCategories Category, string Label)[] CategoryLabels =
    [
        (InsulationCategories.Pipes, "Трубы"),
        (InsulationCategories.Fittings, "Соединительные детали трубопроводов"),
        (InsulationCategories.Accessories, "Арматура трубопроводов")
    ];

    FrameworkElement CategoriesField()
    {
        var menu = CategoryMenu();
        var button = new Button { Content = "Что изолировать ▾", ContextMenu = menu, Padding = new Thickness(10, 2, 10, 2) };
        var value = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        foreach (var (category, label) in CategoryLabels)
        {
            var item = new MenuItem { Style = menu.ItemContainerStyle, Header = label, IsCheckable = true, IsChecked = settings.Categories.HasFlag(category), StaysOpenOnClick = true };
            item.Checked += (_, _) => Refresh();
            item.Unchecked += (_, _) => Refresh();
            categoryChoices.Add((category, item));
            menu.Items.Add(item);
        }
        void Refresh()
        {
            var labels = categoryChoices.Where(choice => choice.Item.IsChecked).Select(choice => choice.Item.Header).ToList();
            value.Text = labels.Count == 0 ? "Категории не выбраны" : string.Join(", ", labels);
        }
        Refresh();
        button.Click += (_, _) => { menu.PlacementTarget = button; menu.IsOpen = true; };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        row.Children.Add(button);
        row.Children.Add(value);
        return row;
    }

    internal void Fill(DataGridColumn column, InsulationRow source, IEnumerable<InsulationRow> targets)
    {
        foreach (var target in targets) fillColumns[column](source, target);
    }

    void Toggle(string system, bool on)
    {
        if (switching) return;
        if (editingDefaults) { SelectSystem(system); return; }
        var next = current.ToList();
        if (on)
        {
            if (system.Length == 0) next = [""];
            else { next.Remove(""); next.Add(system); }
        }
        else next.Remove(system);
        SelectSystems([.. next]);
    }

    /// <summary>Отметить системы: строки прежних систем записываются в правила, загружаются трубы новых.</summary>
    internal void SelectSystems(params string[] systems)
    {
        if (Store() is { } error) { Mark(current); Warn(error); return; }
        current = systems.Contains("") ? [""] : systemBoxes.Select(b => b.System).Where(s => s.Length > 0 && systems.Contains(s)).ToList();
        Mark(current);
        Load();
    }

    void Mark(IReadOnlyCollection<string> selected)
    {
        switching = true;
        foreach (var (system, box) in systemBoxes) box.IsChecked = selected.Contains(system);
        switching = false;
    }

    void Load()
    {
        rows.Clear();
        caption.Text = current.Count == 0 ? "Отметьте одну или несколько систем слева."
            : current[0].Length == 0 ? "Все трубы проекта"
            : current.Count == 1 ? "Трубы системы " + current[0] : $"Трубы систем ({current.Count}): " + string.Join(", ", current);
        if (editingDefaults) caption.Text = current.Contains(InsulationDefaults.ReturnWater, StringComparer.OrdinalIgnoreCase)
            ? "Т4 использует значения Т3, кроме строк с собственными настройками."
            : "Значения по умолчанию для труб по ADSK_Наименованию";
        if (current.Count == 0) return;
        var systems = !editingDefaults && current.Contains("") ? model.Systems() : current;
        foreach (var system in systems)
        foreach (var g in model.Pipes([system]))
        {
            var first = editingDefaults ? defaults.Find(system, g.Name) : settings.Resolve(system, g.Name);
            var row = new InsulationRow
            {
                SystemKey = system,
                Name = g.Name, Count = g.Count, Sizes = g.Sizes, Insulated = g.Insulated == 0 ? "—" : $"{g.Insulated} из {g.Count}",
                Type = first?.InsulationType ?? InsulationPolicy.NoInsulation,
                Thickness = first?.InsulationType is null ? "" : first.ThicknessMm.ToString(),
                InsulationName = first?.NameTemplate ?? InsulationPolicy.DefaultNameTemplate
            };
            row.Edited = false;
            rows.Add(row);
        }
        if (model.InsulationTypes().Count > 0)
            status.Text = rows.Count == 0 ? "В отмеченных системах нет труб. Правила можно задать позже — они применятся к новым трубам." : "";
    }

    internal void SelectSystem(string name) => SelectSystems(name);

    /// <summary>Задать тип и толщину всем строкам (или выделенным).</summary>
    internal void SetAll(string? type, string thicknessText, IReadOnlyList<InsulationRow>? only = null)
    {
        if (type is null) return;
        if (!InsulationPolicy.TryParseThickness(thicknessText, out double mm)) { Warn("Толщина: число больше 0 и не больше 300 мм."); return; }
        foreach (var row in only ?? rows) { row.Type = type; row.Thickness = mm.ToString("0.#"); }
    }

    /// <summary>Сохраняем изменения по паре система и наименование.</summary>
    string? Store()
    {
        grid.CommitEdit(DataGridEditingUnit.Row, true);
        var edited = rows.Where(r => r.Edited && r.Type != InsulationPolicy.Mixed).ToList();
        var values = new List<(string System, string Name, string? Type, double Mm, string Template)>();
        foreach (var row in edited)
        {
            if (!row.Active) { values.Add((row.SystemKey, row.Name, null, 0, row.InsulationName)); continue; }
            string text = row.Thickness.Trim().Length == 0 ? (editingDefaults ? bulkThickness.Text : defaults.Thickness.ToString()) : row.Thickness;
            if (!InsulationPolicy.TryParseThickness(text, out double mm))
                return $"«{row.Name}»: толщина — число больше 0 и не больше 300 мм.";
            values.Add((row.SystemKey, row.Name, row.Type, mm, row.InsulationName));
        }
        foreach (var (system, name, type, mm, template) in values)
        {
            settings.Put(system, name, type, mm, template);
            if (editingDefaults && type == null) settings.Rules.Add(new() { System = system, Name = name, NameTemplate = template });
        }
        foreach (var row in edited) row.Edited = false;
        return null;
    }

    internal bool Accept()
    {
        if (Store() is { } error) { Warn(error); return false; }
        settings.Auto = auto.IsChecked == true;
        settings.PreserveManualRemovals = preserve.IsChecked == true;
        settings.Categories = Categories();
        try { settings.Validate(); }
        catch (InvalidOperationException e) { Warn(e.Message); return false; }
        if (editingDefaults)
        {
            if (!InsulationPolicy.TryParseThickness(bulkThickness.Text, out double mm))
            { Warn("Укажите толщину больше 0 и не больше 300 мм."); return false; }
            defaults.Thickness = mm;
            defaults.BulkType = bulkType.SelectedItem as string ?? defaults.BulkType;
            try { defaults.Save(defaultsPath); }
            catch (Exception ex) { Warn("Не удалось сохранить настройки. " + ex.Message); return false; }
        }
        Result = settings;
        if (IsVisible && System.Windows.Interop.ComponentDispatcher.IsThreadModal) DialogResult = true;
        return true;
    }
}

/// <summary>Заголовок колонки: TextBlock, чтобы «_» не стал клавишей доступа.</summary>
internal static class InsulationEngineNames { internal const string Name = "ADSK_Наименование"; }
