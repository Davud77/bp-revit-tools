using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using BotPlus.Shared;
using Microsoft.Win32;

namespace BotPlus.Hotkeys;

internal sealed class ShortcutWindow : Window
{
    readonly CommandChoice[] catalog;
    readonly List<ShortcutBinding> draft;
    readonly AssignmentRules rules;
    readonly Dictionary<string, CommandChoice> byId;
    readonly DataGrid table = new()
    {
        AutoGenerateColumns = false,
        IsReadOnly = true,
        SelectionMode = DataGridSelectionMode.Single,
        SelectionUnit = DataGridSelectionUnit.FullRow,
        HeadersVisibility = DataGridHeadersVisibility.Column,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
        RowHeight = double.NaN,
        MinRowHeight = 28,
        EnableRowVirtualization = true
    };
    readonly TextBox search = new() { MinHeight = 32, VerticalContentAlignment = VerticalAlignment.Center };
    readonly ComboBox filter = new() { MinHeight = 32, Width = 220 };
    readonly TextBox keys = new() { MinWidth = 140, MinHeight = 30, VerticalContentAlignment = VerticalAlignment.Center };
    readonly ComboBox assignments = new() { MinHeight = 30, MinWidth = 160 };
    readonly TextBlock count = new();
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    readonly Button assign = MakeButton("Назначить");
    readonly Button record = MakeButton("Записать");
    readonly Button remove = MakeButton("Удалить");
    readonly Button toggle = MakeButton("Отключить");
    string captured = "";

    internal ShortcutWindow(CommandChoice[] commands, ShortcutBinding[] saved, string? warning,
        IEnumerable<string> reservedKeys, Action<IEnumerable<ShortcutBinding>> save)
    {
        Title = "BotPlus RT — Горячие клавиши";
        Width = 1100; Height = 700; MinWidth = 870; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        BotPlusTheme.Apply(this);
        catalog = commands;
        draft = [.. saved];
        rules = new(commands, reservedKeys);
        byId = commands.ToDictionary(command => command.Id, StringComparer.Ordinal);
        status.Text = warning;
        status.SetResourceReference(ForegroundProperty, "BP.Muted");

        var root = new DockPanel();
        var surface = new Border { Padding = new Thickness(20), Child = root };
        surface.SetResourceReference(Border.BackgroundProperty, "BP.Bg");
        Content = surface;
        Dock(root, Header(), System.Windows.Controls.Dock.Top);
        Dock(root, Footer(save), System.Windows.Controls.Dock.Bottom);
        Dock(root, Editor(), System.Windows.Controls.Dock.Bottom);
        root.Children.Add(table);

        AutomationProperties.SetName(table, "Команды и сочетания клавиш");
        AddColumn("Команда", nameof(CommandRow.Title), 1.7);
        AddColumn("Русская раскладка", nameof(CommandRow.Russian), 1);
        AddColumn("Английская раскладка", nameof(CommandRow.English), 1.1);
        AddColumn("Путь в Revit", nameof(CommandRow.Paths), 1.6);
        table.SelectionChanged += (_, _) => RefreshEditor();
        assignments.SelectionChanged += (_, _) => RefreshButtons();
        search.TextChanged += (_, _) => RefreshTable();
        filter.SelectionChanged += (_, _) => RefreshTable();

        assign.Click += (_, _) => Assign();
        remove.Click += (_, _) =>
        {
            if (assignments.SelectedItem is not BindingOption option) return;
            draft.Remove(option.Binding);
            RefreshTable();
            SetStatus("Назначение удалено. Нажмите «Сохранить», чтобы применить изменения.");
        };
        toggle.Click += (_, _) =>
        {
            if (assignments.SelectedItem is not BindingOption option) return;
            var binding = option.Binding;
            if (!binding.Enabled && Shortcut.TryParse(binding.Keys, out var shortcut) &&
                rules.Check(binding.CommandId, shortcut) is { } issue)
            {
                SetStatus(issue, error: true);
                return;
            }
            draft[draft.IndexOf(binding)] = binding with { Enabled = !binding.Enabled };
            RefreshTable(binding.Keys);
        };

        record.Focusable = false;
        record.Click += (_, _) =>
        {
            if (keys.IsReadOnly) EndRecording();
            else
            {
                captured = "";
                keys.Clear();
                keys.IsReadOnly = true;
                keys.Focus();
                record.Content = "Готово";
                SetStatus("Нажмите сочетание или последовательно наберите клавиши. Enter завершает запись.");
            }
        };
        keys.LostKeyboardFocus += (_, _) => { if (keys.IsReadOnly) EndRecording(); };
        keys.PreviewKeyDown += RecordKey;
        RefreshTable();
        Loaded += (_, _) => search.Focus();
    }

    FrameworkElement Header()
    {
        var panel = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var title = new TextBlock { Text = "Горячие клавиши", FontSize = 23, FontWeight = FontWeights.SemiBold };
        Dock(panel, title, System.Windows.Controls.Dock.Top);
        var description = new TextBlock
        {
            Text = "Однозначные штатные последовательности Revit и назначения BotPlus доступны в обеих раскладках.",
            Margin = new Thickness(0, 5, 0, 12), TextWrapping = TextWrapping.Wrap
        };
        description.SetResourceReference(ForegroundProperty, "BP.Muted");
        Dock(panel, description, System.Windows.Controls.Dock.Top);
        var toolbar = new Grid();
        toolbar.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var searchField = Field("Поиск по командам, сочетаниям и путям", search);
        var filterField = Field("Фильтр", filter);
        filterField.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(filterField, 1);
        toolbar.Children.Add(searchField);
        toolbar.Children.Add(filterField);
        Dock(panel, toolbar, System.Windows.Controls.Dock.Top);
        count.Margin = new Thickness(0, 8, 0, 0);
        count.SetResourceReference(ForegroundProperty, "BP.Muted");
        panel.Children.Add(count);
        foreach (string name in new[] { "Все", "С сочетаниями", "Без сочетаний", "Назначения BotPlus", "Зарезервированные" }) filter.Items.Add(name);
        foreach (string section in catalog.SelectMany(command => Sections(command.Paths)).Distinct()
                     .Order(StringComparer.Create(new("ru-RU"), true)))
            filter.Items.Add(section);
        filter.SelectedIndex = 0;
        return panel;
    }

    FrameworkElement Editor()
    {
        var panel = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var entry = new StackPanel { Orientation = Orientation.Horizontal };
        var keyField = Field("Новое сочетание", keys);
        entry.Children.Add(keyField);
        foreach (var button in new[] { record, assign })
        {
            button.VerticalAlignment = VerticalAlignment.Bottom;
            button.Margin = new Thickness(8, 0, 0, 0);
            entry.Children.Add(button);
        }
        Dock(panel, entry, System.Windows.Controls.Dock.Left);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        actions.Children.Add(Field("Назначения BotPlus", assignments));
        foreach (var button in new[] { toggle, remove })
        {
            button.VerticalAlignment = VerticalAlignment.Bottom;
            button.Margin = new Thickness(8, 0, 0, 0);
            actions.Children.Add(button);
        }
        panel.Children.Add(actions);
        return panel;
    }

    FrameworkElement Footer(Action<IEnumerable<ShortcutBinding>> save)
    {
        var panel = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        status.Margin = new Thickness(0, 0, 0, 8);
        Dock(panel, status, System.Windows.Controls.Dock.Top);
        var transfer = new StackPanel { Orientation = Orientation.Horizontal };
        var import = MakeButton("Импорт…");
        var export = MakeButton("Экспорт…");
        import.Click += (_, _) => Import();
        export.Click += (_, _) => Export();
        transfer.Children.Add(import);
        export.Margin = new Thickness(8, 0, 0, 0);
        transfer.Children.Add(export);
        Dock(panel, transfer, System.Windows.Controls.Dock.Left);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var commit = MakeButton("Сохранить");
        var cancel = MakeButton("Отмена");
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(8, 0, 0, 0);
        commit.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(keys.Text) && !Assign()) return;
            try { save(draft); DialogResult = true; }
            catch (Exception error) { SetStatus("Не удалось сохранить настройки. " + error.Message, error: true); }
        };
        buttons.Children.Add(commit);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        return panel;
    }

    void AddColumn(string header, string property, double stars)
    {
        var cell = new Style(typeof(TextBlock));
        cell.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        cell.Setters.Add(new Setter(TextBlock.ToolTipProperty, new Binding(property)));
        cell.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
        cell.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(6, 3, 6, 3)));
        table.Columns.Add(new DataGridTextColumn
        {
            Header = header, Binding = new Binding(property), Width = new(stars, DataGridLengthUnitType.Star),
            ElementStyle = cell, SortMemberPath = property
        });
    }

    void RefreshTable(string? selectedBinding = null)
    {
        string? selectedId = (table.SelectedItem as CommandRow)?.Command.Id;
        var global = draft.ToLookup(binding => binding.CommandId, StringComparer.Ordinal);
        var rows = catalog.Concat(global.Where(group => !byId.ContainsKey(group.Key)).Select(group =>
            new CommandChoice(group.Key, $"Недоступная команда · {group.Key}", "", [], Reserved: true)))
            .Select(command => new CommandRow(command, global[command.Id]));
        var words = search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var visible = rows.Where(row => (filter.SelectedIndex switch
        {
            1 => row.HasKeys,
            2 => !row.HasKeys,
            3 => row.HasCustom,
            4 => row.Command.Reserved,
            > 4 => Sections(row.Command.Paths).Contains((string)filter.SelectedItem),
            _ => true
        }) && words.All(word => row.SearchText.Contains(word, StringComparison.CurrentCultureIgnoreCase))).ToArray();
        table.ItemsSource = visible;
        table.SelectedItem = visible.FirstOrDefault(row => row.Command.Id == selectedId) ?? visible.FirstOrDefault();
        if (selectedBinding != null)
            assignments.SelectedItem = assignments.Items.OfType<BindingOption>().FirstOrDefault(option => option.Binding.Keys == selectedBinding);
        count.Text = $"Команд в списке: {visible.Length} из {catalog.Length}";
        RefreshButtons();
    }

    void RefreshEditor()
    {
        string? id = (table.SelectedItem as CommandRow)?.Command.Id;
        assignments.ItemsSource = draft.Where(binding => binding.CommandId == id).Select(binding => new BindingOption(binding)).ToArray();
        assignments.SelectedIndex = assignments.Items.Count > 0 ? 0 : -1;
        RefreshButtons();
    }

    void RefreshButtons()
    {
        bool selected = table.SelectedItem is CommandRow { Command.Reserved: false };
        keys.IsEnabled = record.IsEnabled = assign.IsEnabled = selected;
        var option = assignments.SelectedItem as BindingOption;
        remove.IsEnabled = toggle.IsEnabled = option != null;
        toggle.Content = option?.Binding.Enabled == false ? "Включить" : "Отключить";
    }

    bool Assign()
    {
        if (table.SelectedItem is not CommandRow row)
        {
            SetStatus("Выберите команду в таблице.", error: true);
            return false;
        }
        if (!Shortcut.TryParse(keys.Text, out var shortcut))
        {
            SetStatus("Введите сочетание, например Ctrl+Shift+С, или последовательность из 2–5 клавиш.", error: true);
            return false;
        }
        string? issue = rules.Check(row.Command.Id, shortcut);
        if (issue != null) { SetStatus(issue, error: true); return false; }
        var binding = new ShortcutBinding(shortcut.ToString(), row.Command.Id, true);
        try { ShortcutStore.Validate([.. draft, binding]); }
        catch (InvalidDataException error) { SetStatus(error.Message, error: true); return false; }
        draft.Add(binding);
        keys.Clear();
        RefreshTable(binding.Keys);
        SetStatus($"Назначено {shortcut.RussianText} / {shortcut}. Сохраните изменения.");
        return true;
    }

    void RecordKey(object sender, KeyEventArgs e)
    {
        if (!keys.IsReadOnly || e.Key == Key.Tab) return;
        e.Handled = true;
        if (e.IsRepeat) return;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Escape or Key.Enter) { EndRecording(); return; }
        if (!KeyboardInput.TryRead((uint)KeyInterop.VirtualKeyFromKey(key), 0, out var stroke, out bool russian)) return;
        if (stroke.Modifiers != ShortcutModifiers.None || stroke.Keys.Length != 1)
        {
            keys.Text = russian ? stroke.RussianText : stroke.ToString();
            EndRecording();
            return;
        }
        captured += russian ? stroke.RussianText : stroke.Keys;
        keys.Text = captured;
        if (captured.Length == 5) EndRecording();
    }

    void EndRecording()
    {
        keys.IsReadOnly = false;
        record.Content = "Записать";
        SetStatus("");
    }

    void Import()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Импорт назначений", Filter = "Назначения (*.json;*.xml)|*.json;*.xml|Профиль BotPlus (*.json)|*.json|Revit KeyboardShortcuts (*.xml)|*.xml"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var (incoming, skipped) = Path.GetExtension(dialog.FileName).Equals(".xml", StringComparison.OrdinalIgnoreCase)
                ? ShortcutExchange.ReadRevitXml(dialog.FileName) : (ShortcutStore.Read(dialog.FileName), 0);
            int added = 0;
            foreach (var binding in incoming)
            {
                if (draft.Contains(binding)) continue;
                if (!Shortcut.TryParse(binding.Keys, out var shortcut) || rules.Check(binding.CommandId, shortcut) != null)
                {
                    skipped++;
                    continue;
                }
                try { ShortcutStore.Validate([.. draft, binding]); }
                catch (InvalidDataException) { skipped++; continue; }
                draft.Add(binding);
                added++;
            }
            RefreshTable();
            SetStatus($"Добавлено назначений: {added}. Пропущено недоступных или конфликтующих: {skipped}.");
        }
        catch (Exception error) { SetStatus("Не удалось импортировать файл. " + error.Message, error: true); }
    }

    void Export()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Экспорт назначений BotPlus", FileName = "BotPlus-Hotkeys", AddExtension = true,
            Filter = "Профиль BotPlus (*.json)|*.json|Сочетания для импорта в Revit (*.xml)|*.xml"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (Path.GetExtension(dialog.FileName).Equals(".xml", StringComparison.OrdinalIgnoreCase))
            {
                if (!draft.Any(binding => binding.Enabled))
                {
                    SetStatus("Для экспорта в XML нужно хотя бы одно включённое назначение.", error: true);
                    return;
                }
                ShortcutExchange.WriteRevitXml(dialog.FileName, draft, catalog);
            }
            else ShortcutStore.Save(dialog.FileName, draft);
            SetStatus("Назначения экспортированы.");
        }
        catch (Exception error) { SetStatus("Не удалось экспортировать назначения. " + error.Message, error: true); }
    }

    void SetStatus(string text, bool error = false)
    {
        status.Text = text;
        status.SetResourceReference(ForegroundProperty, error ? "BP.Error" : "BP.Muted");
    }

    static StackPanel Field(string title, Control control)
    {
        var field = new StackPanel();
        field.Children.Add(new Label { Content = title, Target = control, Padding = new Thickness(0, 0, 0, 4) });
        field.Children.Add(control);
        AutomationProperties.SetName(control, title);
        return field;
    }

    static void Dock(DockPanel panel, UIElement item, System.Windows.Controls.Dock side)
    {
        DockPanel.SetDock(item, side);
        panel.Children.Add(item);
    }

    static Button MakeButton(string title) => new() { Content = title, Padding = new Thickness(12, 4, 12, 4), MinHeight = 30 };

    static IEnumerable<string> Sections(string paths) =>
        paths.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(path => path.Split(['>', '›'], 2)[0].Trim()).Where(section => section.Length > 0);

    sealed class CommandRow
    {
        public CommandChoice Command { get; }
        public string Title => Command.Title;
        public string Paths => Command.Paths.Replace(">", " › ").Replace(";", "  |  ");
        public string Russian { get; }
        public string English { get; }
        public bool HasCustom { get; }
        public bool HasKeys => English.Length > 0;
        public string SearchText => $"{Title} {Paths} {Russian} {English} {Command.Id}";

        public CommandRow(CommandChoice command, IEnumerable<ShortcutBinding> bindings)
        {
            Command = command;
            var assigned = bindings.ToArray();
            HasCustom = assigned.Length > 0;
            Russian = Display(assigned, true);
            English = Display(assigned, false);
        }

        string Display(IEnumerable<ShortcutBinding> bindings, bool russian)
        {
            var enabled = bindings.Where(binding => binding.Enabled).Select(binding => binding.Keys).ToHashSet();
            var stock = Command.NativeKeys.Where(key => !Shortcut.TryParse(key, out var native) || !enabled.Contains(native.ToString()))
                .Select(key => russian ? Shortcut.NativeRussian(key) : key);
            var custom = bindings.Select(binding =>
                (russian && Shortcut.TryParse(binding.Keys, out var shortcut) ? shortcut.RussianText : binding.Keys) +
                (binding.Enabled ? " · BotPlus" : " · выкл."));
            return string.Join(Environment.NewLine, stock.Concat(custom));
        }
    }

    sealed class BindingOption(ShortcutBinding binding)
    {
        public ShortcutBinding Binding { get; } = binding;
        public override string ToString() => Shortcut.TryParse(Binding.Keys, out var shortcut)
            ? $"{shortcut.RussianText} / {shortcut}{(Binding.Enabled ? "" : " · выкл.")}" : Binding.Keys;
    }
}
