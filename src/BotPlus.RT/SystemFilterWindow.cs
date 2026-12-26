using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BotPlus.Shared;

namespace BotPlus.RT;

internal sealed class SystemFilterWindow : Window
{
    readonly StackPanel rows = new();
    readonly TextBox search = new() { Margin = new(0,4,0,6), ToolTip = "Поиск по типу или имени" };
    readonly TextBlock count = new(), status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0,5,0,5) };
    readonly CheckBox auto = new() { Content="Автоматически обновлять вид", IsChecked=true };
    readonly CheckBox labels = new() { Content="Временные выноски", IsChecked=true };
    readonly HashSet<string> folded = [];
    readonly Dictionary<SystemKey,CheckBox> boxes = [];
    readonly List<(CheckBox Box, SystemKey[] Keys)> groups = [];
    readonly List<(CheckBox Box, Func<bool> Get)> options = [];
    readonly Action preview;
    readonly Button reveal;
    internal Action? Discover { get; set; }
    internal bool Revealing { get; private set; }
    Brush HiddenBrush => ((SolidColorBrush)Background).Color.R<140 ? Brushes.Orange : Brushes.SaddleBrown;
    readonly System.Windows.Threading.DispatcherTimer clickTimer = new() { Interval=TimeSpan.FromMilliseconds(GetDoubleClickTime()) };
    SystemKey? pendingName;
    internal SystemFilterModel Model { get; private set; }
    internal bool Labels => labels.IsChecked == true;
    internal SystemKey[] Hover = [];
    internal Action<SystemKey>? Zoom { get; set; }
    internal bool CanLabel = true;

    internal SystemFilterWindow(SystemFilterModel model, Action preview, Action reset, Action commit, bool is3D=false)
    {
        Model = model;
        this.preview = preview;
        clickTimer.Tick += (_,_) => { if (FlushName()) Changed(); };
        Closed += (_,_) => clickTimer.Stop();
        Title = "Фильтр систем  ·  BotPlus RT";
        Width = 480; Height = Math.Min(650,SystemParameters.WorkArea.Height-45);
        MinWidth = 415; MinHeight = 440; ShowInTaskbar = true; WindowStartupLocation=WindowStartupLocation.CenterScreen; ResizeMode=ResizeMode.CanResizeWithGrip;
        BotPlusTheme.Apply(this);
        var root = new DockPanel { Margin = new(13) };
        Content = root;
        var top = new StackPanel();
        var bottom = new StackPanel();
        DockPanel.SetDock(top,Dock.Top); DockPanel.SetDock(bottom,Dock.Bottom);
        root.Children.Add(top); root.Children.Add(bottom);
        root.Children.Add(new ScrollViewer { Content=rows, VerticalScrollBarVisibility=ScrollBarVisibility.Auto });
        top.Children.Add(new TextBlock { Text="Поиск по типу или имени системы" });
        top.Children.Add(search);
        search.TextChanged += (_,_) => Build();
        static Button ButtonFor(string title,Action click)
        {
            var b = new Button { Content=title, Margin=new(0,3,5,4), Padding=new(8,4,8,4) };
            b.Click += (_,_) => click();
            return b;
        }
        void Batch(bool? value)
        {
            FlushName();
            foreach (var k in Matching()) Set(k, value ?? !Model.Checked.Contains(k));
            Changed();
        }
        var batch = new WrapPanel();
        batch.Children.Add(ButtonFor("Показать все",()=>Batch(true)));
        batch.Children.Add(ButtonFor("Скрыть все",()=>Batch(false)));
        batch.Children.Add(ButtonFor("Инверсия",()=>Batch(null)));
        batch.ToolTip = "Действует на результаты поиска";
        top.Children.Add(batch);
        reveal=ButtonFor("Показать скрытые системы",ToggleReveal);
        reveal.ToolTip="Оранжевым показаны скрытые системы. Отметьте нужные и нажмите «Применить».";
        top.Children.Add(reveal);
        top.Children.Add(Pair(new TextBlock { Text="ТИП СИСТЕМЫ", FontWeight=FontWeights.SemiBold },
            new TextBlock { Text="ИМЯ СИСТЕМЫ", FontWeight=FontWeights.SemiBold }));
        bottom.Children.Add(count);
        void Option(string title,Func<bool> get,Action<bool> set)
        {
            var c = new CheckBox { Content=title };
            c.Click += (_,_) => { set(c.IsChecked == true); Changed(); };
            options.Add((c,get));
        }
        Option("Оборудование",()=>Model.Equipment,v=>Model.Equipment=v);
        Option("Изоляция",()=>Model.Insulation,v=>Model.Insulation=v);
        Option("Элементы без системы",()=>Model.Unassigned,v=>Model.Unassigned=v);
        Option("Фон и архитектура",()=>Model.Background,v=>Model.Background=v);
        bottom.Children.Add(Pair(options[0].Box,options[1].Box));
        bottom.Children.Add(Pair(options[2].Box,options[3].Box));
        if (is3D)
        {
            Option("Включить 3D-границы",()=>Model.FitSectionBox,v=>Model.FitSectionBox=v);
            var fit=options[^1].Box;
            fit.ToolTip="По кнопке «Применить» ограничить 3D-вид оставшимися инженерными элементами с запасом 100 мм. Фон не учитывается.";
            bottom.Children.Add(fit);
        }
        bottom.Children.Add(labels); bottom.Children.Add(auto);
        auto.Click += (_,_) => { if (auto.IsChecked == true) preview(); };
        bottom.Children.Add(status);
        var actions = new WrapPanel();
        actions.Children.Add(ButtonFor("Сбросить фильтр",()=>{ clickTimer.Stop(); pendingName=null; Model.Reset(); search.Clear(); Sync(); reset(); }));
        var save = ButtonFor("Применить",()=>{ FlushName(); commit(); });
        save.ToolTip="Применить настройки к виду и завершить временное скрытие. Для отмены используйте Ctrl+Z в Revit.";
        actions.Children.Add(save);
        actions.Children.Add(ButtonFor("Закрыть",Close));
        bottom.Children.Add(actions);
        Build();
    }

    void ToggleReveal()
    {
        if (FlushName()) Changed();
        if (Revealing) ShowHidden(false);
        else Discover?.Invoke();
    }

    internal void ShowHidden(bool enabled,SystemFilterModel? expanded=null)
    {
        if (expanded!=null) Model=expanded.WithChoices(Model);
        Revealing=enabled;
        reveal.Content=enabled ? "Завершить показ скрытых систем" : "Показать скрытые системы";
        if (enabled) reveal.Foreground=HiddenBrush;
        else reveal.ClearValue(ForegroundProperty);
        Build();
        int n=Model.Keys.Count(k=>!Model.Checked.Contains(k) || Model.Partial(k));
        Report(!enabled ? "" : n==0 ? "Скрытых систем не найдено" :
            $"Скрыто полностью или частично — {n}. Отметьте нужные и нажмите «Применить».");
    }

    static Grid Pair(FrameworkElement left, FrameworkElement right)
    {
        var grid = new Grid { Margin=new(0,3,0,3) };
        grid.ColumnDefinitions.Add(new() { Width=new(55,GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width=new(45,GridUnitType.Star) });
        Grid.SetColumn(right,1);
        grid.Children.Add(left); grid.Children.Add(right);
        return grid;
    }

    IEnumerable<SystemKey> Matching() => Model.Keys.Where(k=>Revealing || Model.Baseline.Contains(k) || Model.Restore.Contains(k)).Where(k =>
        k.Name.Contains(search.Text.Trim(),StringComparison.OrdinalIgnoreCase) ||
        k.Type.Contains(search.Text.Trim(),StringComparison.OrdinalIgnoreCase));

    void Wire(CheckBox box,SystemKey[] keys)
    {
        box.MouseEnter += (_,_) => Hover=keys;
        box.MouseLeave += (_,_) => Hover=[];
        box.Click += (_,_) => {
            FlushName();
            bool select = (Revealing ? Model.Selection(keys) : SystemFilterModel.State(keys,Model.Checked)) != true;
            foreach (var k in keys) Set(k,select);
            Changed();
        };
    }

    void Build()
    {
        Hover=[]; rows.Children.Clear(); groups.Clear(); boxes.Clear();
        foreach (var g in Matching().GroupBy(k => k.Type))
        {
            var keys = g.ToArray();
            var collapsed = folded.Contains(g.Key);
            var head = new DockPanel { VerticalAlignment=VerticalAlignment.Top };
            var toggle = new Button { Content=collapsed?"▶":"▼", Padding=new(1), Width=21, MinHeight=0, Height=21, Margin=new(0,0,4,0) };
            toggle.Click += (_,_) => { if (!folded.Remove(g.Key)) folded.Add(g.Key); Build(); };
            head.Children.Add(toggle);
            var type = new CheckBox { Content=new TextBlock { Text=g.Key, TextWrapping=TextWrapping.Wrap }, ToolTip=g.Key };
            head.Children.Add(type); Wire(type,keys); groups.Add((type,keys));
            var names = new StackPanel();
            if (collapsed) names.Children.Add(new TextBlock { Text=$"Систем в группе — {keys.Length}" });
            else foreach (var key in keys)
            {
                var c = new CheckBox { Content=new TextBlock { Text=key.Name, TextWrapping=TextWrapping.Wrap },
                    ToolTip=key.Name+" · Двойной щелчок по имени приближает систему", Margin=new(0,2,0,2) };
                // Delay single clicks on the name so a double click never toggles visibility.
                var text = (TextBlock)c.Content;
                text.PreviewMouseLeftButtonDown += (_,e) => {
                    e.Handled=true;
                    if (e.ClickCount == 2 && pendingName==key)
                    {
                        clickTimer.Stop(); pendingName=null;
                        Zoom?.Invoke(key);
                        return;
                    }
                    if (FlushName()) Changed();
                    pendingName=key;
                    clickTimer.Start();
                };
                Wire(c,[key]); boxes[key]=c; names.Children.Add(c);
            }
            rows.Children.Add(new Border { Child=Pair(head,names), BorderThickness=new(0,1,0,0), Padding=new(0,3,0,3) }
                .Themed(Border.BorderBrushProperty,"BP.Border"));
        }
        if (groups.Count==0) rows.Children.Add(new TextBlock { Text="Системы не найдены", Margin=new(5) });
        Sync();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetDoubleClickTime();

    bool FlushName()
    {
        clickTimer.Stop();
        if (pendingName is not {} key) return false;
        pendingName=null;
        Set(key,(Revealing && Model.Partial(key)) || !Model.Checked.Contains(key));
        Sync();
        return true;
    }

    internal void Reload(SystemFilterModel model)
    {
        clickTimer.Stop(); pendingName=null;
        Model=model;
        Revealing=false; reveal.Content="Показать скрытые системы"; reveal.ClearValue(ForegroundProperty);
        search.Clear();
        Build();
    }

    void Sync()
    {
        void Paint(CheckBox box,bool? state)
        {
            box.IsChecked=state;
            var text=(TextBlock)box.Content;
            if (Revealing && state!=true) text.Foreground=HiddenBrush;
            else text.ClearValue(TextBlock.ForegroundProperty);
        }
        foreach (var (key,box) in boxes)
        {
            Paint(box,Revealing && Model.Partial(key) ? null : Model.Checked.Contains(key));
            box.ToolTip=Revealing && Model.Partial(key) ? "Скрыта часть элементов. Отметьте для восстановления." :
                Model.Restore.Contains(key) ? "Восстановится после «Применить»" : key.Name+" · Двойной щелчок по имени приближает систему";
        }
        foreach (var (box,keys) in groups) Paint(box,Revealing ? Model.Selection(keys) : SystemFilterModel.State(keys,Model.Checked));
        foreach (var (box,get) in options) box.IsChecked=get();
        int total=Revealing ? Model.Keys.Length : Model.Baseline.Union(Model.Restore).Count();
        count.Text=$"Выбрано систем — {Model.Checked.Count} из {total}";
    }

    void Set(SystemKey key,bool value)
    {
        if (!Revealing && value && !Model.Restore.Contains(key)) Model.Checked.Add(key);
        else Model.Set(key,value);
    }
    void Changed()
    {
        Sync();
        if (auto.IsChecked==true) preview(); else Report("Изменения ожидают применения к виду");
    }
    internal void Report(string message) => status.Text=message;
    internal void DisableLabels(string reason)
    {
        CanLabel=false; labels.IsChecked=false; labels.IsEnabled=false;
        labels.Content=reason;
    }
    internal void BringForward()
    {
        if (WindowState==WindowState.Minimized) WindowState=WindowState.Normal;
        Activate();
    }
    internal void Pick(SystemKey key)
    {
        BringForward();
        folded.Remove(key.Type); search.Clear(); Build();
        if (boxes.TryGetValue(key,out var box))
        {
            box.BringIntoView(); box.Focus();
            box.SetResourceReference(BackgroundProperty,"BP.Selected");
            Hover=[key];
            box.LostFocus += (_,_) => Hover=[];
        }
    }
    internal void RestoreKey(SystemKey key)
    {
        FlushName();
        Set(key,true);
        Sync();
        preview();
    }

    internal void LabelAction(SystemKey key,bool only)
    {
        FlushName();
        if (only) { Model.Checked.Clear(); Model.Restore.Clear(); Model.Unassigned=false; }
        Set(key,only); Sync(); preview();
    }
}
