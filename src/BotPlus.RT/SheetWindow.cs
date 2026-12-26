using System.IO;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Input;
using System.Windows.Media;
using BotPlus.Shared;
using Microsoft.Win32;

namespace BotPlus.RT;

internal sealed class SheetWindow : Window
{
    readonly List<SheetRow> rows;
    readonly DockPanel body = new() { Margin = new(16) };
    readonly DataGrid grid = new()
    {
        AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
        HeadersVisibility = DataGridHeadersVisibility.Column, RowHeight = 30,
        SelectionMode = DataGridSelectionMode.Single, CanUserReorderColumns = false
    };
    readonly ListCollectionView view;
    readonly TextBox search = new() { Width = 260 };
    readonly TextBlock status = new();
    readonly ComboBox[] groups = [new(), new(), new()];
    readonly TextBox combinedName = new() { Width = 180 };
    readonly string[] setups;
    readonly string? settingsPath;
    internal SheetExportSettings Settings { get; private set; }
    internal SheetExportSettings ProjectSettings => Settings.ForProject(setups);
    readonly bool export;
    readonly TextBox folder = new() { MinWidth = 240 };
    readonly ComboBox color = new() { Width = 135 };
    readonly List<CheckBox> formats = [];
    static readonly string[] Colors = ["Цвет", "Полутона", "Чёрные линии"];
    internal string Folder => folder.Text.Trim();
    internal string DefaultColor => (string)color.SelectedItem;
    internal string[] Formats => formats.Where(f => f.IsChecked == true).Select(f => (string)f.Content).ToArray();
    internal List<SheetRow> Output { get; private set; } = [];
    internal long? OpenId { get; private set; }
    internal Action<IReadOnlyList<SheetRow>>? SaveChanges { get; set; }
    internal List<SheetRow> Deleted { get; } = [];
    Button? toggle, restore;

    internal SheetWindow(List<SheetRow> items, bool exporting, string project, string? directory,
        Dictionary<long,string> blocks, long active, string[]? dwgSetups = null, string? preferences = null)
    {
        setups = dwgSetups ?? [];
        settingsPath = preferences;
        Settings = exporting && preferences != null ? SheetExportSettings.Read(preferences) : new();
        rows = items;
        export = exporting;
        Title = $"BotPlus RT   •   {(export ? "Экспорт листов" : "Менеджер листов")}   —   {project}";
        Width = export ? 1220 : Math.Min(1510, SystemParameters.WorkArea.Width);
        Height = 740; MinWidth = 900; MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        BotPlusTheme.Apply(this);
        Content = body;
        if (!export) rows.Sort(SheetList.DefaultOrder);
        view = new ListCollectionView(rows);
        VirtualizingPanel.SetIsVirtualizingWhenGrouping(grid, true);
        var tools = export ? Bar() : new WrapPanel();
        if (!export)
        {
            search.Width = 138;
            var strip = new ScrollViewer { Content = tools, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new(0, 0, 0, 6) };
            DockPanel.SetDock(strip, Dock.Top);
            body.Children.Add(strip);
        }
        Add(tools, "Поиск", search);
        search.TextChanged += (_, _) =>
        {
            Commit();
            string query = search.Text.Trim();
            view.Filter = query.Length == 0 ? null : o => o is SheetRow r &&
            $"{r.Number} {r.Name} {r.Block} {r.Group} {r["Section"]} {r.Fields.GetValueOrDefault(SheetExportSettings.Section)}".Contains(query, StringComparison.OrdinalIgnoreCase);
            Count();
        };
        var actions = Bar(Dock.Bottom);
        if (export)
        {
            Button(tools, "Выбрать видимые", () => Mark(true));
            Button(tools, "Снять все", () => Mark(false));
            Button(actions, "Закрыть", Close).IsCancel = true;
        }
        else
        {
            toggle = Button(actions, "Выбрать все", () => Mark(!AllSelected()));
            toggle.Width = 112;
            toggle.ToolTip = "Отметить все строки по текущему поиску или снять все отметки";
        }
        Add(actions, status);
        if (export) ExportControls(tools, actions, directory, active);
        else ManagerControls(tools, actions, blocks);

        grid.Columns.Add(new DataGridTemplateColumn { Header = "✓", Width = 42, CellTemplate = Cell("""
            <CheckBox HorizontalAlignment="Center" VerticalAlignment="Center" IsChecked="{Binding Row.Marked,Mode=TwoWay,UpdateSourceTrigger=PropertyChanged}" Focusable="False"/>
            """) });
        void Column(string title, string property, int width, bool edit = false) =>
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = title, Binding = new Binding(edit ? $"Row[{property}]" : export ? property : $"Row.{property}") {
                    Mode = edit ? BindingMode.TwoWay : BindingMode.OneWay,
                    UpdateSourceTrigger = edit && property == "Number" ? UpdateSourceTrigger.Explicit : UpdateSourceTrigger.Default },
                SortMemberPath = property, CellStyle = edit ? Editable(property) : export ? null : Highlight(property, new Style(typeof(DataGridCell))),
                IsReadOnly = !edit, Width = width == 0 ? new DataGridLength(1, DataGridLengthUnitType.Star) : width,
                MinWidth = width == 0 ? 190 : 45
            });
        if (!export)
        {
            Column("Коллекция", "Group", 132);
            Column("Раздел проекта", "Section", 144, true);
        }
        Column("Номер", "Number", 115, !export);
        Column("Название листа", "Name", 0, !export);
        var title = grid.Columns.Last();
        grid.SizeChanged += (_, _) => title.Width = Math.Max(190, grid.ActualWidth - 26 -
            grid.Columns.Where(c => c != title).Sum(c => c.ActualWidth));
        if (export)
        {
            grid.Columns.Add(new DataGridTemplateColumn { Header = "Цвет PDF", Width = 142, CellTemplate = Cell("""
                <ComboBox SelectedValuePath="Content" SelectedValue="{Binding Color,Mode=TwoWay,UpdateSourceTrigger=PropertyChanged}">
                  <ComboBoxItem Content="Из настроек"/><ComboBoxItem Content="Цвет"/>
                  <ComboBoxItem Content="Полутона"/><ComboBoxItem Content="Чёрные линии"/>
                </ComboBox>
                """) });
        }
        if (export)
        {
            Column("Основная надпись", "Block", 210);
            Column("Высота, мм", "Height", 86);
            Column("Ширина, мм", "Width", 90);
            Column("Ориентация", "Orientation", 104);
        }
        else
        {
            grid.SelectionUnit = DataGridSelectionUnit.FullRow;
            grid.SelectionMode = DataGridSelectionMode.Extended;
            grid.SelectionChanged += (_, e) =>
            {
                if (bulk || e.OriginalSource != grid) return;
                bulk = true;
                foreach (Slot slot in e.RemovedItems) slot.Row.Marked = false;
                foreach (Slot slot in e.AddedItems) slot.Row.Marked = true;
                bulk = false;
                Count();
            };
            grid.CellEditEnding += (_, e) =>
            {
                if (e.EditAction != DataGridEditAction.Commit || e.Column.SortMemberPath != "Number" ||
                    e.EditingElement is not TextBox input || e.Row.Item is not Slot slot) return;
                var proposed = new List<string> { input.Text };
                input.Text = ResolveNumbers([slot.Row], proposed) ? proposed[0] : slot.Row.Number;
                input.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            };
            grid.FrozenColumnCount = 4;
            var rowStyle = new Style(typeof(DataGridRow));
            foreach (var (state, brush) in new[] { ("Новый", "BP.Done"), ("Копия", "BP.Selected") })
            {
                var trigger = new DataTrigger { Binding = new Binding("Row.State"), Value = state };
                trigger.Setters.Add(new Setter(BackgroundProperty, FindResource(brush)));
                rowStyle.Triggers.Add(trigger);
            }
            grid.RowStyle = rowStyle;
            void Field(string key, int width, params string[] choices)
            {
                string label = key switch { "Portrait" => "Ориентация", "Format" => "Формат", _ => SheetList.Labels[key] };
                if (choices.Length == 0) Column(label, key, width, true);
                else grid.Columns.Add(new ChoiceColumn(key)
                {
                    Header = label, Width = width, ItemsSource = choices,
                    SelectedItemBinding = new Binding($"Row[{key}]") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
                    CellStyle = Editable(key, true)
                });
                grid.Columns.Last().SortMemberPath = $"[{key}]";
            }
            Field("Stage", 82);
            Field("Format", 78, Enumerable.Range(1, 5).Select(n => $"А{n}").ToArray());
            Field("Factor", 88, Enumerable.Range(1, 10).Select(n => n.ToString()).ToArray());
            Field("Portrait", 122, "Альбомная", "Книжная");
            Field("Custom", 163, "Да", "Нет");
            Column("Основная надпись", "Block", 170);
            EnableFill();
            grid.Sorting += SortSheets;
        }
        if (export) grid.ItemsSource = view;
        else
        {
            RefreshSlots();
            ((System.Collections.Specialized.INotifyCollectionChanged)view).CollectionChanged += (_, _) => RefreshSlots();
        }
        body.Children.Add(grid);
        foreach (var row in rows) Watch(row);
        Count();
    }

    // Keep realized WPF cells alive when sorting. The view owns the order and filtering.
    internal sealed class Slot(SheetRow row) : INotifyPropertyChanged
    {
        public SheetRow Row { get; private set; } = row;
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void Bind(SheetRow current)
        {
            Row = current;
            PropertyChanged?.Invoke(this, new(nameof(Row)));
        }
    }

    Slot[] slots = [];
    void RefreshSlots()
    {
        bulk = true;
        var current = (grid.CurrentItem as Slot)?.Row;
        var column = grid.CurrentColumn;
        grid.UnselectAll();
        if (slots.Length != view.Count || grid.ItemsSource == null)
        {
            slots = view.Cast<SheetRow>().Select(r => new Slot(r)).ToArray();
            grid.ItemsSource = slots;
        }
        else
        {
            int index = 0;
            foreach (SheetRow row in view) slots[index++].Bind(row);
        }
        if (column != null && slots.FirstOrDefault(s => s.Row == current) is Slot slot)
            grid.CurrentCell = new DataGridCellInfo(slot, column);
        SyncSelection();
    }

    void SyncSelection()
    {
        bulk = true;
        foreach (var slot in slots)
            if (slot.Row.Marked) grid.SelectedItems.Add(slot);
        bulk = false;
    }

    // Only the active editor needs a ComboBox and its popup.
    sealed class ChoiceColumn(string key) : DataGridComboBoxColumn
    {
        protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
        {
            var text = new TextBlock();
            text.SetBinding(TextBlock.TextProperty, new Binding($"Row[{key}]") { Mode = BindingMode.OneWay });
            return text;
        }

        protected override object PrepareCellForEdit(FrameworkElement editingElement, RoutedEventArgs editingEventArgs)
        {
            var old = base.PrepareCellForEdit(editingElement, editingEventArgs);
            if (editingElement is ComboBox combo) combo.IsDropDownOpen = true;
            return old;
        }
    }

    void SortSheets(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        bool descending = e.Column.SortDirection == ListSortDirection.Ascending;
        string key = e.Column.SortMemberPath.Trim('[', ']');
        foreach (var column in grid.Columns) column.SortDirection = null;
        e.Column.SortDirection = descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        view.CustomSort = Comparer<SheetRow>.Create((a, b) =>
        {
            string Value(SheetRow r) => key switch
            {
                "Block" => r.Block, "Group" => r.Group, _ => r[key]
            };
            int order = SheetList.Compare(Value(a), Value(b));
            if (order == 0) return SheetList.Compare(a.Number, b.Number);
            return descending ? -order : order;
        });
    }

    static Style Editable(string key, bool choice = false)
    {
        var style = new Style(typeof(DataGridCell));
        style.Setters.Add(new Setter(TagProperty, key));
        style.Setters.Add(new Setter(BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(TemplateProperty, (ControlTemplate)XamlReader.Parse("""
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="DataGridCell">
              <Grid Background="{TemplateBinding Background}">
                <Border x:Name="frame" BorderThickness="1" Padding="3,0">
                  <ContentPresenter VerticalAlignment="Center"/>
                </Border>
                <!--arrow-->
                <Border x:Name="handle" Tag="FillHandle" Width="12" Height="12" HorizontalAlignment="Right"
                    VerticalAlignment="Bottom" Background="{DynamicResource BP.Accent}" BorderBrush="{DynamicResource BP.Input}"
                    BorderThickness="1" Cursor="Cross" ToolTip="Протянуть вниз • Ctrl — копировать" Visibility="Collapsed"/>
              </Grid>
              <ControlTemplate.Triggers>
                <Trigger Property="IsSelected" Value="True">
                  <Setter TargetName="frame" Property="BorderBrush" Value="{DynamicResource BP.Accent}"/>
                  <Setter TargetName="frame" Property="Background" Value="#553BA3DD"/>
                </Trigger>
                <Trigger Property="IsKeyboardFocusWithin" Value="True">
                  <Setter TargetName="handle" Property="Visibility" Value="Visible"/>
                </Trigger>
                <Trigger Property="IsEditing" Value="True">
                  <Setter TargetName="handle" Property="Visibility" Value="Collapsed"/>
                </Trigger>
                <Trigger Property="IsEnabled" Value="False">
                  <Setter TargetName="frame" Property="Opacity" Value="0.5"/>
                  <Setter TargetName="handle" Property="Visibility" Value="Collapsed"/>
                </Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
            """.Replace("<!--arrow-->", choice ? """
                <TextBlock Text="▾" IsHitTestVisible="False" HorizontalAlignment="Right" Margin="0,1,6,0"
                    VerticalAlignment="Top" Foreground="{DynamicResource BP.Muted}"/>
                """ : ""))));
        if (SheetList.Labels.ContainsKey(key))
        {
            var locked = new DataTrigger { Binding = new Binding($"Row.Writable[{key}]"), Value = false };
            locked.Setters.Add(new Setter(IsEnabledProperty, false));
            locked.Setters.Add(new Setter(ToolTipProperty, "Параметр отсутствует или доступен только для чтения"));
            locked.Setters.Add(new Setter(ToolTipService.ShowOnDisabledProperty, true));
            style.Triggers.Add(locked);
        }
        return Highlight(key, style);
    }

    sealed class Invisible : IValueConverter
    {
        public object Convert(object value, Type type, object parameter, System.Globalization.CultureInfo culture) =>
            value is string s && SheetList.Visible(s) != s;
        public object ConvertBack(object value, Type type, object parameter, System.Globalization.CultureInfo culture) =>
            throw new NotSupportedException();
    }

    static Style Highlight(string key, Style style)
    {
        var trigger = new DataTrigger { Value = true,
            Binding = new Binding(key is "Group" or "Block" ? $"Row.{key}" : $"Row[{key}]") { Converter = new Invisible() } };
        trigger.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromArgb(135,226,137,19))));
        trigger.Setters.Add(new Setter(ToolTipProperty, "В ячейке есть скрытый символ"));
        style.Triggers.Add(trigger);
        return style;
    }

    internal static void Fill(IList<SheetRow> items, int first, int last, string key, bool copy)
    {
        string source = items[first][key];
        for (int i = first + 1; i <= last; i++)
            if (items[i].Writable.GetValueOrDefault(key, true))
                items[i][key] = SheetList.Next(key, source, i - first, copy);
    }

    void EnableFill()
    {
        List<SheetRow>? items = null;
        int first = 0, last = 0;
        string key = "";
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(85) };
        void Stop()
        {
            items = null;
            timer.Stop();
            if (grid.IsMouseCaptured) grid.ReleaseMouseCapture();
            Count();
        }
        void Track(Point point)
        {
            if (items == null) return;
            // Hit the frozen collection column even if the pointer leaves the grid horizontally.
            var hit = new Point(135, Math.Clamp(point.Y, 2, grid.ActualHeight - 21));
            if (grid.InputHitTest(hit) is DependencyObject target &&
                ItemsControl.ContainerFromElement(grid, target) is DataGridRow row)
                last = Math.Max(first, row.GetIndex());
            else if (point.Y < 30) last = first;
            else if (grid.ItemContainerGenerator.ContainerFromIndex(items.Count - 1) is DataGridRow end &&
                     point.Y > end.TranslatePoint(new Point(), grid).Y) last = items.Count - 1;
            bool copy = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            status.Text = $"Заполнение ↓   {last - first}    •    {SheetList.Next(key, items[first][key], last - first, copy)}";
        }
        timer.Tick += (_, _) =>
        {
            if (items == null) return;
            var point = Mouse.GetPosition(grid);
            if (point.Y >= grid.ActualHeight - 22 && last + 1 < items.Count)
            {
                grid.ScrollIntoView(slots[Math.Min(items.Count - 1, last + 2)]);
                grid.UpdateLayout();
                Track(point);
            }
        };
        grid.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is not Border { Tag: "FillHandle", TemplatedParent: DataGridCell cell })
            {
                var target = e.OriginalSource as DependencyObject;
                while (target is Visual && target is not DataGridCell) target = VisualTreeHelper.GetParent(target);
                if (target is DataGridCell { Column: ChoiceColumn choice, IsEnabled: true, IsEditing: false } input &&
                    e.GetPosition(input).X >= input.ActualWidth - 24)
                {
                    e.Handled = true;
                    grid.CurrentCell = new DataGridCellInfo(input.DataContext, choice);
                    grid.SelectedItem = input.DataContext;
                    grid.BeginEdit();
                }
                return;
            }
            if (cell.Tag is not string field || cell.DataContext is not Slot { Row: var source }) return;
            e.Handled = true;
            Commit();
            if (!grid.CaptureMouse()) return;
            key = field;
            items = view.Cast<SheetRow>().ToList();
            first = last = items.IndexOf(source);
            if (first < 0) { Stop(); return; }
            timer.Start();
        };
        grid.PreviewMouseMove += (_, e) => { if (items != null) { Track(e.GetPosition(grid)); e.Handled = true; } };
        grid.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (items == null) return;
            e.Handled = true;
            Track(e.GetPosition(grid));
            var range = items;
            bool copy = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            Stop();
            if (key == "Number")
            {
                var targets = range.GetRange(first + 1, last - first);
                var numbers = targets.Select((_,i) => SheetList.Next(key, range[first].Number, i + 1, copy)).ToList();
                if (!ResolveNumbers(targets, numbers)) return;
                for (int i = 0; i < targets.Count; i++) targets[i][key] = numbers[i];
            }
            else Fill(range, first, last, key, copy);
            view.Refresh();
        };
        grid.LostMouseCapture += (_, _) => { if (items != null && !grid.IsMouseCaptured) Stop(); };
        PreviewKeyDown += (_, e) => { if (items != null && e.Key == Key.Escape) { Stop(); e.Handled = true; } };
        grid.BeginningEdit += (_, e) =>
        {
            string field = e.Column.SortMemberPath.Trim('[', ']');
            if (e.Row.Item is Slot slot && !slot.Row.Writable.GetValueOrDefault(field, true)) e.Cancel = true;
        };
    }

    static DataTemplate Cell(string inner) => (DataTemplate)XamlReader.Parse(
        "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" + inner + "</DataTemplate>");

    WrapPanel Bar(Dock side = Dock.Top)
    {
        var bar = new WrapPanel();
        DockPanel.SetDock(bar, side);
        body.Children.Add(bar);
        return bar;
    }

    static void Add(Panel bar, params object[] controls)
    {
        foreach (var item in controls)
        {
            var element = item as FrameworkElement ?? new TextBlock { Text = item.ToString() };
            element.VerticalAlignment = VerticalAlignment.Center;
            element.Margin = new(0, 4, 10, 4);
            bar.Children.Add(element);
        }
    }

    Button Button(Panel bar, string label, Action action)
    {
        var button = new Button { Content = label, Padding = new(12, 5, 12, 5) };
        button.Click += (_, _) =>
        {
            try { Commit(); action(); }
            catch (Exception ex) { MessageBox.Show(this, ex.GetBaseException().Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        Add(bar, button);
        return button;
    }

    void Commit()
    {
        grid.CommitEdit(DataGridEditingUnit.Cell, true);
        grid.CommitEdit(DataGridEditingUnit.Row, true);
    }

    bool bulk;
    void Watch(SheetRow row) => row.PropertyChanged += (_, e) => { if (bulk || e.PropertyName != nameof(SheetRow.Marked)) return;
        if (!export && slots.FirstOrDefault(s => s.Row == row) is Slot slot)
        {
            if (row.Marked) grid.SelectedItems.Add(slot);
            else grid.SelectedItems.Remove(slot);
        }
        Count(); };
    readonly HashSet<CheckBox> headers = [];
    static IEnumerable<SheetRow> Leaves(CollectionViewGroup group)
    {
        foreach (var item in group.Items)
            if (item is SheetRow row) yield return row;
            else if (item is CollectionViewGroup nested)
                foreach (var child in Leaves(nested)) yield return child;
    }

    static void Sync(CheckBox box)
    {
        if (box.DataContext is CollectionViewGroup g)
            box.IsChecked = g.ItemCount > 0 && Leaves(g).All(r => r.Marked);
    }

    bool AllSelected() => rows.Any(r => r.Marked) && view.Cast<SheetRow>().All(r => r.Marked);

    void Count()
    {
        status.Text = $"Листов  {rows.Count}     Показано  {view.Count}     Выбрано  {rows.Count(r => r.Marked)}";
        if (toggle != null) toggle.Content = AllSelected() ? "Снять все" : "Выбрать все";
        if (restore != null)
        {
            restore.Visibility = Deleted.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            restore.Content = $"Вернуть удалённые ({Deleted.Count})";
        }
        foreach (var header in headers) Sync(header);
    }
    void Mark(bool value, IEnumerable<SheetRow>? subset = null)
    {
        bulk = true;
        foreach (var r in subset ?? (value ? view.Cast<SheetRow>() : rows)) r.Marked = value;
        if (!export)
        {
            if (value) grid.SelectAll(); else grid.UnselectAll();
        }
        bulk = false;
        Count();
    }

    internal Action<Window,SheetRow>? PreviewSheet { get; set; }
    internal Func<string,bool>? ConfirmNumber { get; set; }

    bool ResolveNumbers(IReadOnlyList<SheetRow> changed, List<string> numbers)
    {
        var excluded = changed.ToHashSet();
        static (long,string) Key(SheetRow row,string number) =>
            (row.CollectionId, SheetList.Visible(number.Trim()).ToUpperInvariant());
        var used = rows.Where(r => !excluded.Contains(r)).GroupBy(r => Key(r,r.Number))
            .ToDictionary(g => g.Key, g => g.Select(r => r.Number).ToList());
        for (int i = 0; i < changed.Count; i++)
        {
            var row = changed[i];
            string value = numbers[i].Trim();
            var key = Key(row,value);
            if (!used.TryGetValue(key, out var group)) used[key] = group = [];
            if ((value != row.Number || group.Contains(value,StringComparer.OrdinalIgnoreCase)) &&
                SheetList.Suggest(value, group) is string candidate)
            {
                string question = $"В коллекции «{row.Group}» уже есть номер «{SheetList.Visible(value)}».\n" +
                    $"Добавить скрытый символ U+{(int)candidate[^1]:X4} и сохранить видимый номер?";
                if (!(ConfirmNumber?.Invoke(question) ?? (MessageBox.Show(this, question, "Повтор номера листа",
                    MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK))) return false;
                numbers[i] = candidate;
            }
            group.Add(numbers[i]);
        }
        return true;
    }

    void ManagerControls(Panel tools, Panel actions, Dictionary<long,string> blocks)
    {
        search.Width = 260;
        var menu = new ContextMenu();
        BotPlusTheme.Apply(menu);
        menu.Template = (ControlTemplate)XamlReader.Parse("""
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="ContextMenu">
              <Border Background="{DynamicResource BP.Input}" BorderBrush="{DynamicResource BP.Border}"
                      BorderThickness="1" Padding="3" CornerRadius="3">
                <ItemsPresenter/>
              </Border>
            </ControlTemplate>
            """);
        grid.ContextMenu = menu;
        var trigger = new Button { Content = "Действия  ▾", Padding = new(12,5,12,5) };
        Add(tools,trigger);
        trigger.Click += (_, _) =>
        {
            menu.PlacementTarget = trigger;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        };
        grid.ContextMenuOpening += (_, _) =>
        {
            menu.PlacementTarget = grid;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        };
        grid.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(grid, (DependencyObject)e.OriginalSource) is DataGridRow { Item: Slot slot }
                && !slot.Row.Marked) grid.SelectedItem = slot;
        };
        void Command(string caption, Action run)
        {
            var item = new MenuItem { Header = caption };
            item.Click += (_, _) =>
            {
                try { Commit(); run(); }
                catch (Exception ex) { MessageBox.Show(this, ex.GetBaseException().Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
            };
            menu.Items.Add(item);
        }

        bool Ask(string title, params object[] controls)
        {
            var content = new StackPanel { Margin = new(18), Width = 340 };
            var dialog = new Window { Title = title, Owner = this, Content = content,
                SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner };
            BotPlusTheme.Apply(dialog);
            Add(content, controls);
            var buttons = new WrapPanel { Margin = new(0,12,0,0), HorizontalAlignment = HorizontalAlignment.Right };
            content.Children.Add(buttons);
            var ok = new Button { Content = title, IsDefault = true, Padding = new(12,5,12,5) };
            ok.Click += (_, _) => dialog.DialogResult = true;
            Add(buttons, ok, new Button { Content = "Отмена", IsCancel = true, Padding = new(12,5,12,5) });
            return dialog.ShowDialog() == true;
        }

        void Create(bool above)
        {
            if (blocks.Count == 0) throw new Exception("Загрузите основную надпись в проект.");
            var anchor = Anchor(above);
            var block = new ComboBox { ItemsSource = blocks.Values.ToList(),
                SelectedIndex = Math.Max(0, blocks.Values.ToList().IndexOf(anchor?.Block ?? "")) };
            var amount = new TextBox { Text = "1" };
            if (!Ask(above ? "Добавить сверху" : "Добавить снизу", "Основная надпись", block, "Количество", amount)) return;
            if (!int.TryParse(amount.Text, out int n) || n < 1 || n > 500) throw new Exception("Укажите от 1 до 500 листов.");
            long id = blocks.Keys.ElementAt(block.SelectedIndex);
            Insert(Enumerable.Range(1, n).Select(_ => new SheetRow(0, "", "Новый лист")
            {
                BlockId = id, Block = blocks[id], CollectionId = anchor?.CollectionId ?? -1,
                Group = anchor?.Group ?? "Без коллекции"
            }).ToList(), above);
        }
        void Copy(bool above)
        {
            var originals = Checked();
            if (originals.Any(r => r.Id == 0)) throw new Exception("Сначала примените новые листы.");
            var mode = new ComboBox { ItemsSource = new[] { "Только лист", "С детализацией", "С видами",
                "С видами и детализацией", "С зависимыми видами" }, SelectedIndex = 0 };
            if (!Ask(above ? "Копировать сверху" : "Копировать снизу", $"Листов для копирования • {originals.Count}", mode)) return;
            Insert(originals.Select(r =>
            {
                var copy = new SheetRow(0, "", r.Name)
                {
                    SourceId = r.Id, DuplicateMode = mode.SelectedIndex, Block = r.Block,
                    Width = r.Width, Height = r.Height, CollectionId = r.CollectionId, Group = r.Group
                };
                foreach (var key in SheetList.Labels.Keys)
                {
                    copy.Load(key, r.Initial(key), r.Writable[key]);
                    copy[key] = r[key];
                }
                return copy;
            }).ToList(), above);
        }
        Command("Добавить сверху", () => Create(true));
        Command("Добавить снизу", () => Create(false));
        Command("Копировать сверху", () => Copy(true));
        Command("Копировать снизу", () => Copy(false));
        Command("Удалить", () =>
        {
            var selected = Checked().ToHashSet();
            Deleted.AddRange(selected.Where(r => r.Id != 0));
            rows.RemoveAll(selected.Contains);
            view.Refresh(); Count();
        });
        Command("Перенумеровать", () =>
        {
            var selected = Checked();
            var prefix = new TextBox();
            var start = new TextBox { Text = "01" };
            if (!Ask("Перенумеровать", "Префикс", prefix, "Начальный номер", start)) return;
            if (!int.TryParse(start.Text, System.Globalization.NumberStyles.None, null, out int first) || start.Text.Length > 9)
                throw new Exception("Введите начальный номер от 0 до 999999999.");
            var numbers = selected.Select((_,i) => prefix.Text + (first+i).ToString("D" + start.Text.Length)).ToList();
            if (!ResolveNumbers(selected, numbers)) return;
            for (int i = 0; i < selected.Count; i++) selected[i]["Number"] = numbers[i];
            view.Refresh();
        });

        SheetRow Single()
        {
            var selected = Checked();
            if (selected.Count != 1) throw new Exception("Выберите один лист.");
            return selected[0];
        }
        Button(actions, "Открыть лист", () =>
        {
            var row = Single();
            if (Deleted.Count > 0 || rows.Any(r => r.Changed))
            {
                if (MessageBox.Show(this, "Применить изменения перед открытием листа?", Title,
                    MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK || !Save()) return;
            }
            OpenId = row.CreatedId ?? row.Id;
            DialogResult = true;
        });
        Button(actions, "Предпросмотр", () =>
        {
            var row = Single();
            if (row.Id == 0) throw new Exception("Сначала примените создание листа.");
            PreviewSheet?.Invoke(this, row);
        }).ToolTip =
            "Показать лист из модели без неприменённых правок";
        restore = Button(actions, "Вернуть удалённые", () =>
        {
            rows.AddRange(Deleted);
            Deleted.Clear();
            rows.Sort(SheetList.DefaultOrder);
            search.Clear();
            view.Refresh(); Count();
        });
        Button(actions, "Применить все изменения", () => { if (Save()) DialogResult = true; });
        bool Save()
        {
            SheetList.Validate(rows);
            if (Deleted.Count > 0)
            {
                string list = string.Join("\n", Deleted.Take(12).Select(r => $"{r.Group} • {r.OriginalNumber} — {r.OriginalName}"));
                if (Deleted.Count > 12) list += $"\n… и ещё {Deleted.Count - 12}";
                if (MessageBox.Show(this, $"Удалить из проекта листы ({Deleted.Count}) вместе с размещением видов и оформлением?\n\n{list}",
                    "Подтвердите удаление листов", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return false;
            }
            SaveChanges?.Invoke(Deleted);
            return true;
        }
    }

    List<SheetRow> Checked()
    {
        var selected = view.Cast<SheetRow>().Where(r => r.Marked).ToList();
        if (selected.Count == 0) throw new Exception("Отметьте листы в таблице.");
        if (selected.Count != rows.Count(r => r.Marked)) throw new Exception("Среди отмеченных есть скрытые листы. Очистите поиск или снимите все отметки.");
        return selected;
    }

    SheetRow? Anchor(bool above) => above ? slots.FirstOrDefault(s => s.Row.Marked)?.Row :
        slots.LastOrDefault(s => s.Row.Marked)?.Row;

    internal void Insert(List<SheetRow> added, bool above)
    {
        var anchor = Anchor(above);
        if (view.CustomSort != null)
        {
            var displayed = slots.Select(s => s.Row).ToList();
            var visible = displayed.ToHashSet();
            int position = 0;
            for (int i = 0; i < rows.Count; i++)
                if (visible.Contains(rows[i])) rows[i] = displayed[position++];
        }
        search.Clear();
        view.CustomSort = null;
        foreach (var column in grid.Columns) column.SortDirection = null;
        int index = anchor == null ? (above ? 0 : rows.Count) : rows.IndexOf(anchor) + (above ? 0 : 1);
        Mark(false);
        var used = rows.Select(r => SheetList.Visible(r.Number)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int next = 1;
        foreach (var r in added)
        {
            while (!used.Add(next.ToString())) next++;
            r.Number = next.ToString();
            r.Marked = true;
            Watch(r);
        }
        rows.InsertRange(index, added);
        view.Refresh();
        Count();
        grid.ScrollIntoView(slots[index]);
    }

    sealed class SheetGrouping(string key) : GroupDescription
    {
        public override object GroupNameFromItem(object item, int level, System.Globalization.CultureInfo culture) =>
            Value((SheetRow)item);

        internal string Value(SheetRow row)
        {
            if (key == "Основная надпись") return row.Block;
            return row.Fields.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
                ? value : "Без значения";
        }
    }

    string[] GroupKeys() => groups.Where(g => g.SelectedIndex > 0).Select(g => (string)g.SelectedItem).Distinct().ToArray();

    IComparer<SheetRow>? exportOrder;
    internal List<SheetRow> SelectedForExport() =>
        rows.Where(r => r.Marked).OrderBy(r => r, exportOrder).ToList();

    void SavePreferences()
    {
        Settings.Groups = GroupKeys();
        Settings.Color = DefaultColor;
        Settings.Formats = Formats.Length == 0 ? [SheetExportSettings.Combined] : Formats;
        Settings.Folder = Folder;
        Settings.CombinedName = combinedName.Text.Trim();
        if (settingsPath != null) Settings.Save(settingsPath);
    }

    void ExportControls(Panel tools, Panel actions, string? directory, long active)
    {
        var fields = new[] { "Без группировки", "Коллекция", SheetExportSettings.Section, "Основная надпись" }
            .Union(rows.SelectMany(r => r.Fields.Keys).Order()).ToArray();
        var grouping = Bar();
        Add(grouping, "Группировать по");
        void Regroup(DataGridColumn? manual = null)
        {
            var levels = GroupKeys().Select(key => new SheetGrouping(key)).ToArray();
            bool descending = manual?.SortDirection == ListSortDirection.Ascending;
            foreach (var column in grid.Columns) column.SortDirection = null;
            if (manual != null) manual.SortDirection = descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
            string ManualValue(SheetRow row) => manual?.SortMemberPath switch
            {
                "Name" => row.Name, "Number" => row.Number, "Block" => row.Block,
                "Width" => row.Width?.ToString() ?? "", "Height" => row.Height?.ToString() ?? "",
                "Orientation" => row.Orientation, _ => ""
            };
            using (view.DeferRefresh())
            {
                view.GroupDescriptions.Clear();
                foreach (var level in levels) view.GroupDescriptions.Add(level);
                var orderByGroup = Comparer<SheetRow>.Create((a,b) =>
                {
                    foreach (var level in levels)
                    {
                        string left = level.Value(a), right = level.Value(b);
                        int order = SheetList.Compare(left, right);
                        if (order == 0) order = string.CompareOrdinal(left, right);
                        if (order != 0) return order;
                    }
                    if (manual != null)
                    {
                        int order = SheetList.Compare(ManualValue(a), ManualValue(b));
                        if (order != 0) return descending ? -order : order;
                    }
                    int number = SheetList.Compare(a.Number, b.Number);
                    return number != 0 ? number : a.Id.CompareTo(b.Id);
                });
                exportOrder = orderByGroup;
                view.CustomSort = orderByGroup;
            }
            Count();
        }
        grid.Sorting += (_, e) => { e.Handled = true; Regroup(e.Column); };
        for (int i = 0; i < groups.Length; i++)
        {
            var group = groups[i];
            group.Width = 234;
            group.ItemsSource = fields;
            group.SelectedIndex = Math.Max(0, Array.IndexOf(fields, Settings.Groups.ElementAtOrDefault(i)));
            if (i > 0) Add(grouping, "→");
            Add(grouping, group);
            group.SelectionChanged += (_, _) => Regroup();
        }
        var headerStyle = new Style(typeof(CheckBox), (Style)FindResource(typeof(CheckBox)));
        headerStyle.Setters.Add(new EventSetter(LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            var box = (CheckBox)sender;
            headers.Add(box);
            Sync(box);
        })));
        headerStyle.Setters.Add(new EventSetter(UnloadedEvent, new RoutedEventHandler((sender, _) => headers.Remove((CheckBox)sender))));
        grid.Resources["GroupCheck"] = headerStyle;
        for (int i = 0; i < groups.Length; i++) grid.GroupStyle.Add(new GroupStyle
        {
            ContainerStyle = (Style)XamlReader.Parse($$"""
                <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="GroupItem">
                  <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="GroupItem">
                    <Expander IsExpanded="True" Foreground="{DynamicResource BP.Text}">
                      <Expander.Header><StackPanel Orientation="Horizontal" Margin="{{i * 22}},0,0,0">
                        <CheckBox Tag="group" Style="{DynamicResource GroupCheck}" Margin="4,0,10,0"/>
                        <TextBlock Text="{Binding Name}" FontWeight="SemiBold"/>
                        <TextBlock Text="{Binding ItemCount}" Margin="12,0" Foreground="{DynamicResource BP.Muted}"/>
                      </StackPanel></Expander.Header>
                      <ItemsPresenter/>
                    </Expander>
                  </ControlTemplate></Setter.Value></Setter>
                </Style>
                """)
        });
        grid.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is CheckBox { Tag: "group", DataContext: CollectionViewGroup g } check)
                Mark(check.IsChecked == true, Leaves(g));
        }));
        Regroup();
        var options = Bar(Dock.Bottom);
        foreach (string format in new[] { "PDF", "Объединённый PDF", "DWG", "DXF", "DWF", "DWFx" })
        {
            var check = new CheckBox { Content = format, IsChecked = Settings.Formats.Contains(format) };
            formats.Add(check);
            Add(options, check);
        }
        color.ItemsSource = Colors; color.SelectedIndex = Math.Max(0, Array.IndexOf(Colors, Settings.Color));
        Add(options, "Цвет PDF", color);
        void Configure(bool pdf)
        {
            var dialog = new ExportOptionsWindow(pdf ? Settings : ProjectSettings, pdf, setups) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            Settings = dialog.Settings;
            SavePreferences();
        }
        Button(options, "Настройки PDF…", () => Configure(true));
        Button(options, "Настройки DWG…", () => Configure(false));
        var path = Bar(Dock.Bottom);
        folder.Text = Path.IsPathFullyQualified(Settings.Folder) ? Settings.Folder :
            directory ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        folder.Width = 405;
        Add(path, "Папка", folder);
        Button(path, "Обзор…", () =>
        {
            var dialog = new OpenFolderDialog { InitialDirectory = Folder };
            if (dialog.ShowDialog(this) == true) folder.Text = dialog.FolderName;
        });
        Button(path, "Папка проекта", () => folder.Text = directory!).IsEnabled = directory != null;
        combinedName.Text = Settings.CombinedName;
        Add(path, "Имя объединённого PDF", combinedName);
        Closing += (_, e) =>
        {
            try { SavePreferences(); }
            catch (Exception ex) { MessageBox.Show(this, "Не удалось сохранить настройки. " + ex.Message, Title); }
        };
        void Send(List<SheetRow> selected)
        {
            if (selected.Count == 0 || Formats.Length == 0) throw new Exception("Выберите листы и формат.");
            if (!Path.IsPathFullyQualified(Folder)) throw new Exception("Укажите полный путь к папке.");
            if (Formats.Contains("DWG") && ProjectSettings.Setup != SheetExportSettings.Standard && !setups.Contains(Settings.Setup))
                throw new Exception($"Набор DWG «{Settings.Setup}» отсутствует в проекте. Выберите другой в настройках DWG.");
            if (Formats.Contains(SheetExportSettings.Combined) && string.IsNullOrWhiteSpace(combinedName.Text))
                throw new Exception("Укажите имя объединённого PDF.");
            if (Formats.Contains("Объединённый PDF") && selected.Select(r => r.Color == "Из настроек" ? DefaultColor : r.Color).Distinct().Count() > 1)
                throw new Exception("Для объединённого PDF выберите единый цвет для всех листов.");
            Output = selected;
            DialogResult = true;
        }
        Button(actions, "Экспорт", () => Send(SelectedForExport()));
        Button(actions, "Экспорт текущего", () => Send(rows.Where(r => r.Id == active).ToList())).IsEnabled = rows.Any(r => r.Id == active);
    }
}
