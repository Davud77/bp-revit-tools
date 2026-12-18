using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace BotPlus.RT;

internal sealed class SelectionBar : IDisposable
{
    static readonly string[] Titles = ["Категории", "Семейства", "Типы систем", "Диаметр / размер, мм"];
    readonly FrameworkElement anchor;
    readonly Window window;
    readonly Button[] buttons = new Button[Titles.Length];
    readonly Button reset;
    readonly TextBlock count = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6,0,6,0) };
    readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
    readonly Action queue;
    readonly nint owner;
    internal Popup? Dropdown { get; private set; }
    int dropdownColumn;
    SelectionFilters? filters;
    bool single;

    internal SelectionBar(nint owner, Action queue)
    {
        this.owner = owner;
        this.queue = queue;
        var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("UIFramework.MainWindow")).First(t => t != null)!;
        var main = type.GetMethod("getMainWnd", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null);
        anchor = type.GetField("m_optionBar", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(main) as FrameworkElement
            ?? throw new InvalidOperationException("Не найдена строка параметров Revit.");
        var panel = new DockPanel();
        reset = new Button { Content = "Сброс", Padding = new Thickness(6,0,6,0), ToolTip = "Вернуть исходное выделение" };
        reset.Click += (_,_) => { filters?.Reset(); queue(); };
        DockPanel.SetDock(reset, Dock.Right);
        DockPanel.SetDock(count, Dock.Right);
        panel.Children.Add(reset);
        panel.Children.Add(count);
        var columns = new Grid();
        panel.Children.Add(columns);
        for (int i = 0; i < buttons.Length; i++)
        {
            int column = i;
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(i == 0 ? 0.8 : 1, GridUnitType.Star) });
            var button = buttons[i] = new Button { Margin = new Thickness(2,0,2,0), Padding = new Thickness(0), MinHeight = 0 };
            var label = new DockPanel { Margin = new Thickness(6,0,6,0) };
            var arrow = new TextBlock { Text = " ▾", VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(arrow, Dock.Right);
            label.Children.Add(arrow);
            label.Children.Add(new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            button.Content = label;
            button.Click += (_,_) => Open(column);
            Grid.SetColumn(button, i);
            columns.Children.Add(button);
        }
        window = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            ShowActivated = false, Content = panel, Background = SystemColors.ControlBrush,
            Width = 850, Height = 26, FontSize = 12
        };
        new WindowInteropHelper(window) { Owner = owner }.EnsureHandle();
        BotPlus.Shared.BotPlusTheme.Apply(window);
        timer.Tick += Tick;
    }

    internal void Display(SelectionFilters? model, int selected)
    {
        filters = model;
        single = selected == 1;
        reset.IsEnabled = model?.Active == true;
        count.Text = reset.IsEnabled ? $"{selected} из {model!.Total}" : selected.ToString();
        for (int i = 0; i < buttons.Length; i++)
        {
            var set = model?.Choices[i];
            var title = set?.Count switch { 1 => set.First(), > 1 => $"{Titles[i]} ({set.Count})", _ => Titles[i] };
            ((TextBlock)((DockPanel)buttons[i].Content).Children[1]).Text = title;
            buttons[i].ToolTip = set?.Count > 0 ? Titles[i] + "\n" + string.Join("\n", set) : Titles[i];
        }
        timer.Start();
        Position();
    }

    void Open(int column)
    {
        if (Dropdown != null) Dropdown.IsOpen = false;
        dropdownColumn = column;
        var frame = new Border
        {
            Background = (Brush)window.Resources["BP.Panel"],
            BorderBrush = (Brush)window.Resources["BP.Border"], BorderThickness = new Thickness(1),
            MinWidth = buttons[column].ActualWidth, Padding = new Thickness(8),
            MaxWidth = 620, MaxHeight = 450
        };
        System.Windows.Documents.TextElement.SetForeground(frame, window.Foreground);
        var popup = Dropdown = new Popup
        {
            PlacementTarget = buttons[column], Placement = PlacementMode.Bottom,
            StaysOpen = false, Child = frame
        };
        frame.PreviewKeyDown += (_,e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape) { popup.IsOpen = false; e.Handled = true; }
        };
        if (filters == null) frame.Child = new TextBlock { Text = "Чтение параметров…" };
        else Fill(frame, filters, column);
        popup.IsOpen = true;
        if (filters == null) queue();
    }

    internal void Loaded(SelectionFilters model)
    {
        filters = model;
        if (Dropdown is { IsOpen: true, Child: Border frame }) Fill(frame, model, dropdownColumn);
    }

    void Fill(Border frame, SelectionFilters model, int column)
    {
        var choices = model.Choices[column];
        var list = new StackPanel();
        var all = new CheckBox { Content = "Все", IsChecked = choices.Count == 0, Foreground = window.Foreground, Padding = new Thickness(6,4,6,4) };
        list.Children.Add(all);
        list.Children.Add(new Separator());
        all.Click += (_,_) =>
        {
            choices.Clear();
            foreach (var box in list.Children.OfType<CheckBox>()) box.IsChecked = box == all;
            queue();
        };
        foreach (var (value, number) in model.Options(column))
        {
            var item = new CheckBox
            {
                Content = new TextBlock { Text = $"{value}   ({number})", TextWrapping = TextWrapping.Wrap },
                IsChecked = choices.Contains(value), Foreground = window.Foreground,
                Padding = new Thickness(6,4,6,4), VerticalContentAlignment = VerticalAlignment.Center
            };
            item.Click += (_,_) =>
            {
                if (item.IsChecked == true) choices.Add(value);
                else choices.Remove(value);
                if (model.Result().Length == 0)
                {
                    choices.Add(value);
                    item.IsChecked = true;
                    return;
                }
                all.IsChecked = choices.Count == 0;
                queue();
            };
            list.Children.Add(item);
        }
        frame.Child = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    void Tick(object? sender, EventArgs args)
    {
        try { Position(); }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine(error); Clear(); }
    }

    // Revit 2026 hosts native controls in DialogBarControl. Reserve the space
    // occupied by visible fields before placing the owned strip in screen pixels.
    void Position()
    {
        if (!anchor.IsVisible || anchor.ActualHeight < 18 || IsIconic(owner) || !IsWindowEnabled(owner))
        {
            Hide();
            return;
        }
        var start = anchor.PointToScreen(new Point());
        var end = anchor.PointToScreen(new Point(anchor.ActualWidth, anchor.ActualHeight));
        double scale = (end.X - start.X) / anchor.ActualWidth;
        double left = start.X + 310 * scale;
        if (FindHost(anchor) is { Handle: not 0 } host)
            EnumChildWindows(host.Handle, (handle, _) =>
            {
                if (IsWindowVisible(handle) && GetWindowRect(handle, out var r) &&
                    r.Bottom > start.Y && r.Top < end.Y && r.Right - r.Left < (end.X - start.X) * .9)
                    left = Math.Max(left, r.Right + 10 * scale);
                return true;
            }, 0);
        if (single && left == start.X + 310 * scale && end.X - start.X >= 1220 * scale)
            left = start.X + 720 * scale;
        var width = Math.Min(1090 * scale, end.X - left - 5 * scale);
        if (width < 490 * scale) { Hide(); return; }
        SetWindowPos(new WindowInteropHelper(window).Handle, 0, (int)left, (int)(start.Y + 2 * scale),
            (int)width, (int)(end.Y - start.Y - 4 * scale), 0x14);
        if (!window.IsVisible) window.Show();
    }

    static HwndHost? FindHost(DependencyObject root)
    {
        if (root is HwndHost host) return host;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindHost(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
        return null;
    }

    void Hide()
    {
        if (Dropdown != null) Dropdown.IsOpen = false;
        if (window.IsVisible) window.Hide();
    }

    internal void Clear()
    {
        timer.Stop();
        Hide();
        Dropdown = null;
        filters = null;
    }

    public void Dispose()
    {
        Clear();
        timer.Tick -= Tick;
        window.Close();
    }

    [StructLayout(LayoutKind.Sequential)] struct Bounds { public int Left, Top, Right, Bottom; }
    delegate bool Visit(nint handle, nint data);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(nint parent, Visit visit, nint data);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint handle, out Bounds bounds);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint handle);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint handle);
    [DllImport("user32.dll")] static extern bool IsIconic(nint handle);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint handle, nint after, int x, int y, int width, int height, uint flags);
}
