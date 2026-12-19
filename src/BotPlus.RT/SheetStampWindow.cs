using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using BotPlus.Shared;

namespace BotPlus.RT;

internal sealed class StampField(string label, string initial, bool shared = false, Action<string>? write = null)
{
    internal string Label => label;
    internal bool Shared => shared;
    internal bool Editable => write != null;
    readonly string original = initial;
    internal bool Changed => Editable && original != Value;
    public string Value { get; private set; } = initial;
    internal void Update(string text)
    {
        if (!Editable || text == Value) return;
        Value = text;
    }
    internal void Reset() => Update(original);
    internal void Apply() { if (Changed) write!(Value); }
}

internal sealed class StampData
{
    internal Dictionary<string,StampField> Fields { get; } = [];
    internal List<(string Number,string Date,string Description)> Revisions { get; } = [];
    internal StampField? this[string key] => Fields.GetValueOrDefault(key);
    internal bool AutoDates { get; set; }
    internal bool Filled(int i) => !string.IsNullOrWhiteSpace(this[$"role{i}"]?.Value) ||
        !string.IsNullOrWhiteSpace(this[$"person{i}"]?.Value);
    internal bool DateVisible(int i) => this[$"showDate{i}"]?.Value == "1";
    internal void UpdateDates()
    {
        if (!AutoDates) return;
        bool visible = false;
        for (int i = 1; i <= 6; i++)
        {
            if (this[$"role{i}"] == null && this[$"person{i}"] == null) continue;
            this[$"showDate{i}"]?.Update(Filled(i) ? "1" : "0");
            visible |= Filled(i) && DateVisible(i);
        }
        if (visible && this["date"] is { Editable: true } date && string.IsNullOrWhiteSpace(date.Value))
            date.Update(DateTime.Today.ToString("dd.MM.yy"));
    }
}

internal sealed class StampSheet(long id, string number, string name, string section, string collection,
    string block, Func<StampData> read)
{
    public long Id { get; } = id;
    public string Number { get; } = number;
    public string Name { get; } = name;
    public string Section { get; } = section;
    public string Collection { get; } = collection;
    public string Block { get; } = block;
    internal string[] Sets { get; init; } = [];
    internal bool HasBlock => Block.Length > 0;
    internal StampData? Loaded { get; private set; }
    internal StampData Load() => Loaded ??= read();
}

internal sealed class SheetStampWindow : Window
{
    readonly List<StampSheet> sheets;
    readonly DataGrid list = new()
    {
        AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, CanUserDeleteRows = false,
        HeadersVisibility = DataGridHeadersVisibility.Column, SelectionMode = DataGridSelectionMode.Single,
        RowHeight = 32, CanUserReorderColumns = false
    };
    readonly TextBlock heading = new() { FontSize = 17, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock detail = new() { Margin = new(0,5,0,0), TextTrimming = TextTrimming.CharacterEllipsis };
    readonly ContentControl preview = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    readonly TreeView tree = new() { Visibility = Visibility.Collapsed };
    readonly ComboBox grouping = new() { Margin = new(0,0,0,10), SelectedIndex = 0,
        ItemsSource = new[] { "Без группировки", "Комплекты печати", "Разделы проекта", "Коллекции", "Коллекция и раздел", "Основные надписи" } };
    readonly Button dates = new() { Content = "Отображать даты", Margin = new(0,0,8,0) };
    readonly Button total = new() { Content = "Отображать количество листов", Margin = new(0,0,8,0) };
    readonly TextBlock scopeLabel = new() { Margin = new(0,7,0,0), TextWrapping = TextWrapping.Wrap };
    readonly List<Action> sync = [];
    StampSheet[] scope = [];
    StampData[] targets = [];
    bool refreshing;
    sealed record Selection(string Title, StampSheet[] Members, StampSheet? Single);
    readonly TextBlock status = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly Button apply = new() { Content = "Применить изменения", Padding = new(15,6,15,6) };
    readonly Button reset = new() { Content = "Сбросить поле", Margin = new(10,0,0,0) };
    readonly Action<IReadOnlyList<StampField>> save;
    StampField[] selected = [];
    Brush Paint(string key) => (Brush)FindResource("BP." + key);
    internal StampField[] Changes => sheets.Where(s => s.Loaded != null).SelectMany(s => s.Loaded!.Fields.Values)
        .Where(f => f.Changed).Distinct().ToArray();

    internal SheetStampWindow(string project, List<StampSheet> items, long current, Action<IReadOnlyList<StampField>> commit)
    {
        sheets = items;
        save = commit;
        Title = $"BotPlus RT   •   Штамп   —   {project}";
        Width = Math.Min(1540, SystemParameters.WorkArea.Width);
        Height = Math.Min(820, SystemParameters.WorkArea.Height);
        MinWidth = 950; MinHeight = 540;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        BotPlusTheme.Apply(this);
        var root = new Grid { Margin = new(16) };
        Content = root;
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new(0.27, GridUnitType.Star), MinWidth = 258 });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new(16) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new(0.73, GridUnitType.Star) });
        var left = new DockPanel();
        var right = new DockPanel();
        root.Children.Add(left);
        Grid.SetColumn(right, 2);
        root.Children.Add(right);
        static void Docked(DockPanel parent, UIElement child, Dock side)
        {
            DockPanel.SetDock(child, side);
            parent.Children.Add(child);
        }

        var search = new TextBox { Margin = new(0,6,0,10), ToolTip = "Номер, название, раздел или коллекция" };
        var count = new TextBlock { Text = $"Листы   ·   {items.Count}", FontSize = 15, FontWeight = FontWeights.SemiBold };
        Docked(left, count, Dock.Top);
        var searchLine = new DockPanel();
        searchLine.Children.Add(new TextBlock { Text = "Поиск", VerticalAlignment = VerticalAlignment.Center, Margin = new(0,0,8,4) });
        searchLine.Children.Add(search);
        Docked(left, searchLine, Dock.Top);
        grouping.SelectedIndex = 0;
        Docked(left, grouping, Dock.Top);
        foreach (var (label, path, width) in new[] { ("№", "Number", 46), ("Раздел", "Section", 71), ("Название листа", "Name", 0) })
            list.Columns.Add(new DataGridTextColumn
            {
                Header = label, Binding = new Binding(path) { Mode = BindingMode.OneWay },
                Width = width == 0 ? 150 : width
            });
        list.SizeChanged += (_, _) => list.Columns[2].Width = Math.Max(110, list.ActualWidth - 139);
        var cellText = new Style(typeof(TextBlock));
        cellText.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        cellText.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
        cellText.Setters.Add(new Setter(MarginProperty, new Thickness(4,0,2,0)));
        cellText.Setters.Add(new Setter(ToolTipProperty, new Binding("Text") { RelativeSource = RelativeSource.Self }));
        foreach (var column in list.Columns.Cast<DataGridTextColumn>()) column.ElementStyle = cellText;
        var navigator = new Grid();
        navigator.Children.Add(list);
        tree.Background = Paint("Input");
        tree.Foreground = Paint("Text");
        tree.BorderBrush = Paint("Border");
        navigator.Children.Add(tree);
        left.Children.Add(navigator);
        list.ItemsSource = sheets;
        void Filter()
        {
            var previous = list.SelectedItem;
            string term = search.Text.Trim();
            bool Matches(StampSheet r) => $"{r.Number} {r.Section} {r.Name} {r.Collection} {r.Block}".Contains(term, StringComparison.OrdinalIgnoreCase);
            bool flat = grouping.SelectedIndex <= 0;
            list.Visibility = flat ? Visibility.Visible : Visibility.Collapsed;
            tree.Visibility = flat ? Visibility.Collapsed : Visibility.Visible;
            if (flat)
            {
                list.Items.Filter = obj => obj is StampSheet r && Matches(r);
                count.Text = $"Листы   ·   {list.Items.Count} из {sheets.Count}";
                list.SelectedItem = previous != null && list.Items.Contains(previous) ? previous : list.Items.Cast<StampSheet>().FirstOrDefault();
            }
            else
            {
                tree.Items.Clear();
                TreeViewItem? first = null;
                var shown = new HashSet<long>();
                foreach (var group in Groups())
                {
                    var visible = group.Members.Where(r => Matches(r) || group.Title.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (visible.Count == 0) continue;
                    var node = new TreeViewItem { Header = $"{group.Title}   ({group.Members.Length})",
                        Tag = group, FontWeight = FontWeights.SemiBold, IsExpanded = term.Length > 0 || first == null,
                        Foreground = Paint("Text"), Padding = new(4,5,4,5), ToolTip = "Редактировать всю группу, включая скрытые поиском листы" };
                    tree.Items.Add(node);
                    foreach (var sheet in visible)
                    {
                        shown.Add(sheet.Id);
                        var child = new TreeViewItem { Header = $"{sheet.Number}   ·   {sheet.Name}",
                            Foreground = Paint("Text"), Tag = group with { Single = sheet }, FontWeight = FontWeights.Normal,
                            Padding = new(4,5,4,5), ToolTip = $"{sheet.Collection} / {sheet.Section} / {sheet.Name}" };
                        node.Items.Add(child);
                        first ??= child;
                    }
                }
                count.Text = $"Листы   ·   {shown.Count} из {sheets.Count}";
                if (first != null) first.IsSelected = true;
            }
            Display();
        }
        grouping.SelectionChanged += (_, _) => Filter();
        search.TextChanged += (_, _) => Filter();
        tree.SelectedItemChanged += (_, _) => Display();
        Docked(right, heading, Dock.Top);
        detail.Foreground = Paint("Muted");
        Docked(right, detail, Dock.Top);
        var footer = new DockPanel { Margin = new(0,14,0,0) };
        Docked(right, footer, Dock.Bottom);
        Docked(footer, apply, Dock.Right);
        footer.Children.Add(status);
        var panel = new WrapPanel { Margin = new(0,12,0,0) };
        Docked(right, panel, Dock.Top);
        panel.Children.Add(dates);
        panel.Children.Add(total);
        panel.Children.Add(reset);
        scopeLabel.Foreground = Paint("Muted");
        Docked(right, scopeLabel, Dock.Top);
        preview.Margin = new(0,12,0,12);
        right.Children.Add(preview);
        list.SelectionChanged += (_, _) => Display();
        reset.Click += (_, _) =>
        {
            foreach (var field in selected) field.Reset();
            foreach (var data in targets) data.UpdateDates();
            RefreshCells();
        };
        dates.Click += (_, _) =>
        {
            foreach (var data in targets)
            {
                data.AutoDates = true;
                data.UpdateDates();
            }
            RefreshCells();
            int visible = targets.Sum(d => Enumerable.Range(1,6).Count(i => d.Filled(i) && d.DateVisible(i)));
            int filled = targets.Sum(d => Enumerable.Range(1,6).Count(d.Filled));
            status.Text = $"Даты включены в {visible} из {filled} заполненных строк. При вводе фамилии или должности дата появится автоматически.";
        };
        total.Click += (_, _) =>
        {
            try
            {
                var data = scope.Where(s => s.HasBlock).Select(s => s.Load()).ToArray();
                int changed = 0;
                foreach (var item in data)
                {
                    if (item["total"] is not { Editable: true } value ||
                        item["showTotal"] is { Editable: false, Value: not "1" }) continue;
                    item["showTotal"]?.Update("1");
                    value.Update(scope.Length.ToString());
                    changed++;
                }
                RefreshCells();
                status.Text = $"Листов в группе — {scope.Length}. Заполнено — {changed}. Пропущено — {scope.Length - changed}.";
            }
            catch (Exception ex) { MessageBox.Show(this, ex.GetBaseException().Message, Title); }
        };
        apply.Click += (_, _) =>
        {
            var changes = Changes;
            var shared = changes.Where(f => f.Shared).Select(f => f.Label).ToArray();
            if (shared.Length > 0 && MessageBox.Show(this,
                $"Общие поля изменятся во всём проекте.\n\n{string.Join("\n", shared)}\n\nПрименить все изменения?",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            try { save(changes); DialogResult = true; }
            catch (Exception ex) { MessageBox.Show(this, ex.GetBaseException().Message, Title); }
        };
        Closing += (_, e) =>
        {
            if (DialogResult != true && Changes.Length > 0)
                e.Cancel = MessageBox.Show(this, "Закрыть без сохранения изменений штампа?", Title,
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes;
        };
        list.SelectedItem = items.FirstOrDefault(r => r.Id == current) ?? items.FirstOrDefault(r => r.HasBlock) ?? items.FirstOrDefault();
        if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
        else Display();
    }

    IEnumerable<Selection> Groups()
    {
        IEnumerable<string> Keys(StampSheet s) => grouping.SelectedIndex switch
        {
            1 => s.Sets.Length > 0 ? s.Sets : ["Без комплекта"],
            2 => [s.Section],
            3 => [s.Collection],
            4 => [$"{s.Collection} / {s.Section}"],
            _ => [s.Block]
        };
        return sheets.SelectMany(sheet => Keys(sheet).Select(key => (key, sheet)))
            .GroupBy(pair => pair.key).OrderBy(g => g.Key, Comparer<string>.Create(SheetList.Compare))
            .Select(g => new Selection(string.IsNullOrWhiteSpace(g.Key) ? "Без значения" : g.Key,
                g.Select(p => p.sheet).ToArray(), null));
    }

    void RefreshStatus()
    {
        int count = Changes.Length;
        apply.IsEnabled = count > 0;
        reset.IsEnabled = selected.Any(f => f.Changed);
        status.Text = count == 0 ? "Введите текст в ячейку штампа" : $"Изменено полей   ·   {count}";
        status.TextWrapping = TextWrapping.Wrap;
    }

    void RefreshCells()
    {
        refreshing = true;
        try { foreach (var update in sync) update(); }
        finally { refreshing = false; }
        RefreshStatus();
    }

    void Display()
    {
        sync.Clear();
        selected = [];
        targets = [];
        var selection = grouping.SelectedIndex <= 0
            ? list.SelectedItem is StampSheet single ? new Selection("Все листы", sheets.ToArray(), single) : null
            : (tree.SelectedItem as TreeViewItem)?.Tag as Selection;
        var sheet = selection?.Single;
        scope = selection?.Members ?? [];
        scopeLabel.Text = selection == null ? "" : $"Количество листов • {selection.Title} ({scope.Length})   —   для всей группы, независимо от поиска";
        StampSheet[] chosen = sheet == null ? scope : [sheet];
        heading.Text = selection == null ? "Нет подходящих листов" : sheet != null ?
            $"{sheet.Number}   ·   {sheet.Name}" : $"{selection.Title}   ·   Групповая правка   ·   {scope.Length} листов";
        heading.ToolTip = heading.Text;
        detail.Text = selection == null ? "" : sheet != null ?
            string.Join("    /    ", new[] { sheet.Collection, sheet.Section, sheet.Block }.Where(s => s.Length > 0)) :
            $"Изменятся только введённые поля. «Разные» — значения на листах различаются. Без штампа — {chosen.Count(s => !s.HasBlock)}.";
        detail.ToolTip = detail.Text;
        dates.IsEnabled = total.IsEnabled = false;
        dates.ToolTip = "Включить дату утверждения в строках с должностью или фамилией. Если дата пустая, поставить сегодняшнюю.";
        total.ToolTip = $"Записать число {scope.Length} на все листы группы «{selection?.Title}», включая скрытые поиском.";
        RefreshStatus();
        try
        {
            targets = chosen.Where(s => s.HasBlock).Select(s => s.Load()).ToArray();
            if (targets.Length == 0)
            {
                preview.Content = new TextBlock { Text = selection == null ? "Измените запрос поиска" : "Нет основной надписи",
                    VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
                return;
            }
            dates.IsEnabled = targets.Any(d => Enumerable.Range(1,6).Any(i => d[$"showDate{i}"]?.Editable == true));
            total.IsEnabled = scope.Any(s => s.HasBlock);
            preview.Content = Draw(targets[0]);
            RefreshCells();
        }
        catch (Exception ex) { preview.Content = new TextBlock { Text = ex.Message, TextWrapping = TextWrapping.Wrap }; }
    }

    void Inline(Border box, DockPanel contents, string key, double height, double width)
    {
        bool date = key.StartsWith("date", StringComparison.Ordinal);
        int line = date ? int.Parse(key[4..]) : 0;
        var fields = targets.Select(d => d[date ? "date" : key]).OfType<StampField>().Distinct().ToArray();
        if (fields.Length == 0) return;
        bool editable = fields.All(f => f.Editable) && fields.Select(f => f.Shared).Distinct().Count() == 1;
        StampField[] ActiveFields() => date ? targets.Where(d => d.DateVisible(line)).Select(d => d["date"])
            .OfType<StampField>().Distinct().ToArray() : fields;
        string tip = fields[0].Label + (fields[0].Shared ? " · Весь проект" : "") + (editable ? "" : " · Только чтение");
        box.ToolTip = tip;
        var overlay = new Grid();
        contents.Children.Add(overlay);
        string hint = key.StartsWith("role") ? $"Должность {key[4..]}" :
            key.StartsWith("person") ? $"Фамилия {key[6..]}" : "";
        var placeholder = new TextBlock { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center, FontStyle = FontStyles.Italic, Foreground = Paint("Muted"), FontSize = 12 };
        var input = new TextBox
        {
            Tag = key, ToolTip = tip, IsReadOnly = !editable, IsTabStop = editable, MinHeight = 0,
            Padding = new(1,0,1,0), BorderThickness = new(0), Background = Brushes.Transparent, BorderBrush = Brushes.Transparent,
            TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            FontSize = height >= 55 && width >= 100 ? 17 : date ? 11 : 13,
            TextWrapping = height >= 55 ? TextWrapping.Wrap : TextWrapping.NoWrap,
            AcceptsReturn = fields[0].Label is "Название листа пользователя" or "Наименование объекта"
        };
        overlay.Children.Add(input);
        overlay.Children.Add(placeholder);
        input.GotKeyboardFocus += (_, _) =>
        {
            selected = ActiveFields();
            box.BorderBrush = Paint("Accent");
            box.BorderThickness = new(2);
            if (placeholder.Text == "Разные") placeholder.Visibility = Visibility.Collapsed;
            input.SelectAll();
            RefreshStatus();
            status.Text = tip;
        };
        input.LostKeyboardFocus += (_, _) =>
        {
            box.BorderBrush = Paint("Border");
            box.BorderThickness = new(0.65);
            RefreshCells();
        };
        box.MouseLeftButtonDown += (_, _) => { if (input.IsVisible) input.Focus(); };
        void WriteText()
        {
            foreach (var field in ActiveFields()) field.Update(input.Text);
            if (key.StartsWith("role") || key.StartsWith("person"))
                foreach (var d in targets) d.UpdateDates();
            RefreshCells();
        }
        input.TextChanged += (_, _) => { if (!refreshing && editable) WriteText(); };
        input.PreviewKeyDown += (_, e) =>
        {
            if (editable && e.Key == Key.Delete && input.Text.Length == 0)
            {
                WriteText();
                e.Handled = true;
            }
        };
        sync.Add(() =>
        {
            var values = targets.Select(d =>
            {
                if (date && !d.DateVisible(line) || key == "total" && d["showTotal"]?.Value == "0") return null;
                return d[date ? "date" : key]?.Value;
            }).Distinct().ToArray();
            bool visible = values.Any(v => v != null);
            input.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
            box.Background = Paint(!visible || !editable ? "Bg" : fields.Any(f => f.Changed) ? "Done" : "Panel");
            string text = values.Length == 1 ? values[0] ?? "" : "";
            if (input.Text != text && !input.IsKeyboardFocusWithin) input.Text = text;
            bool mixed = values.Length > 1;
            placeholder.Text = mixed ? "Разные" : hint;
            placeholder.Visibility = visible && (mixed ? !input.IsKeyboardFocusWithin :
                hint.Length > 0 && string.IsNullOrWhiteSpace(input.Text)) ? Visibility.Visible : Visibility.Collapsed;
        });
    }

    Viewbox Draw(StampData data)
    {
        var canvas = new Canvas { Width = 1004, Height = 354 };
        Border Box(double x, double y, double w, double h, string label = "", string? field = null,
            string? hint = null)
        {
            var box = new Border { Width = w, Height = h, Background = Paint("Bg"),
                BorderThickness = new(0.65), BorderBrush = Paint("Border") };
            Canvas.SetLeft(box, x); Canvas.SetTop(box, y);
            canvas.Children.Add(box);
            var contents = new DockPanel();
            box.Child = contents;
            if (hint != null)
            {
                var title = new TextBlock { Text = hint, FontSize = 12, Margin = new(5,2,2,0), Foreground = Paint("Muted") };
                DockPanel.SetDock(title, Dock.Top);
                contents.Children.Add(title);
            }
            if (field != null)
            {
                Inline(box, contents, field, h, w);
                return box;
            }
            var value = new TextBlock { Text = label, FontSize = h >= 50 && w >= 100 ? 17 : 13,
                VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center,
                Margin = new(2,0,2,0), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = h >= 58 ? TextWrapping.Wrap : TextWrapping.NoWrap };
            contents.Children.Add(value);

            return box;
        }
        var legend = new TextBlock { Text = "Угловая основная надпись   ·   Схема формы 3", FontSize = 17, Foreground = Paint("Muted") };
        Canvas.SetLeft(legend, 0); Canvas.SetTop(legend, 0);
        canvas.Children.Add(legend);
        string[] labels = ["Изм.", "Кол.", "Лист", "№ док.", "Подп.", "Дата"];
        int[] widths = [49,46,48,68,66,73];
        for (int row = 0; row < 5; row++)
        {
            int x = 0;
            for (int col = 0; col < widths.Length; col++)
            {
                string text = row == 4 ? labels[col] : "";
                int rev = data.Revisions.Count - 4 + row;
                if (targets.Length == 1 && row < 4 && rev >= 0)
                    text = col switch { 0 => data.Revisions[rev].Number, 5 => data.Revisions[rev].Date, _ => "" };
                var cell = Box(x, 46 + row * 28, widths[col], 28, text);
                if (targets.Length == 1 && row < 4 && rev >= 0) cell.ToolTip = data.Revisions[rev].Description;
                x += widths[col];
            }
        }
        for (int n = 1; n <= 6; n++)
        {
            int y = 186 + (n - 1) * 28;
            Box(0,y,105,28,field:$"role{n}");
            Box(105,y,106,28,field:$"person{n}");
            Box(211,y,66,28);
            Box(277,y,73,28,field:$"date{n}");
        }
        Box(350,46,385,56,field:"number",hint:"Номер проекта");
        Box(735,46,269,56,field:"section",hint:"Раздел проекта");
        Box(350,102,654,84,field:"project",hint:"Наименование проекта");
        if (targets.Any(d => d["object"] != null))
        {
            Box(350,186,378,42,field:"building",hint:"Наименование здания");
            Box(350,228,378,42,field:"object",hint:"Наименование объекта");
        }
        else Box(350,186,378,84,field:"building",hint:"Наименование здания");
        Box(350,270,378,84,field:"name",hint:"Название листа");
        Box(728,186,92,84,field:"stage",hint:"Стадия");
        Box(820,186,92,84,field:"sheet",hint:"Лист");
        Box(912,186,92,84,field:"total",hint:"Листов");
        Box(728,270,276,84,field:"company",hint:data["company"]?.Label ?? "Компания");
        var outline = new Border { Width = 1004, Height = 308, BorderBrush = Paint("Text"),
            BorderThickness = new(1.6), IsHitTestVisible = false };
        Canvas.SetLeft(outline,0); Canvas.SetTop(outline,46);
        canvas.Children.Add(outline);
        return new Viewbox { Child = canvas, Stretch = Stretch.Uniform };
    }
}
