using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Xceed.Wpf.AvalonDock.Controls;
using Xceed.Wpf.AvalonDock.Layout;

namespace BotPlus.RT;

internal sealed record TabDocument(string Name, bool Family, int Slot);
internal sealed record TabInfo(TabItem Tab, LayoutDocument Model, string Tip, TabDocument Document, string Kind)
{
    internal bool Active => Model.IsActive || Model.IsSelected;
}

// Keep Revit's own TabItems, close buttons and document host. Only the header
// panel is measured as one long strip and its children translated into rows.
internal sealed class ViewTabStrip : IDisposable
{
    readonly DocumentPaneTabPanel panel;
    readonly Grid parent;
    readonly ViewTabOptions options;
    readonly Canvas labels = new() { IsHitTestVisible = false, ClipToBounds = true };
    readonly Action<TabInfo, ContextMenu> menu;
    readonly Dictionary<(DependencyObject Owner,DependencyProperty Property),object> originals = [];
    TabInfo[] items = [];
    internal IReadOnlyList<TabInfo> Items => items;
    double width;
    bool disposed;
    bool updating;

    internal ViewTabStrip(DocumentPaneTabPanel panel, ViewTabOptions options, Action<TabInfo, ContextMenu> menu)
    {
        this.panel=panel;
        parent=(Grid)VisualTreeHelper.GetParent(panel);
        this.options=options;
        this.menu=menu;
        Grid.SetRow(labels,Grid.GetRow(panel));
        Grid.SetColumn(labels,Grid.GetColumn(panel));
        if(options.Wrap && options.Group && options.Headings)parent.Children.Add(labels);
        panel.AddHandler(UIElement.PreviewMouseRightButtonUpEvent,new MouseButtonEventHandler(RightClick),true);
        panel.PreviewMouseMove+=Moving;
        parent.SizeChanged+=SizeChanged;
    }

    internal static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T match) { yield return match; yield break; }
        if(root is LayoutDocumentControl || root is LayoutAnchorableControl)yield break;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var found in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return found;
    }

    void Set(DependencyObject owner,DependencyProperty property,object value)
    {
        var key=(owner,property);
        if(!originals.ContainsKey(key)) originals[key]=owner.ReadLocalValue(property);
        owner.SetCurrentValue(property,value);
    }

    void Restore()
    {
        foreach(var (key,value) in originals.Reverse())
        {
            if (System.Windows.Data.BindingOperations.IsDataBound(key.Owner,key.Property))
                key.Owner.InvalidateProperty(key.Property);
            else if (value == DependencyProperty.UnsetValue) key.Owner.ClearValue(key.Property);
            else if (key.Property.IsValidValue(value)) key.Owner.SetValue(key.Property,value);
            else key.Owner.InvalidateProperty(key.Property);
        }
        originals.Clear();
        labels.Children.Clear();
    }

    internal void Update(IReadOnlyList<TabDocument> docs, bool force=false)
    {
        if (disposed || updating || parent.ActualWidth < 30) return;
        var next = new List<TabInfo>();
        foreach (var tab in panel.Children.OfType<TabItem>())
        {
            if ((tab.DataContext as LayoutDocument ?? tab.Content as LayoutDocument) is not { } model) continue;
            static string? Caption(object? value) => value switch
            {
                string text when !string.IsNullOrWhiteSpace(text) => text,
                TextBlock block => block.Text,
                ToolTip toolTip => Caption(toolTip.Content),
                _ => null
            };
            string tip = Caption(model.ToolTip) ?? Caption(tab.ToolTip) ??
                Caption(Find<LayoutDocumentTabItem>(tab).FirstOrDefault()?.ToolTip) ?? model.Title ?? "";
            var doc = docs.Where(d => tip.StartsWith(d.Name, StringComparison.OrdinalIgnoreCase))
                .MaxBy(d=>d.Name.Length);
            var parts=tip.Split(" - ",2);
            doc ??= docs.Count==1 ? docs[0] : next.Find(i=>i.Document.Name==parts[0])?.Document
                ?? new TabDocument(parts[0],false,next.Select(i=>i.Document.Name).Distinct().Count());
            var rest = tip.StartsWith(doc.Name,StringComparison.OrdinalIgnoreCase) ? tip[doc.Name.Length..].TrimStart(' ','-','–','—') : tip;
            var kind=rest.Split(':',2)[0].Trim();
            next.Add(new(tab, model, tip, doc, Normalize(kind)));
        }
        if (next.Count==0) { if(items.Length>0)Restore(); items=[]; return; }
        var ordered = options.Sort ? next.OrderBy(t=>t.Tip,StringComparer.CurrentCultureIgnoreCase).ToArray() : next.ToArray();
        if(options.Wrap && options.Group) ordered=ordered.GroupBy(t=>t.Document.Name).SelectMany(g=>g).ToArray();
        var current = ordered.FirstOrDefault(i=>i.Active)?.Tab;
        if (!force && Math.Abs(width-parent.ActualWidth)<1 && active==current && items.SequenceEqual(ordered) && nativeOrder.SequenceEqual(next.Select(i=>i.Tab))
            && titles.SequenceEqual(ordered.Select(t=>t.Model.Title))) return;
        updating=true;
        try
        {
            Restore();
            items=ordered;
            nativeOrder=next.Select(i=>i.Tab).ToArray();
            active=current;
            titles=ordered.Select(t=>t.Model.Title).ToArray();
            width=parent.ActualWidth;
            if(options.Sort && !options.Wrap && panel.TemplatedParent is LayoutDocumentPaneControl control &&
                control.Model is LayoutDocumentPane pane && pane.Children.Count==ordered.Length)
                for(int i=0;i<ordered.Length;i++)
                {
                    int from=pane.Children.IndexOf(ordered[i].Model);
                    if(from>=0 && from!=i)pane.MoveChild(from,i);
                }
            if(options.Colorize)
                foreach(var item in items) Paint(item);
            if(options.Wrap) Arrange();
        }
        finally { updating=false; }
    }
    TabItem[] nativeOrder=[];
    TabItem? active;
    string[] titles=[];

    internal static string Normalize(string kind) => kind switch
    {
        "3D-вид" or "Трехмерный вид" or "Трёхмерный вид" or "3D View" or "3D" => "3D вид",
        "План" or "Floor Plan" => "План этажа", "Ceiling Plan" => "План потолка", "Section" => "Разрез",
        "Sheet" => "Лист", "Elevation" => "Фасад", "Legend" => "Легенда", "Schedule" => "Спецификация",
        "Drafting View" => "Чертёжный вид", "Structural Plan" => "План несущих конструкций",
        _ => kind
    };

    void Paint(TabInfo item)
    {
        var p=item.Document.Family ? options.Families : options.Projects;
        var color=p.Resolve(item.Document.Slot,item.Document.Name,item.Kind);
        if(color==null)return;
        var tab=item.Tab;
        bool selected=item.Active;
        var text=TabPaint.Brush(color.Text);
        Set(tab,Control.ForegroundProperty,text);
        Set(tab,UIElement.OpacityProperty,selected ? 1d : p.Opacity/100d);
        if(selected && p.Enlarge)Set(tab,FrameworkElement.MinHeightProperty,30d);
        var border=Find<Border>(tab).FirstOrDefault(b=>b.TemplatedParent==tab);
        if(border!=null)
        {
            if(p.Zone==0)Set(border,Border.BackgroundProperty,TabPaint.Brush(color.Fill));
            Set(border,Border.BorderBrushProperty,p.Line(color,selected));
            Set(border,Border.BorderThicknessProperty,p.Edge(selected));
        }
        else
        {
            if(p.Zone==0)Set(tab,Control.BackgroundProperty,TabPaint.Brush(color.Fill));
            Set(tab,Control.BorderBrushProperty,p.Line(color,selected));
            Set(tab,Control.BorderThicknessProperty,p.Edge(selected));
        }
        foreach(var label in Find<TextBlock>(tab))Set(label,TextBlock.ForegroundProperty,text);
    }

    void Arrange()
    {
        double available=Math.Max(30,width-26);
        Set(panel,FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Left);
        Set(panel,FrameworkElement.WidthProperty,Math.Max(available,items.Length*400d));
        foreach(var item in items)
        {
            Set(item.Tab,FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Top);
            Set(item.Tab,FrameworkElement.MaxWidthProperty,Math.Min(available,380));
        }
        panel.UpdateLayout();
        var layout=new List<(TabItem Tab,double X,double Y)>();
        double x=0,y=0,h=0;
        string? previous=null;
        foreach(var item in items)
        {
            var tab=item.Tab;
            double w=Math.Min(available,Math.Max(tab.ActualWidth,tab.DesiredSize.Width)+2);
            double height=Math.Max(22,Math.Max(tab.ActualHeight,tab.DesiredSize.Height));
            bool group=options.Group && previous!=item.Document.Name;
            if(group || (x>0 && x+w>available)) { y+=h; h=0; x=0; }
            if(group && options.Headings)
            {
                var label=new TextBlock { Text=item.Document.Name, FontWeight=FontWeights.SemiBold,
                    Width=available,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(6,1,0,0) };
                if (items[0].Tab.Foreground is { } foreground && !options.Colorize) label.Foreground=foreground;
                Canvas.SetTop(label,y);
                labels.Children.Add(label);
                y+=21;
            }
            layout.Add((tab,x,y));
            x+=w;
            h=Math.Max(h,height);
            previous=item.Document.Name;
        }
        Set(panel,FrameworkElement.HeightProperty,y+h+1);
        panel.UpdateLayout();
        foreach(var (tab,left,top) in layout)
        {
            var offset=VisualTreeHelper.GetOffset(tab);
            Set(tab,UIElement.RenderTransformProperty,new TranslateTransform(left-offset.X,top-offset.Y));
        }
    }

    void SizeChanged(object sender,SizeChangedEventArgs e)
    {
        if(e.WidthChanged && !updating)width=0;
    }

    void Moving(object sender,MouseEventArgs e)
    {
        if(options.Sort && e.LeftButton==MouseButtonState.Pressed) e.Handled=true;
    }

    void RightClick(object sender,MouseButtonEventArgs e)
    {
        if(!options.Menu || items.FirstOrDefault(i=>i.Tab.IsMouseOver && i.Model.IsActive) is not { } item)return;
        var popup=new ContextMenu { PlacementTarget=item.Tab };
        menu(item,popup);
        if(popup.Items.Count==0)return;
        e.Handled=true;
        popup.IsOpen=true;
    }

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        panel.RemoveHandler(UIElement.PreviewMouseRightButtonUpEvent,new MouseButtonEventHandler(RightClick));
        panel.PreviewMouseMove-=Moving;
        parent.SizeChanged-=SizeChanged;
        parent.Children.Remove(labels);
        Restore();
    }
}
