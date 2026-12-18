using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Autodesk.Revit.DB;
using BotPlus.Shared;
using Grid = System.Windows.Controls.Grid;

namespace BotPlus.RT;

internal sealed class CopyWindow(IntPtr owner, string title, IReadOnlyList<CopySource> sources,
    IReadOnlyList<CopySource> destinations, Document active, bool fromLink)
{
    sealed record CategoryRow(ElementId Id, string Label, IReadOnlyList<ElementId> Elements);

    List<CategoryRow> categories = [];
    HashSet<ElementId> checkedCategories = [];
    ElementId[] picked = [];
    public CopySource? Source { get; private set; }
    public CopySource? Destination { get; private set; } = destinations.FirstOrDefault(item => item.Document.Equals(active));
    public bool PickRequested { get; private set; }
    bool? monitorOverride;
    public bool Monitor { get => monitorOverride ?? fromLink; private set => monitorOverride = value; }

    public void SetPicked(ElementId[] ids) => picked = ids;

    public ElementId[] SelectedIds() => picked.Length != 0 ? picked :
        categories.Where(row => checkedCategories.Contains(row.Id)).SelectMany(row => row.Elements).ToArray();

    public bool Show()
    {
        PickRequested = false;
        var window = new Window
        {
            Title = title, Width = 790, Height = 550, MinWidth = 605, MinHeight = 390,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
        new WindowInteropHelper(window) { Owner = owner };
        BotPlusTheme.Apply(window);

        var body = new DockPanel { Margin = new Thickness(16) };
        window.Content = body;
        var documents = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        documents.ColumnDefinitions.Add(new ColumnDefinition());
        documents.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        documents.ColumnDefinitions.Add(new ColumnDefinition());
        DockPanel.SetDock(documents, Dock.Top);
        body.Children.Add(documents);

        ComboBox DocumentBox(string label, int column, IReadOnlyList<CopySource> items)
        {
            var group = new StackPanel();
            Grid.SetColumn(group, column);
            documents.Children.Add(group);
            group.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4) });
            var box = new ComboBox { ItemsSource = items.Select(source => source.Label).ToArray() };
            box.SelectionChanged += (_,_) => box.ToolTip = items.ElementAtOrDefault(box.SelectedIndex)?.Details;
            ToolTipService.SetShowOnDisabled(box, true);
            group.Children.Add(box);
            return box;
        }

        var sourceBox = DocumentBox(fromLink ? "Связь RVT" : "Исходный проект", 0, sources);
        var destinationBox = DocumentBox("Проект назначения", 2, destinations);
        sourceBox.SelectedIndex = Source == null ? (fromLink ? 0 : -1) : sources.ToList().IndexOf(Source);
        destinationBox.SelectedIndex = Destination == null ? -1 : destinations.ToList().IndexOf(Destination);
        destinationBox.IsEnabled = !fromLink;

        var instructions = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(instructions, Dock.Top);
        body.Children.Add(instructions);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);
        body.Children.Add(actions);
        Button AddButton(string label)
        {
            var button = new Button { Content = label, Margin = new Thickness(6, 0, 0, 0) };
            actions.Children.Add(button);
            return button;
        }

        var pick = AddButton("Выбрать в модели");
        var clear = AddButton("Сбросить выбор в модели");
        var cancel = AddButton("Отмена");
        cancel.IsCancel = true;
        var copy = AddButton("Копировать");
        copy.IsDefault = true;

        var monitor = new CheckBox { Content = "Мониторинг", IsChecked = Monitor, Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(monitor, Dock.Bottom);
        if (fromLink) body.Children.Add(monitor);
        var categoryList = new ListBox { SelectionMode = SelectionMode.Multiple, DisplayMemberPath = nameof(CategoryRow.Label) };
        body.Children.Add(categoryList);

        void Refresh()
        {
            var same = Source != null && Destination != null && Source.Document.Equals(Destination.Document);
            categoryList.Visibility = Monitor ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
            categoryList.IsEnabled = picked.Length == 0;
            if (window.Tag is not bool previous || previous != Monitor)
            {
                window.Tag = Monitor;
                window.MinHeight = Monitor ? 260 : 390;
                window.Height = Monitor ? 280 : 550;
            }
            pick.Visibility = clear.Visibility = fromLink && !Monitor ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            pick.IsEnabled = Source != null && !Monitor;
            clear.IsEnabled = picked.Length != 0 && !Monitor;
            copy.IsEnabled = Source != null && Destination != null && !same && (Monitor || picked.Length > 0 || checkedCategories.Count > 0);
            copy.Content = Monitor ? "Открыть Копирование/Мониторинг" : "Копировать";
            instructions.Text = Monitor
                ? "В режиме Revit выберите указанную связь, если Revit попросит, затем нажмите «Копировать» и укажите элементы. Помещения доступны при обычном копировании."
                : same ? "Выберите разные проекты."
                : picked.Length > 0 ? $"В модели выбрано элементов: {picked.Length}."
                : "Отметьте категории. Revit может перенести зависимости, например уровни и типы. При совпадении имён используются типы проекта назначения.";
        }

        void LoadCategories()
        {
            if (Monitor) { categories = []; categoryList.ItemsSource = null; return; }
            categories = Source == null ? [] : ElementCopy.Collect(Source.Document).GroupBy(element => element.Category.Id)
                .Select(group => new CategoryRow(group.Key, $"{group.First().Category.Name} ({group.Count()})",
                    group.Select(element => element.Id).ToArray())).OrderBy(row => row.Label).ToList();
            categoryList.ItemsSource = categories;
            foreach (var row in categories.Where(row => checkedCategories.Contains(row.Id)))
                categoryList.SelectedItems.Add(row);
        }

        Source = sources.ElementAtOrDefault(sourceBox.SelectedIndex);
        LoadCategories();
        sourceBox.SelectionChanged += (_, _) =>
        {
            Source = sources.ElementAtOrDefault(sourceBox.SelectedIndex);
            checkedCategories.Clear();
            picked = [];
            LoadCategories();
            Refresh();
        };
        destinationBox.SelectionChanged += (_, _) => { Destination = destinations.ElementAtOrDefault(destinationBox.SelectedIndex); Refresh(); };
        categoryList.SelectionChanged += (_, _) =>
        {
            checkedCategories = categoryList.SelectedItems.Cast<CategoryRow>().Select(row => row.Id).ToHashSet();
            Refresh();
        };
        monitor.Checked += (_, _) => { Monitor = true; Refresh(); };
        monitor.Unchecked += (_, _) => { Monitor = false; if (categoryList.ItemsSource == null) LoadCategories(); Refresh(); };
        pick.Click += (_, _) => { PickRequested = true; window.DialogResult = true; };
        clear.Click += (_, _) => { picked = []; Refresh(); };
        copy.Click += (_, _) => window.DialogResult = true;
        Refresh();
        return window.ShowDialog() == true;
    }
}
