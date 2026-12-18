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
            pane.Children[9].IsActive=true;window.UpdateLayout();
            Check();
            if(strip.Items.Single(t=>t.Model.IsActive).Tab.MinHeight<30)throw new Exception("Active tab");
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

