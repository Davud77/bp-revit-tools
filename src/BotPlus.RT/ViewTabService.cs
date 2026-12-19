using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using Xceed.Wpf.AvalonDock.Controls;
using Xceed.Wpf.AvalonDock.Layout;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Button = System.Windows.Controls.Button;
using Grid = System.Windows.Controls.Grid;
using View = Autodesk.Revit.DB.View;
using MenuItem = System.Windows.Controls.MenuItem;

namespace BotPlus.RT;

internal sealed class ViewTabService : IExternalEventHandler
{
    static ViewTabService? instance;
    readonly Dictionary<DocumentPaneTabPanel,ViewTabStrip> strips=[];
    readonly List<TabDocument> docs=[];
    readonly ExternalEvent request;
    ViewTabOptions options=ViewTabOptions.Load();
    Action<UIApplication>? job;
    long next;
    DependencyObject? main;
    string? path, central;
    string activeName="";

    ViewTabService() => request=ExternalEvent.Create(this);

    internal static void Attach(UIControlledApplication app)
    {
        instance=new();
        app.Idling+=instance.Idle;
        app.ViewActivated+=instance.Activated;
    }

    internal static void Detach(UIControlledApplication app)
    {
        if(instance==null)return;
        app.Idling-=instance.Idle;
        app.ViewActivated-=instance.Activated;
        instance.Clear();
        instance.request.Dispose();
        instance=null;
    }

    internal static void Configure(ViewTabOptions value)
    {
        if(instance==null)return;
        instance.Clear();
        instance.options=value;
        instance.next=0;
        if(instance.main!=null && value.Enabled)
            try { instance.RefreshPanels(); }
            catch(Exception error) { Trace.WriteLine(error); instance.Clear(); }
    }

    void Clear()
    {
        foreach(var strip in strips.Values)
            try { strip.Dispose(); } catch(Exception error) { Trace.WriteLine(error); }
        strips.Clear();
    }

    void Activated(object? sender,ViewActivatedEventArgs e)
    {
        if(options.Enabled && sender is UIApplication ui)Refresh(ui);
        next=0; // Reconcile containers created after ViewActivated.
    }

    void Idle(object? sender,IdlingEventArgs e)
    {
        if(!options.Enabled || sender is not UIApplication ui || Environment.TickCount64<next)return;
        next=Environment.TickCount64+450;
        Refresh(ui);
    }

    void Refresh(UIApplication ui)
    {
        try
        {
            if(ui.ActiveUIDocument?.Document is not { } active)
            {
                Clear(); docs.Clear(); return;
            }
            if(main==null)
            {
                var type=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("UIFramework.MainWindow")).FirstOrDefault(t=>t!=null);
                var window=type?.GetMethod("getMainWnd",BindingFlags.Public|BindingFlags.Static)?.Invoke(null,null) as DependencyObject;
                main=window?.GetType().GetField("dockManager",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance)?.GetValue(window) as DependencyObject
                    ?? window ?? HwndSource.FromHwnd(ui.MainWindowHandle)?.RootVisual;
                if(main==null)return;
            }
            var open=ui.Application.Documents.Cast<Document>().Where(d=>!d.IsLinked && d.IsValidObject).ToArray();
            docs.RemoveAll(d=>!open.Any(o=>o.Title==d.Name));
            foreach(var document in open)
            {
                if(docs.Any(d=>d.Name==document.Title))continue;
                bool family=document.IsFamilyDocument;
                int slot=0;
                while(docs.Any(d=>d.Family==family && d.Slot==slot))slot++;
                docs.Add(new(document.Title,family,slot));
            }
            activeName=active.Title;
            path=active.PathName;
            central=null;
            if(options.Menu && active.IsWorkshared)
            {
                try
                {
                    if(active.GetWorksharingCentralModelPath() is { } model)
                        central=ModelPathUtils.ConvertModelPathToUserVisiblePath(model);
                }
                catch(Exception error){Trace.WriteLine(error.Message);}
            }
            RefreshPanels();
        }
        catch(Exception error)
        {
            Trace.WriteLine("BotPlus tabs: "+error);
            Clear();
            next=Environment.TickCount64+5000;
        }
    }

    void RefreshPanels()
    {
        if(main==null)return;
        var roots=new List<DependencyObject>{main};
        if(System.Windows.Application.Current is { } application)
            roots.AddRange(application.Windows.OfType<Window>().Where(w=>w.IsVisible && w.GetType().Name=="LayoutDocumentFloatingWindowControl"));
        var panels=roots.SelectMany(ViewTabStrip.Find<DocumentPaneTabPanel>)
            .Where(p=>p.IsVisible && VisualTreeHelper.GetParent(p) is Grid).ToHashSet();
        foreach(var old in strips.Keys.Except(panels).ToList())
        {
            strips[old].Dispose(); strips.Remove(old);
        }
        foreach(var panel in panels)
        {
            if(!strips.TryGetValue(panel,out var strip))
                strips[panel]=strip=new ViewTabStrip(panel,options,Menu);
            strip.Update(docs);
        }
    }

    void Menu(TabInfo tab,ContextMenu popup)
    {
        void Add(string text,Action run,bool enabled=true)
        {
            var item=new MenuItem {Header=text,IsEnabled=enabled};
            item.Click+=(_,_)=> Guard(run);
            popup.Items.Add(item);
        }
        void Submit(Action<UIApplication> action)
        {
            var title=activeName;
            job=ui=>
            {
                if(tab.Model.Root!=null && tab.Model.IsActive && ui.ActiveUIDocument?.Document.Title==title)action(ui);
            };
            if(request.Raise() is not (ExternalEventRequest.Accepted or ExternalEventRequest.Pending))
            {
                job=null; throw new InvalidOperationException("Revit занят. Повторите команду.");
            }
        }
        Add("Видимость/Графика",()=>Submit(ui=>
        {
            var id=RevitCommandId.LookupPostableCommandId(PostableCommand.VisibilityOrGraphics);
            if(ui.CanPostCommand(id))ui.PostCommand(id);
            else TaskDialog.Show("Вкладки видов","Команда недоступна на этом виде.");
        }));
        Add("Открыть лист",()=>Submit(OpenSheets));
        popup.Items.Add(new Separator());
        string? folder=Path.IsPathFullyQualified(path ?? "") ? Path.GetDirectoryName(path) : null;
        Add("Открыть папку с документом",()=>Process.Start(new ProcessStartInfo(folder!){UseShellExecute=true}),Directory.Exists(folder));
        Add("Копировать путь к документу",()=>Clipboard.SetText(path!),!string.IsNullOrWhiteSpace(path));
        Add("Копировать путь к центральной модели",()=>Clipboard.SetText(central!),!string.IsNullOrWhiteSpace(central));
        popup.Items.Add(new Separator());
        var all=strips.Values.SelectMany(s=>s.Items).ToArray();
        var same=all.Where(t=>t.Document.Name==tab.Document.Name && t.Model!=tab.Model).ToArray();
        var other=all.Where(t=>t.Document.Name!=tab.Document.Name).ToArray();
        Add("Закрыть вид",()=>Close([tab]));
        Add("Закрыть остальные вкладки текущего документа",()=>Close(same),same.Length>0);
        Add("Закрыть документ",()=>Close([..same,tab]));
        popup.Items.Add(new Separator());
        Add("Закрыть все документы, кроме текущего",()=>Close(other),other.Length>0);
        Add("Закрыть все документы",()=>Close([..other,..same,tab]));
    }

    // Use Revit's own close command, including its save/cancel prompts.
    static void Close(TabInfo[] targets)
    {
        var queue=new Queue<TabInfo>(targets);
        void Next()
        {
            while(queue.TryDequeue(out var item))
            {
                if(item.Model.Root==null)continue;
                var header=ViewTabStrip.Find<LayoutDocumentTabItem>(item.Tab).FirstOrDefault();
                var command=header?.LayoutItem?.CloseCommand;
                if(command?.CanExecute(null)!=true)throw new InvalidOperationException("Revit не разрешает закрыть эту вкладку.");
                command.Execute(null);
                item.Tab.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,new Action(()=>
                {
                    if(item.Model.Root==null || !item.Tab.IsLoaded) Guard(Next);
                }));
                break;
            }
        }
        Next();
    }

    static void OpenSheets(UIApplication app)
    {
        var ui=app.ActiveUIDocument;
        var doc=ui.Document;
        var view=ui.ActiveView;
        var ids=new FilteredElementCollector(doc).OfClass(typeof(Viewport)).Cast<Viewport>()
            .Where(v=>v.ViewId==view.Id).Select(v=>v.SheetId).ToHashSet();
        if(view is ViewSchedule)
            foreach(var instance in new FilteredElementCollector(doc).OfClass(typeof(ScheduleSheetInstance)).Cast<ScheduleSheetInstance>())
                if(instance.ScheduleId==view.Id)ids.Add(instance.OwnerViewId);
        var sheets=ids.Select(doc.GetElement).OfType<ViewSheet>().OrderBy(s=>s.SheetNumber).ToArray();
        if(sheets.Length==0){TaskDialog.Show("Вкладки видов","Активный вид не размещён на листе.");return;}
        if(sheets.Length>1)
        {
            var dialog=new Window {Title="Открыть листы",Width=470,Height=360,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner};
            new WindowInteropHelper(dialog){Owner=app.MainWindowHandle};
            BotPlus.Shared.BotPlusTheme.Apply(dialog);
            var panel=new DockPanel {Margin=new Thickness(12)};
            var list=new ListBox {SelectionMode=SelectionMode.Extended,ItemsSource=sheets.Select(s=>s.SheetNumber+" — "+s.Name).ToArray(),SelectedIndex=0};
            var ok=new Button {Content="Открыть",IsDefault=true,Margin=new Thickness(0,8,0,0)};
            ok.Click+=(_,_)=>dialog.DialogResult=true;
            DockPanel.SetDock(ok,Dock.Bottom);
            panel.Children.Add(ok);panel.Children.Add(list);dialog.Content=panel;
            if(dialog.ShowDialog()!=true)return;
            sheets=sheets.Where((_,i)=>list.SelectedItems.Contains(list.Items[i])).ToArray();
        }
        foreach(View sheet in sheets)ui.ActiveView=sheet;
    }

    static void Guard(Action action)
    {
        try { action(); }
        catch(Exception error) { MessageBox.Show(error.Message,"Вкладки видов",MessageBoxButton.OK,MessageBoxImage.Warning); }
    }

    public string GetName()=>"BotPlus RT • Вкладки видов";
    public void Execute(UIApplication app)
    {
        var pending=job; job=null;
        if(pending!=null)Guard(()=>pending(app));
    }
}
