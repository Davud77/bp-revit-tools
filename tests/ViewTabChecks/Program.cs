using BotPlus.RT;
using System.Windows;
using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Media;
using Xceed.Wpf.AvalonDock;
using Xceed.Wpf.AvalonDock.Layout;
using Xceed.Wpf.AvalonDock.Controls;
class Program
{
    [STAThread]
    static void Main()
    {
        AppDomain.CurrentDomain.AssemblyResolve += (_,args)=>args.Name.StartsWith("Xceed.Wpf.AvalonDock,")?System.Reflection.Assembly.LoadFrom(@"C:\Program Files\Autodesk\Revit 2026\Xceed.Wpf.AvalonDock.dll"):null;
        Run();
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void Run()
    {
        var app=new Application();
        var output=Path.Combine(AppContext.BaseDirectory,"checks"); Directory.CreateDirectory(output);
        var pane=new LayoutDocumentPane();
        var manager=new DockingManager {Layout=new LayoutRoot {RootPanel=new LayoutPanel(new LayoutDocumentPaneGroup(pane))}};
        for(int i=0;i<12;i++)pane.Children.Add(new LayoutDocument { Title="План этажа "+i, ToolTip="Корпус "+(i%2)+" - План: Этаж "+i, Content=new TextBlock{Text="test"} });
        var window=new Window{Content=manager,Width=600,Height=320,ShowInTaskbar=false,ShowActivated=false};
        window.Show();window.UpdateLayout();
        var panel=ViewTabStrip.Find<DocumentPaneTabPanel>(manager).Single();
        var defaults=ViewTabOptions.Load(Path.Combine(output,"missing.json"));
        if(!defaults.Menu||!defaults.Wrap||!defaults.Group||defaults.Sort||defaults.Headings||defaults.Colorize)
            throw new Exception("View tab defaults");
        var options=new ViewTabOptions {Wrap=true,Group=true,Headings=true,Colorize=true,Menu=true};
        var docs=new[]{new TabDocument("Корпус 0",false,0),new TabDocument("Корпус 1",true,0)};
        using(var strip=new ViewTabStrip(panel,options,(_,_)=>{}))
        {
            strip.Update(docs);
            window.UpdateLayout();
            void Check()
            {
                strip.Update(docs);
                window.UpdateLayout();
                foreach(TabItem tab in panel.Children)
                {
                    var point=tab.TranslatePoint(new Point(tab.ActualWidth/2,tab.ActualHeight/2),manager);
                    var hit=manager.InputHitTest(point) as DependencyObject;
                    if(!tab.IsVisible || hit==null || !(hit==tab || tab.IsAncestorOf(hit)))
                        throw new Exception("Tab not clickable "+point+" "+hit);
                }
            }
            Check();
            Snapshot(manager,"tabs");
            if(panel.ActualHeight<120 || strip.Items[5].Document.Name!="Корпус 0")throw new Exception("Document rows");
            window.Width=410;window.UpdateLayout();
            Check();
            var selected=pane.Children[9];
            selected.IsActive=true;
            void Flush()=>window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.Background);
            Flush();
            if(strip.Items.Any(i=>Math.Abs(i.Tab.Opacity-(i.Active ? 1 : (i.Document.Family ? options.Families : options.Projects).Opacity/100d))>.001))
                throw new Exception("Selection color did not refresh before idle");
            var tip=selected.ToolTip;
            selected.ToolTip=null;
            Flush();
            if(strip.Items.Single(t=>t.Model==selected).Document!=docs[1])throw new Exception("Lost document");
            selected.ToolTip="Корпус 0 - План: Этаж 9";
            Flush();
            if(strip.Items.Single(t=>t.Model==selected).Document!=docs[1])throw new Exception("Stale tooltip changed owner");
            selected.ToolTip=tip;
            pane.MoveChild(9,0);
            Check();
            if(strip.Items[0].Document!=docs[0])throw new Exception("Rows swapped");
            pane.MoveChild(0,9);
            Check();
            if(strip.Items.Any(i=>i.Tab.ActualHeight!=ViewTabStrip.TabHeight))throw new Exception("Unequal heights");
            options.Sort=true;
            strip.Update(docs,true);
            Check();
            if(!strip.Items.Select(i=>i.Tip).SequenceEqual(strip.Items.Select(i=>i.Tip).Order()))throw new Exception("Sort order");
            var p=options.Projects;
            p.ByName=true;p.ByKind=true;
            p.Scheme.Colors[0].Match="Корпус";
            p.Scheme.Colors[0].Kind="План этажа";
            if(p.Resolve(2,"Корпус А","План этажа")==null||p.Resolve(2,"Корпус А","Лист")!=null)throw new Exception("Color conditions");
            var file=Path.Combine(output,"view-tabs.json");
            options.Save(file);
            if(ViewTabOptions.Load(file).Projects.Scheme.Colors[0].Kind!="План этажа")throw new Exception("Settings persistence");
        }
        window.UpdateLayout();
        if(!double.IsNaN(panel.Width)||!double.IsNaN(panel.Height)||panel.ActualHeight>32)throw new Exception("Native row was not restored");
        using(var prefix=new ViewTabStrip(panel,new ViewTabOptions {Wrap=true,Group=true},(_,_)=>{}))
        {
            prefix.Update([new TabDocument("Корпус",false,0),docs[1]]);
            if(prefix.Items.Any(i=>i.Document.Name=="Корпус"))throw new Exception("Partial name matched");
        }
        var colors=new ViewTabOptions {Colorize=true,Sort=true,Group=true,Wrap=true};
        var original=pane.Children.Select(m=>m.ToolTip).ToArray();
        for(int i=0;i<pane.Children.Count;i++)
            pane.Children[i].ToolTip=i%2==0 ? "Корпус 0.rvt* — Лист: 6 - Общие данные" : "Корпус 1.rfa - 3D View: {3D}";
        using(var painted=new ViewTabStrip(panel,colors,(_,_)=>{}))
        {
            painted.Update(docs);
            window.UpdateLayout();
            void VerifyFill(TabInfo item,TabPalette palette)
            {
                var border=ViewTabStrip.Find<Border>(item.Tab).First(b=>b.TemplatedParent==item.Tab);
                var expected=palette.Scheme.Colors[0].Fill;
                if(border.Background is not SolidColorBrush brush || brush.Color!=(Color)ColorConverter.ConvertFromString(expected))
                    throw new Exception($"Missing fill {expected} for {item.Tip}, slot {item.Document.Slot}");
            }
            foreach(var item in painted.Items)VerifyFill(item,item.Tip.Contains(".rfa") ? colors.Families : colors.Projects);
            if(painted.Items.Any(i=>i.Kind is not ("Лист" or "3D вид")))throw new Exception("View kind after extension");
            Snapshot(manager,"colors");
            void Frame()=>window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.Background);
            var active=painted.Items.Single(i=>i.Active);
            var target=ViewTabStrip.Find<Border>(active.Tab).First(b=>b.TemplatedParent==active.Tab);
            for(int i=0;i<20;i++)
            {
                target.Background=i%2==0 ? Brushes.Gray : Brushes.Transparent;
                Frame();
                VerifyFill(active,active.Document.Family ? colors.Families : colors.Projects);
            }
            foreach(var item in painted.Items)
            {
                item.Tab.Background=Brushes.Gray;
                ViewTabStrip.Find<Border>(item.Tab).First(b=>b.TemplatedParent==item.Tab).Background=Brushes.Gray;
            }
            Frame();
            foreach(var item in painted.Items)VerifyFill(item,item.Document.Family ? colors.Families : colors.Projects);
            Snapshot(manager,"after-reset");
            var previousTemplate=active.Tab.Template;
            var temporary=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
                <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="TabItem">
                    <Border Name="Surface" Background="DarkGray"><ContentPresenter ContentSource="Header"/></Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property="Tag" Value="Hover">
                            <Setter TargetName="Surface" Property="Background" Value="Gray"/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
                """);
            active.Tab.Template=temporary;
            Frame();
            var palette=active.Document.Family ? colors.Families : colors.Projects;
            VerifyFill(active,palette);
            var oldTag=active.Tab.Tag;
            active.Tab.Tag="Hover";
            VerifyFill(active,palette);
            active.Tab.Tag=oldTag;
            VerifyFill(active,palette);
            active.Tab.Template=previousTemplate;
            Frame();
            VerifyFill(active,palette);
        }
        foreach(var m in pane.Children)m.ToolTip="Неизвестный документ - Лист: 6 - Общие данные";
        using(var fallback=new ViewTabStrip(panel,colors,(_,_)=>{}))
        {
            fallback.Update(docs);
            if(fallback.Items.Any(i=>i.Document.Slot<0 || i.Document.Name!="Неизвестный документ"))
                throw new Exception("Missing fallback palette slot");
        }
        for(int i=0;i<pane.Children.Count;i++)pane.Children[i].ToolTip=original[i];
        if(colors.Projects.Resolve(colors.Projects.Scheme.Colors.Count,"X","")!=colors.Projects.Scheme.Colors[0])
            throw new Exception("Palette overflow");
        window.Width=1500;
        window.UpdateLayout();
        using(var sort=new ViewTabStrip(panel,new ViewTabOptions{Sort=true,Wrap=false},(_,_)=>{}))
        {
            sort.Update(docs);
            window.UpdateLayout();
            var names=pane.Children.Select(t=>(string)t.ToolTip).ToArray();
            if(!names.SequenceEqual(names.Order()))throw new Exception("Single row sorting failed");
        }
        window.Close();
        Console.WriteLine("PASS native AvalonDock wrap, headings, resize, hit tests, selection, sorting, color conditions, persistence and cleanup");

        void Snapshot(FrameworkElement element,string name)
        {
            var bitmap=new RenderTargetBitmap((int)element.ActualWidth,(int)element.ActualHeight,96,96,PixelFormats.Pbgra32);
            bitmap.Render(element);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream=File.Create(Path.Combine(output,name+".png"));png.Save(stream);
        }
    }
}

