using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using BotPlus.Shared;

namespace BotPlus.RT;

internal sealed class ViewManagerWindow : Window
{
    readonly DataGrid grid = new()
    {
        AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
        HeadersVisibility = DataGridHeadersVisibility.Column, RowHeight = 30,
        SelectionMode = DataGridSelectionMode.Single, CanUserReorderColumns = false
    };
    readonly TextBlock status = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly List<ViewManagerRow> rows;
    readonly ListCollectionView list;
    readonly Action<List<ViewManagerRow>> apply;
    internal long? OpenId { get; private set; }

    internal ViewManagerWindow(string project, List<ViewManagerRow> items, Dictionary<long,string> filters,
        long active, Action<List<ViewManagerRow>> save)
    {
        Title = $"BotPlus RT   •   Менеджер видов   —   {project}";
        Width = Math.Min(1510, SystemParameters.WorkArea.Width);
        Height = Math.Min(740, SystemParameters.WorkArea.Height);
        MinWidth = 900; MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        BotPlusTheme.Apply(this);
        rows = items;
        apply = save;
        list = new ListCollectionView(rows);
        var body = new DockPanel { Margin = new(16) };
        Content = body;
        WrapPanel Bar(Dock dock)
        {
            var bar = new WrapPanel { Margin = new(0, 4, 0, 4) };
            DockPanel.SetDock(bar, dock);
            body.Children.Add(bar);
            return bar;
        }
        void Add(Panel bar, FrameworkElement item)
        {
            item.Margin = new(0, 3, 8, 3);
            item.VerticalAlignment = VerticalAlignment.Center;
            bar.Children.Add(item);
        }
        void Button(Panel bar, string title, Action action)
        {
            var button = new Button { Content = title, Padding = new(12,5,12,5) };
            button.Click += (_, _) =>
            {
                try { Commit(); action(); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
            };
            Add(bar, button);
        }
        ComboBox Choice(Panel bar, string first, IEnumerable<string> labels, double width)
        {
            var box = new ComboBox { Width = width, ItemsSource = labels.Prepend(first).ToArray(), SelectedIndex = 0 };
            Add(bar, box);
            return box;
        }
        var top = Bar(Dock.Top);
        Add(top, new TextBlock { Text = "Поиск" });
        var search = new TextBox { Width = 170 };
        Add(top, search);
        var kind = Choice(top, "Все типы", rows.Select(r => r.Kind).Distinct().Order(), 170);
        var level = Choice(top, "Все уровни", rows.Select(r => r.Level).Distinct().Order(), 150);
        var template = Choice(top, "Все шаблоны", rows.Select(r => r.Template).Distinct().Order(), 190);
        var sheet = Choice(top, "Все виды", ["На листах", "Без листа"], 130);
        var keys = filters.Keys.ToArray();
        var assigned = Choice(top, "Любой фильтр", filters.Values, 190);
        ComboBox[] selectors = [kind, level, template, sheet, assigned];
        string? Value(ComboBox box) => box.SelectedIndex > 0 ? box.SelectedItem as string : null;
        void Refresh()
        {
            Commit();
            string query = search.Text.Trim();
            long? key = assigned.SelectedIndex > 0 ? keys[assigned.SelectedIndex - 1] : null;
            list.Filter = o => ((ViewManagerRow)o).Matches(query, Value(kind), Value(level), Value(template), sheet.SelectedIndex, key);
            Count();
        }
        foreach (var box in selectors) box.SelectionChanged += (_, _) => Refresh();
        search.TextChanged += (_, _) => Refresh();
        Button(top, "Сбросить отбор", () =>
        {
            search.Clear();
            foreach (var box in selectors) box.SelectedIndex = 0;
        });

        var tools = Bar(Dock.Top);
        Add(tools, new TextBlock { Text = "Фильтр Revit" });
        var target = Choice(tools, keys.Length == 0 ? "В проекте нет фильтров" : "Выберите фильтр", filters.Values, 265);
        target.IsEnabled = keys.Length > 0;
        void Set(bool add)
        {
            if (target.SelectedIndex <= 0) throw new InvalidOperationException("Выберите фильтр проекта.");
            var selected = Checked();
            var blocked = selected.Count(r => r.Restriction.Length > 0);
            if (blocked == selected.Count) throw new InvalidOperationException("Фильтры недоступны для всех отмеченных видов. Проверьте столбец «Ограничения».");
            if (blocked > 0 && !Confirm($"Пропустить {blocked} из {selected.Count} видов с ограничениями?")) return;
            foreach (var row in selected) row.SetFilter(keys[target.SelectedIndex - 1], add);
            Refresh();
        }
        Button(tools, "Назначить", () => Set(true));
        Button(tools, "Снять с видов", () => Set(false));
        var mode = Choice(tools, "Обычная копия", ["С детализацией", "Зависимый вид"], 168);
        Button(tools, "Дублировать", () =>
        {
            foreach (var row in Checked()) row.CopyMode = mode.SelectedIndex;
            Refresh();
        });
        Button(tools, "Отменить правки отмеченных", () =>
        {
            foreach (var row in Checked()) { row.Changes.Clear(); row.Name = row.Original; row.CopyMode = -1; }
            Refresh();
        });

        var bottom = Bar(Dock.Bottom);
        Button(bottom, "Выбрать видимые", () => Mark(true));
        Button(bottom, "Снять отметки", () => Mark(false));
        Button(bottom, "Открыть вид", () =>
        {
            var selected = rows.Where(r => r.Marked).ToList();
            var row = selected.Count == 0 ? grid.SelectedItem as ViewManagerRow : selected.Count == 1 ? selected[0] : null;
            if (row == null) throw new InvalidOperationException("Выберите один вид.");
            Save(row.Id);
        });
        Button(bottom, "Применить все изменения", () => Save(null));
        Button(bottom, "Закрыть", Close);
        Add(bottom, status);
        var hint = Bar(Dock.Bottom);
        Add(hint, new TextBlock { Text = "Двойной щелчок по названию — переименовать. Действия затрагивают отмеченные виды, включая скрытые отбором." });
        grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "✓", Width = 42,
            CellTemplate = (DataTemplate)XamlReader.Parse("""
                <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                  <CheckBox HorizontalAlignment="Center" VerticalAlignment="Center" IsChecked="{Binding Marked,Mode=TwoWay,UpdateSourceTrigger=PropertyChanged}" Focusable="False"/>
                </DataTemplate>
                """)
        });
        void Column(string header, string property, int width)
        {
            bool edit = property == nameof(ViewManagerRow.Name);
            var textStyle = new Style(typeof(TextBlock), DataGridTextColumn.DefaultElementStyle);
            textStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            textStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(property)));
            grid.Columns.Add(new DataGridTextColumn
            {
                ElementStyle = textStyle, Header = header, IsReadOnly = !edit, SortMemberPath = property,
                Binding = new Binding(property) { Mode = edit ? BindingMode.TwoWay : BindingMode.OneWay },
                Width = width == 0 ? new DataGridLength(1, DataGridLengthUnitType.Star) : width,
                MinWidth = width == 0 ? 225 : 55
            });
        }
        Column("Название вида", "Name", 0);
        Column("Изменения", "State", 148);
        Column("Тип вида", "Kind", 155);
        Column("Уровень", "Level", 120);
        Column("Шаблон", "Template", 175);
        Column("Листы", "Sheets", 99);
        Column("Фильтры", "FilterNames", 235);
        Column("Ограничения", "Restriction", 155);
        grid.ItemsSource = list;
        body.Children.Add(grid);
        grid.AddHandler(CheckBox.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is CheckBox) Dispatcher.InvokeAsync(Count);
        }));
        grid.RowEditEnding += (_, _) => Dispatcher.InvokeAsync(() => { if (!list.IsEditingItem) { list.Refresh(); Count(); } });
        Loaded += (_, _) =>
        {
            if (rows.Find(r => r.Id == active) is { } current) { grid.SelectedItem = current; grid.ScrollIntoView(current); }
        };
        Closing += (_, e) =>
        {
            Commit();
            if (DialogResult != true && rows.Any(r => r.State.Length > 0)) e.Cancel = !Confirm("Закрыть без применения изменений?");
        };
        Count();
    }

    void Commit()
    {
        grid.CommitEdit(DataGridEditingUnit.Cell, true);
        grid.CommitEdit(DataGridEditingUnit.Row, true);
    }

    bool Confirm(string text) => MessageBox.Show(this, text, Title, MessageBoxButton.YesNo,
        MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    List<ViewManagerRow> Checked()
    {
        var result = rows.Where(r => r.Marked).ToList();
        if (result.Count == 0) throw new InvalidOperationException("Отметьте виды галочками.");
        return result;
    }

    void Mark(bool value)
    {
        foreach (var row in value ? list.Cast<ViewManagerRow>() : rows) row.Marked = value;
        list.Refresh();
        Count();
    }

    void Count()
    {
        int marked = rows.Count(r => r.Marked);
        int hidden = marked - list.Cast<ViewManagerRow>().Count(r => r.Marked);
        status.Text = $"Видов {list.Count} из {rows.Count}   •   Отмечено {marked} (скрыто {hidden})   •   Изменено {rows.Count(r => r.State.Length > 0)}";
    }

    void Save(long? open)
    {
        var changes = rows.Where(r => r.State.Length > 0).ToList();
        if (changes.Any(r => string.IsNullOrWhiteSpace(r.Name))) throw new InvalidOperationException("Введите непустое название вида.");
        int hidden = changes.Count(r => !list.Contains(r));
        bool removing = changes.Any(r => r.Changes.ContainsValue(false));
        if (changes.Count > 0 && (open.HasValue || hidden > 0 || removing))
        {
            string warning = removing ? "\nПри снятии фильтров их графические настройки на этих видах будут потеряны." : "";
            if (!Confirm($"Применить все изменения? Видов — {changes.Count}, из них скрыто отбором — {hidden}.{warning}")) return;
        }
        apply(changes);
        OpenId = open;
        DialogResult = true;
    }
}
