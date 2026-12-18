using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using BotPlus.Shared;

namespace BotPlus.RT;

internal sealed class ParameterSumWindow : Window
{
    readonly string path;
    SumPreferences prefs;
    ParameterTotal[] totals = [];
    readonly TextBlock digits = Label("");
    readonly TextBlock status = Label("");
    readonly TextBox factor = new() { Width = 84, VerticalContentAlignment = VerticalAlignment.Center };
    readonly DataGrid table = new()
    {
        AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column,
        RowHeight = 31, ColumnHeaderHeight = 36, SelectionUnit = DataGridSelectionUnit.Cell,
        ClipboardCopyMode = DataGridClipboardCopyMode.ExcludeHeader, CanUserReorderColumns = false
    };
    int elements, skipped;

    internal ParameterSumWindow(string path, Func<bool> refresh)
    {
        this.path = path;
        prefs = SumPreferences.Load(path);
        Title = "Сумма параметров";
        Width = 700; Height = Math.Min(760, SystemParameters.WorkArea.Height * .9);
        MinWidth = 580; MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        WindowStyle = WindowStyle.None;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0, ResizeBorderThickness = new Thickness(5), GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8), UseAeroCaptionButtons = false
        });
        BotPlusTheme.Apply(this, true);
        FontSize = 14;
        var root = new DockPanel { Margin = new Thickness(10) };
        Content = new Border { Background = Background, BorderBrush = BrushOf("Border"), BorderThickness = new Thickness(1), Child = root };
        var header = new DockPanel { Background = Brushes.Transparent, Margin = new Thickness(0,0,0,11) };
        var close = Btn("×", Close);
        close.FontSize = 19;
        close.ToolTip = "Закрыть";
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        var title = Label("Σ   СУММА ПАРАМЕТРОВ");
        title.FontSize = 18;
        title.MouseLeftButtonDown += (_,e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        header.Children.Add(title);
        TopRow(root, header);

        var actions = Line();
        actions.Children.Add(Btn("Получить", () =>
        {
            status.Text = refresh() ? "Получение параметров…" : "Revit занят. Повторите запрос.";
        }));
        actions.Children.Add(Label("  Округлять результат до  "));
        actions.Children.Add(digits);
        actions.Children.Add(Btn("+", () => Round(1)));
        actions.Children.Add(Btn("−", () => Round(-1)));
        actions.Children.Add(Label(" знаков"));
        TopRow(root, actions);

        var second = new DockPanel { Margin = new Thickness(0,0,0,10) };
        var settings = Btn("Настройки…", Configure);
        DockPanel.SetDock(settings, Dock.Right);
        second.Children.Add(settings);
        var values = Line();
        values.Margin = new Thickness();
        values.Children.Add(Label("Коэффициент  "));
        factor.Text = prefs.Factor.ToString(System.Globalization.CultureInfo.GetCultureInfo("ru-RU"));
        factor.TextChanged += (_,_) =>
        {
            if (!SumPreferences.Parse(factor.Text, out var value))
            {
                table.ItemsSource = null;
                status.Text = "Введите числовой коэффициент.";
                return;
            }
            prefs = prefs with { Factor = value };
            Render();
        };
        factor.LostKeyboardFocus += (_,_) => Save();
        values.Children.Add(factor);
        var presets = new Button { Content = "▾", Height = 31 };
        presets.ToolTip = "Выбрать коэффициент";
        presets.Padding = new Thickness(7,0,7,0);
        presets.Click += (_,_) =>
        {
            var popup = new ContextMenu { PlacementTarget = factor, Placement = PlacementMode.Bottom, MinWidth = 110 };
            foreach (string option in new[] { "1", "1,05", "1,1", "1,15", "1,2", "1,25", "1,5", "2" })
            {
                var item = new MenuItem { Header = option };
                item.Click += (_,_) => { factor.Text = option; Save(); };
                popup.Items.Add(item);
            }
            popup.IsOpen = true;
        };
        values.Children.Add(presets);
        second.Children.Add(values);
        TopRow(root, second);
        status.Margin = new Thickness(1,7,0,0);
        status.Foreground = BrushOf("Muted");
        status.TextWrapping = TextWrapping.Wrap;
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(status);
        root.Children.Add(table);
        table.RowBackground = BrushOf("Panel");
        table.AlternatingRowBackground = BrushOf("Button");
        Column("Имя параметра", nameof(SumRow.Name), 2.4);
        Column("Значение", nameof(SumRow.Value), 1.25);
        Column("Ед. изм.", nameof(SumRow.Unit), .72);
        Column("С коэффициентом", nameof(SumRow.Adjusted), 1.5);
        table.MouseDoubleClick += (_,_) =>
        {
            if (table.CurrentCell is { Item: SumRow row, Column: DataGridTextColumn col } && col.Binding is Binding binding)
            {
                var value = binding.Path.Path switch
                {
                    nameof(SumRow.Value) => row.Value, nameof(SumRow.Unit) => row.Unit,
                    nameof(SumRow.Adjusted) => row.Adjusted, _ => row.Name
                };
                Copy(value);
            }
        };
        Closing += (_,_) => Save();
        Render();
    }

    Brush BrushOf(string name) => (Brush)Resources["BP." + name];
    static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3,0,3,0) };
    static StackPanel Line() => new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0,0,0,9) };
    static Button Btn(string text, Action click)
    {
        var b = new Button { Content = text, Height = 31, Margin = new Thickness(1,0,1,0) };
        b.Click += (_,_) => click();
        return b;
    }
    static void TopRow(DockPanel root, UIElement item)
    {
        DockPanel.SetDock(item, Dock.Top);
        root.Children.Add(item);
    }

    void Copy(string value)
    {
        if (string.IsNullOrEmpty(value)) return;
        try { Clipboard.SetText(value); status.Text = "Скопировано в буфер обмена"; }
        catch (System.Runtime.InteropServices.COMException) { status.Text = "Буфер обмена занят."; }
    }

    sealed class CopyColumn(Action<string> copy) : DataGridTextColumn
    {
        protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
        {
            var text = (TextBlock)base.GenerateElement(cell, dataItem);
            var panel = new DockPanel { Background = Brushes.Transparent };
            var button = new Button
            {
                Content = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M5,4 H15 V17 H5 Z M2,13 H1 V1 H11 V2"),
                    Stroke = Brushes.DeepSkyBlue, StrokeThickness = 1.4
                },
                Width = 26, Padding = new Thickness(0), ToolTip = "Копировать значение",
                Focusable = false, Visibility = Visibility.Collapsed
            };
            DockPanel.SetDock(button, Dock.Right);
            panel.Children.Add(button);
            panel.Children.Add(text);
            panel.MouseEnter += (_,_) => button.Visibility = string.IsNullOrEmpty(text.Text) ? Visibility.Collapsed : Visibility.Visible;
            panel.MouseLeave += (_,_) => button.Visibility = Visibility.Collapsed;
            button.Click += (_,_) => copy(text.Text);
            return panel;
        }
    }

    void Column(string title, string property, double width)
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
        style.Setters.Add(new Setter(MarginProperty, new Thickness(7,0,5,0)));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(ToolTipProperty, new Binding(property)));
        DataGridTextColumn col = property is nameof(SumRow.Value) or nameof(SumRow.Adjusted)
            ? new CopyColumn(Copy) : new DataGridTextColumn();
        col.Header = title;
        col.Binding = new Binding(property);
        col.Width = new DataGridLength(width, DataGridLengthUnitType.Star);
        col.ElementStyle = style;
        table.Columns.Add(col);
    }

    internal void ShowTotals(ParameterTotal[] data, int selected, int missing)
    {
        totals = data;
        elements = selected;
        skipped = missing;
        Render();
    }

    internal void Error(string error)
    {
        ShowTotals([],0,0);
        status.Text = error;
    }

    void Round(int delta)
    {
        prefs = prefs with { Digits = Math.Clamp(prefs.Digits + delta, 0, 9) };
        Render();
        Save();
    }

    void Render()
    {
        digits.Text = prefs.Digits.ToString();
        if (!SumPreferences.Parse(factor.Text, out _))
        {
            table.ItemsSource = null;
            status.Text = "Введите числовой коэффициент.";
            return;
        }
        var rows = totals.Where(t => prefs.Selected == null || prefs.Selected.Contains(t.Key)).Select(t => t.Row(prefs)).ToArray();
        table.ItemsSource = rows;
        status.Text = elements == 0 ? "Выделите элементы в Revit и нажмите «Получить»." :
            rows.Length == 0 ? "Нет выбранных параметров. Откройте «Настройки»." :
            $"Элементов {elements}   ·   Параметров {rows.Length}   ·   Двойной щелчок копирует значение";
        if (skipped > 0) status.Text += $"   ·   Пропущено {skipped}";
    }

    void Save()
    {
        try { prefs.Save(path); }
        catch (Exception e) { status.Text = "Не удалось сохранить настройки. " + e.Message; }
    }

    void Configure()
    {
        if (totals.Length == 0) { status.Text = "Сначала получите параметры выделенных элементов."; return; }
        var dialog = new Window { Owner = this, Title = "Параметры для расчёта", Width = 470, Height = Math.Min(560, Height),
            MinWidth = 390, MinHeight = 280, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        BotPlusTheme.Apply(dialog, true);
        var body = new DockPanel { Margin = new Thickness(12) };
        dialog.Content = body;
        TopRow(body, Label("Поиск по имени параметра"));
        var search = new TextBox { Margin = new Thickness(0,5,0,8), Height = 28, VerticalContentAlignment = VerticalAlignment.Center };
        TopRow(body, search);
        var selected = prefs.Selected == null ? totals.Select(t => t.Key).ToHashSet() : new HashSet<string>(prefs.Selected);
        bool showAll = prefs.Selected == null;
        var boxes = totals.Select(t =>
        {
            var box = new CheckBox { Content = new TextBlock { Text = t.Name + (t.Unit == "" ? "" : $"  ·  {t.Unit}") },
                Margin = new Thickness(4), IsChecked = selected.Contains(t.Key) };
            box.Click += (_,_) => { showAll = false; if (box.IsChecked == true) selected.Add(t.Key); else selected.Remove(t.Key); };
            return box;
        }).ToArray();
        search.TextChanged += (_,_) =>
        {
            for (int i = 0; i < boxes.Length; i++)
                boxes[i].Visibility = totals[i].Name.Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)
                    ? Visibility.Visible : Visibility.Collapsed;
        };
        var buttons = Line();
        buttons.Margin = new Thickness(0,9,0,0);
        DockPanel.SetDock(buttons, Dock.Bottom);
        body.Children.Add(buttons);
        void Mark(bool state)
        {
            showAll = state && string.IsNullOrWhiteSpace(search.Text);
            for (int i = 0; i < boxes.Length; i++)
            {
                if (boxes[i].Visibility != Visibility.Visible) continue;
                boxes[i].IsChecked = state;
                if (state) selected.Add(totals[i].Key); else selected.Remove(totals[i].Key);
            }
        }
        buttons.Children.Add(Btn("Все", () => Mark(true)));
        buttons.Children.Add(Btn("Снять", () => Mark(false)));
        buttons.Children.Add(Btn("Отмена", () => dialog.DialogResult = false));
        buttons.Children.Add(Btn("Сохранить", () => dialog.DialogResult = true));
        var list = new StackPanel();
        foreach (var box in boxes) list.Children.Add(box);
        body.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        if (dialog.ShowDialog() != true) return;
        prefs = prefs with { Selected = showAll ? null : selected };
        Render();
        Save();
    }
}
