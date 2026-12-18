using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BotPlus.RT;

internal sealed class ViewTabSettings : DockPanel
{
    readonly ViewTabOptions options;
    readonly StackPanel preview = new() { Margin = new Thickness(8) };
    readonly TabControl palettes = new();
    readonly TabControl pages = new();
    static readonly string[] Kinds = ["План этажа","План потолка","План несущих конструкций","План зонирования","3D вид","Разрез","Фасад","Лист","Спецификация","Легенда","Чертёжный вид","Узел","Визуализация","Обход"];

    internal ViewTabSettings(ViewTabOptions options)
    {
        this.options = options;
        var frame = new Border { Child = preview, BorderThickness = new Thickness(1), Margin = new Thickness(3,8,3,0), MinHeight = 68 };
        frame.SetResourceReference(Border.BorderBrushProperty,"BP.Border");
        frame.SetResourceReference(Border.BackgroundProperty,"BP.Panel");
        SetDock(frame, Dock.Bottom);
        Children.Add(frame);
        Children.Add(pages);
        var general = new StackPanel { Margin = new Thickness(9) };
        var colors = new DockPanel { Margin = new Thickness(6) };
        pages.Items.Add(new TabItem { Header = "Основные настройки", Content = Scroll(general) });
        pages.Items.Add(new TabItem { Header = "Раскраска вкладок", Content = colors });
        var headers = Check("Заголовки документов", options.Headings, b => options.Headings = b);
        var group = Check("Каждый документ на новой строке", options.Group, b =>
        {
            options.Group = b;
            headers.IsEnabled = b && options.Wrap;
        });
        var wrap = Check("Многорядность", options.Wrap, b =>
        {
            options.Wrap = group.IsEnabled = b;
            headers.IsEnabled = b && options.Group;
        });
        group.IsEnabled = options.Wrap;
        headers.IsEnabled = options.Wrap && options.Group;
        Add(general, Check("Контекстное меню активной вкладки", options.Menu, b => options.Menu = b),
            Hint("Правая кнопка мыши открывает команды вида, листа и документа."),
            Check("Сортировка по всплывающей подсказке", options.Sort, b => options.Sort = b),
            Hint("Алфавитный порядок по документу, типу и имени вида. Ручное перемещение отключается."),
            wrap, Hint("Если места не хватает, вкладки переносятся на следующий ряд."),
            group, Hint("Виды одного документа располагаются рядом даже без сортировки."),
            headers, Hint("Над каждой группой появляется название проекта или семейства."));
        var enable = Check("Раскраска вкладок", options.Colorize, b => options.Colorize = palettes.IsEnabled = b);
        SetDock(enable, Dock.Top);
        Add(colors, enable, palettes);
        palettes.IsEnabled = options.Colorize;
        foreach (var (name, palette) in new[] { ("Вкладки проекта",options.Projects), ("Вкладки семейства",options.Families) })
        {
            var body = new StackPanel { Margin = new Thickness(5) };
            palettes.Items.Add(new TabItem { Header = name, Content = Scroll(body) });
            Editor(body, palette);
        }
        palettes.SelectionChanged += (_,_) => Preview();
        pages.SelectionChanged += (_,_) => Preview();
        Preview();
    }

    static void Add(Panel panel, params UIElement[] children)
    {
        foreach (var child in children) panel.Children.Add(child);
    }
    static ScrollViewer Scroll(UIElement content) => new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    static StackPanel Row(params UIElement[] items)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,3,0,3) };
        Add(row, items);
        return row;
    }
    static TextBlock Label(string s, double width = double.NaN) => new() { Text = s, Width = width, Margin = new Thickness(3), VerticalAlignment = VerticalAlignment.Center };
    static TextBlock Hint(string s) => new() { Text = s, TextWrapping = TextWrapping.Wrap, Opacity = .73, Margin = new Thickness(25,0,2,13) };
    CheckBox Check(string s, bool value, Action<bool> change)
    {
        var check = new CheckBox { Content = s, IsChecked = value, Margin = new Thickness(3,6,12,6) };
        check.Click += (_,_) => { change(check.IsChecked == true); Preview(); };
        return check;
    }
    Button Button(string text, string tip, Action action)
    {
        var btn = new Button { Content = text, ToolTip = tip, Padding = new Thickness(7,2,7,2), Margin = new Thickness(2,0,2,0) };
        btn.Click += (_,_) => { action(); Preview(); };
        return btn;
    }
    Button ColorButton(string value, string tip, Action<string> change)
    {
        var swatch = new Border { Width = 23, Height = 18, Background = TabPaint.Brush(value), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) };
        var button = Button("", tip, () =>
        {
            using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = System.Drawing.ColorTranslator.FromHtml(value) };
            if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
            value = $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
            swatch.Background = TabPaint.Brush(value);
            change(value);
        });
        button.Content = swatch;
        button.Padding = new Thickness(3);
        return button;
    }
    StackPanel Step(int value, int min, int max, Action<int> set, int delta = 1)
    {
        var label = Label(value.ToString(), 28);
        void Change(int amount)
        {
            value = Math.Clamp(value + amount, min, max);
            label.Text = value.ToString();
            set(value);
        }
        return Row(label, Button("+","Увеличить",()=>Change(delta)),Button("−","Уменьшить",()=>Change(-delta)));
    }

    void Editor(StackPanel body, TabPalette p)
    {
        void Refresh() { body.Children.Clear(); Editor(body,p); Preview(); }
        var scheme = new ComboBox { Width = 210 };
        foreach (var item in p.Schemes) scheme.Items.Add(new ComboBoxItem { Content = item.Name });
        scheme.SelectedIndex=p.Index;
        scheme.SelectionChanged += (_,_) => { if (scheme.SelectedIndex >= 0 && scheme.SelectedIndex != p.Index) { p.Index = scheme.SelectedIndex; Refresh(); } };
        var remove = Button("Удалить", "Удалить текущую схему", () =>
        {
            p.Schemes.RemoveAt(p.Index); p.Index = Math.Max(0,p.Index-1); Refresh();
        });
        remove.IsEnabled = p.Schemes.Count > 1;
        Add(body, Row(Label("Цветовая схема",115),scheme,Button("+","Создать схему",()=>
        {
            p.Schemes.Add(TabScheme.Create("Своя схема " + (p.Schemes.Count+1),"#FFFFFF","#285475"));
            p.Index = p.Schemes.Count-1; Refresh();
        }),remove));
        var name = new TextBox { Text = p.Scheme.Name, Width = 210 };
        var current = p.Scheme;
        var itemName = (ComboBoxItem)scheme.SelectedItem;
        name.TextChanged += (_,_) =>
        {
            if (name.Text.Trim().Length == 0) return;
            current.Name = name.Text.Trim();
            itemName.Content = current.Name;
        };
        name.LostKeyboardFocus += (_,_) => name.Text = current.Name;
        Add(body, Row(Label("Название схемы",115),name),
            Row(Check("По названию документа",p.ByName,b=>{p.ByName=b;Refresh();}),
                Check("По типу вида",p.ByKind,b=>{p.ByKind=b;Refresh();})));
        if (p.ByName || p.ByKind) Add(body, Hint("Укажите условие для каждого цвета. При двух условиях должны совпасть оба."));
        var list = new StackPanel();
        foreach (var entry in p.Scheme.Colors)
        {
            var line = Row(ColorButton(entry.Fill,"Цвет вкладки",v=>entry.Fill=v),ColorButton(entry.Text,"Цвет текста",v=>entry.Text=v));
            if (p.ByName)
            {
                var match = new TextBox { Text = entry.Match, Width = 144, ToolTip = "Часть названия документа" };
                match.TextChanged += (_,_)=>{entry.Match=match.Text;Preview();};
                Add(line, match);
            }
            if (p.ByKind)
            {
                var kind = new ComboBox { Width = 180, ItemsSource = Kinds, SelectedItem = entry.Kind };
                kind.SelectionChanged += (_,_)=>{entry.Kind=kind.SelectedItem as string ?? "";Preview();};
                Add(line,kind);
            }
            var delete=Button("×","Удалить цвет",()=>{p.Scheme.Colors.Remove(entry);Refresh();});
            delete.IsEnabled = p.Scheme.Colors.Count > 1;
            Add(line,delete);
            Add(list,line);
        }
        var scroll = Scroll(list);
        scroll.MaxHeight=150;
        Add(body,Row(Label("Фон   Текст"), Button("+ Цвет","Добавить пару цветов",()=>
        {
            p.Scheme.Colors.Add(new TabPaint()); Refresh();
            body.Children.OfType<ScrollViewer>().First().ScrollToEnd();
        })),scroll);
        var zones = new ComboBox { Width = 160, ItemsSource = new[] { "Фон","Левая граница","Нижняя граница","Верхняя граница","Правая граница","Все границы" },SelectedIndex=p.Zone };
        zones.SelectionChanged += (_,_)=>{ if(zones.SelectedIndex>=0){p.Zone=zones.SelectedIndex;Refresh();} };
        var size = Step(p.Thickness,1,12,v=>p.Thickness=v);
        size.IsEnabled = p.Zone != 0;
        Add(body, Row(Label("Зона раскраски",115),zones,Label("Толщина"),size));
        if (p.Zone==0)
            Add(body,Row(Label("Границы активной вкладки",210),Step(p.ActiveBorder,0,12,v=>p.ActiveBorder=v),ColorButton(p.ActiveLine,"Цвет границы",v=>p.ActiveLine=v)),
                Row(Label("Границы неактивной вкладки",210),Step(p.OtherBorder,0,12,v=>p.OtherBorder=v),ColorButton(p.OtherLine,"Цвет границы",v=>p.OtherLine=v)));
        Add(body,Check("Менять размер активной вкладки",p.Enlarge,b=>p.Enlarge=b),
            Row(Label("Непрозрачность неактивных вкладок",247),Step(p.Opacity,0,100,v=>p.Opacity=v,5),Label("%")));
    }

    void Preview()
    {
        preview.Children.Clear();
        var p = palettes.SelectedIndex == 1 ? options.Families : options.Projects;
        bool grouped = options.Wrap && options.Group;
        var line = Row();
        for (int i=0;i<3;i++)
        {
            var doc = palettes.SelectedIndex == 1 ? (i==2?"Насос":"Клапан") : (i==2?"Корпус Б":"Корпус А");
            if (i==0 || options.Wrap && i==2)
            {
                if (grouped && options.Headings) Add(preview,Label(doc));
                line = Row(); Add(preview,line);
            }
            var kind = new[]{"План этажа","3D вид","Разрез"}[i];
            var color = options.Colorize ? p.Resolve(i==2 ? 1 : 0,doc,kind) : null;
            var label = Label(new[]{"01 — План","{3D}","Разрез 1"}[i],112);
            bool active=i==0;
            if (active) label.FontWeight=FontWeights.Bold;
            var tab = new Border { Child=label, Margin=new Thickness(1,0,1,0),VerticalAlignment=VerticalAlignment.Bottom, Padding=new Thickness(6,3,6,3) };
            tab.SetResourceReference(Border.BackgroundProperty,"BP.Input");
            if(color!=null)
            {
                if(p.Zone==0)tab.Background=TabPaint.Brush(color.Fill);
                label.Foreground=TabPaint.Brush(color.Text);
                tab.BorderBrush=p.Line(color,active);
                tab.BorderThickness=p.Edge(active);
                if(!active)tab.Opacity=p.Opacity/100d;
                else if(p.Enlarge)tab.Padding=new Thickness(6,6,6,6);
            }
            Add(line,tab);
        }
    }
}
