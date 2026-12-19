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
    internal const double TabHeight=30;
    readonly Dictionary<LayoutDocument,(string Name,string Tip)> owners=[];
    readonly Dictionary<string,int> fallbackSlots=new(StringComparer.OrdinalIgnoreCase);
    IReadOnlyList<TabDocument> documents=[];

    static string DocumentKey(string name)
    {
        name=name.Trim().TrimEnd('*').TrimEnd();
        if(name.EndsWith(".rvt",StringComparison.OrdinalIgnoreCase) ||
           name.EndsWith(".rfa",StringComparison.OrdinalIgnoreCase))name=name[..^4];
        return name;
    }

    // Only compare complete names. A project name may itself contain a spaced dash.
    static (TabDocument? Document,string Name,string ViewText) ParseTip(string tip,IReadOnlyList<TabDocument> docs)
    {
        string name=tip,rest=tip;
        TabDocument? match=null;
        foreach(System.Text.RegularExpressions.Match separator in
            System.Text.RegularExpressions.Regex.Matches(tip,@"\s+[-–—]\s+|$"))
        {
            var prefix=tip[..separator.Index].Trim();
            var key=DocumentKey(prefix);
            var candidate=docs.FirstOrDefault(d=>d.Name.Equals(prefix,StringComparison.OrdinalIgnoreCase))
                ?? docs.FirstOrDefault(d=>DocumentKey(d.Name).Equals(key,StringComparison.OrdinalIgnoreCase));
            if(candidate==null && separator.Index!=tip.Length && name==tip)
            {
                name=prefix;
                rest=tip[(separator.Index+separator.Length)..];
            }
            if(candidate==null)continue;
            match=candidate;
            name=candidate.Name;
            rest=tip[(separator.Index+separator.Length)..];
        }
        return (match,name,rest);
    }
    bool pending;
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
        if(panel.TemplatedParent is ItemsControl host)host.ItemContainerGenerator.ItemsChanged+=ContainersChanged;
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

    // WPF can invalidate SetCurrentValue during a hover/selection trigger or
    // a resource refresh. Keep native bindings intact and repair only the
    // properties that changed, without remeasuring or moving any tabs.
    readonly List<(DependencyObject Owner,System.ComponentModel.DependencyPropertyDescriptor Descriptor,EventHandler Handler)> listeners=[];
    readonly Dictionary<(DependencyObject Owner,DependencyProperty Property),object> dirty=[];
    readonly Dictionary<TabItem,Border?> targets=[];
    bool repairPending,repairing;

    void Tint(DependencyObject owner,DependencyProperty property,object value)
    {
        // Local values take precedence over template triggers. Keep existing
        // expressions (including dynamic resources) attached to their source.
        if(owner.ReadLocalValue(property)==DependencyProperty.UnsetValue)
        {
            originals.TryAdd((owner,property),DependencyProperty.UnsetValue);
            owner.SetValue(property,value);
        }
        else Set(owner,property,value);
        var descriptor=System.ComponentModel.DependencyPropertyDescriptor.FromProperty(property,owner.GetType());
        if(descriptor==null)return;
        void Invalidated(object? sender,EventArgs args)
        {
            if(disposed || repairing || Equals(owner.GetValue(property),value))return;
            dirty[(owner,property)]=value;
            if(repairPending)return;
            repairPending=true;
            panel.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render,new Action(Repair));
        }
        descriptor.AddValueChanged(owner,Invalidated);
        listeners.Add((owner,descriptor,Invalidated));
    }

    void Repair()
    {
        repairPending=false;
        if(disposed || dirty.Count==0)return;
        repairing=true;
        try
        {
            foreach(var (key,value) in dirty)
                if(!Equals(key.Owner.GetValue(key.Property),value))
                    key.Owner.SetCurrentValue(key.Property,value);
        }
        catch(Exception error) { System.Diagnostics.Trace.WriteLine(error); }
        finally { dirty.Clear(); repairing=false; }
    }

    static Border? Surface(TabItem tab)
    {
        tab.ApplyTemplate();
        return Find<Border>(tab).FirstOrDefault(b=>b.TemplatedParent==tab);
    }

    void Restore()
    {
        foreach(var listener in listeners)
            listener.Descriptor.RemoveValueChanged(listener.Owner,listener.Handler);
        listeners.Clear();
        dirty.Clear();
        targets.Clear();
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
        documents=docs;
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
            // AvalonDock may temporarily remove the tooltip while rebuilding a container.
            string tip = (Caption(model.ToolTip) ?? Caption(tab.ToolTip) ??
                Caption(Find<LayoutDocumentTabItem>(tab).FirstOrDefault()?.ToolTip) ?? "").Trim();
            var (doc,name,rest)=ParseTip(tip,docs);
            if(owners.TryGetValue(model,out var known) && doc?.Name!=known.Name &&
                docs.FirstOrDefault(d=>d.Name==known.Name) is { } owner)
            {
                // A view cannot change projects while its document is still open.
                doc=owner;
                tip=known.Tip;
                rest=ParseTip(tip,docs).ViewText;
            }
            if(doc!=null)owners[model]=(doc.Name,tip);
            else
            {
                if(tip.Length==0)tip=model.Title ?? "";
                if(docs.Count==1)doc=docs[0];
                else
                {
                    if(name.Length==0)name=tip;
                    if(!fallbackSlots.TryGetValue(name,out int slot))
                    {
                        slot=0;
                        while(docs.Any(d=>!d.Family && d.Slot==slot) || fallbackSlots.ContainsValue(slot))slot++;
                        fallbackSlots[name]=slot;
                    }
                    doc=new TabDocument(name,false,slot);
                }
            }
            var kind=rest.Split(':',2)[0].Trim();
            next.Add(new(tab, model, tip, doc, Normalize(kind)));
        }
        foreach(var key in fallbackSlots.Keys.Where(k=>!next.Any(t=>k.Equals(t.Document.Name,StringComparison.OrdinalIgnoreCase))).ToArray())
            fallbackSlots.Remove(key);
        var live=next.Select(i=>i.Model).ToHashSet();
        foreach(var model in owners.Keys.Where(m=>!live.Contains(m)).ToArray())owners.Remove(model);
        if (next.Count==0) { if(items.Length>0)Restore(); Watch([]); return; }
        var ordered = options.Sort ? next.OrderBy(t=>t.Tip,StringComparer.CurrentCultureIgnoreCase).ToArray() : next.ToArray();
        if(options.Wrap && options.Group)
        {
            // Moving the selected tab to the front must not reorder project rows.
            var groups=ordered.GroupBy(t=>t.Document.Name);
            var order=docs.Select(d=>d.Name).ToList();
            if(!options.Sort)groups=groups.OrderBy(g=>order.Contains(g.Key) ? order.IndexOf(g.Key) : int.MaxValue);
            ordered=groups.SelectMany(g=>g).ToArray();
        }
        var current = ordered.FirstOrDefault(i=>i.Active)?.Tab;
        if (!force && Math.Abs(width-parent.ActualWidth)<1 && active==current && items.SequenceEqual(ordered) && nativeOrder.SequenceEqual(next.Select(i=>i.Tab))
            && titles.SequenceEqual(ordered.Select(t=>t.Model.Title))
            && targets.All(t=>ReferenceEquals(t.Value,Surface(t.Key)))) return;
        updating=true;
        try
        {
            Restore();
            Watch(ordered);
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
            if(options.Wrap || options.Colorize)
                foreach(var item in items)
                {
                    Set(item.Tab,FrameworkElement.HeightProperty,TabHeight);
                    if(options.Colorize)Paint(item);
                }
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
        Tint(tab,Control.ForegroundProperty,text);
        Tint(tab,UIElement.OpacityProperty,selected ? 1d : p.Opacity/100d);
        var template=System.ComponentModel.DependencyPropertyDescriptor.FromProperty(Control.TemplateProperty,tab.GetType());
        if(template!=null)
        {
            void Rebuilt(object? sender,EventArgs e)=>Schedule();
            template.AddValueChanged(tab,Rebuilt);
            listeners.Add((tab,template,Rebuilt));
        }
        var border=targets[tab]=Surface(tab);
        if(border!=null)
        {
            if(p.Zone==0)
            {
                var fill=TabPaint.Brush(color.Fill);
                Tint(tab,Control.BackgroundProperty,fill);
                Tint(border,Border.BackgroundProperty,fill);
            }
            Tint(border,Border.BorderBrushProperty,p.Line(color,selected));
            Tint(border,Border.BorderThicknessProperty,p.Edge(selected));
        }
        else
        {
            if(p.Zone==0)Tint(tab,Control.BackgroundProperty,TabPaint.Brush(color.Fill));
            Tint(tab,Control.BorderBrushProperty,p.Line(color,selected));
            Tint(tab,Control.BorderThicknessProperty,p.Edge(selected));
        }
        foreach(var label in Find<TextBlock>(tab))Tint(label,TextBlock.ForegroundProperty,text);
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

    void Watch(TabInfo[] updated)
    {
        foreach(var item in items)
        {
            item.Model.PropertyChanged-=Changed;
            item.Tab.Loaded-=TabLoaded;
        }
        items=updated;
        foreach(var item in items)
        {
            item.Model.PropertyChanged+=Changed;
            item.Tab.Loaded+=TabLoaded;
        }
    }

    void TabLoaded(object sender,RoutedEventArgs e)=>Schedule();

    void ContainersChanged(object sender,System.Windows.Controls.Primitives.ItemsChangedEventArgs e)=>Schedule();

    void Changed(object? sender,System.ComponentModel.PropertyChangedEventArgs e)
    {
        if(e.PropertyName is "IsSelected" or "IsActive" or "Title" or "ToolTip")Schedule();
    }

    // Coalesce selection and tooltip changes before the next WPF frame.
    void Schedule()
    {
        if(disposed || pending || updating)return;
        pending=true;
        panel.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render,new Action(()=>
        {
            pending=false;
            if(disposed || !panel.IsLoaded)return;
            try { Update(documents); }
            catch(Exception error) { System.Diagnostics.Trace.WriteLine(error); }
        }));
    }

    void SizeChanged(object sender,SizeChangedEventArgs e)
    {
        if(e.WidthChanged && !updating) { width=0; Schedule(); }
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
        Watch([]);
        panel.RemoveHandler(UIElement.PreviewMouseRightButtonUpEvent,new MouseButtonEventHandler(RightClick));
        panel.PreviewMouseMove-=Moving;
        parent.SizeChanged-=SizeChanged;
        if(panel.TemplatedParent is ItemsControl host)host.ItemContainerGenerator.ItemsChanged-=ContainersChanged;
        parent.Children.Remove(labels);
        Restore();
    }
}
