using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using BotPlus.Eom;
using DB = Autodesk.Revit.DB;
using ViewKey = BotPlus.RT.FilterViewKey<Autodesk.Revit.DB.Document>;

namespace BotPlus.RT;

public sealed class SystemFilterAvailable : IExternalCommandAvailability
{
    public bool IsCommandAvailable(UIApplication app,DB.CategorySet categories) =>
        SystemFilterService.Supported(app.ActiveUIDocument?.ActiveView);
}

[Autodesk.Revit.Attributes.Transaction(Autodesk.Revit.Attributes.TransactionMode.Manual)]
public sealed class SystemFilterCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data,ref string message,DB.ElementSet elements)
    {
        SystemFilterService.Open(data.Application);
        return Result.Succeeded;
    }
}

internal sealed class SystemFilterService : IExternalEventHandler
{
    static SystemFilterService? instance;
    readonly ExternalEvent request;
    readonly Dictionary<ViewKey, (SystemFilterIndex Index,SystemFilterModel State)> active=[];
    FloatingToolbar? bar;
    Button? funnel;
    SystemFilterWindow? dialog;
    SystemOverlay? overlay;
    SystemFilterIndex? index;
    SystemFilterModel? applied;
    ViewKey? current;
    (long Port,long View)? sheetTarget;
    enum Operation { Preview, Reset, Commit }
    Operation? pending;
    bool opening,dismissed,discover;
    SystemKey? zoom;
    long next;
    (int X,int Y)? viewport;


    // Keep tag commands independent of pending filter previews and commits.
    sealed class TagCommands : IExternalEventHandler, IDisposable
    {
        readonly ExternalEvent request;
        string? pendingId;

        internal TagCommands() => request=ExternalEvent.Create(this);
        internal void Queue(string id)
        {
            if (pendingId!=null) return;
            pendingId=id;
            if (request.Raise()!=ExternalEventRequest.Accepted) pendingId=null;
        }
        public string GetName() => "BotPlus RT · Марки";
        public void Execute(UIApplication app)
        {
            var id=pendingId;
            pendingId=null;
            if (id==null || !Supported(app.ActiveUIDocument?.ActiveView)) return;
            try
            {
                if (id==FreeTextTag.Id)
                    FreeTextTag.Start(app.ActiveUIDocument!);
                else if (app.ActiveUIDocument?.ActiveView is DB.ViewSheet)
                {
                    // Capture the viewport selection before any posted command can clear it.
                    string message="";
                    if (Tags.RevitApi.AutoTagCommand.Run(app,id=="BotPlusNormalizeTags",ref message)==Result.Failed)
                        TaskDialog.Show("Марки",message);
                }
                else if (RibbonNavigation.Current?.FindButton(id) is {} tool)
                    RibbonNavigation.PostButton(app,tool);
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException) { }
            catch (Exception error) { TaskDialog.Show("Марки",error.GetBaseException().Message); }
        }
        public void Dispose() => request.Dispose();
    }

    readonly TagCommands tagCommands=new();
    SystemFilterService() => request=ExternalEvent.Create(this);
    internal static void Attach(UIControlledApplication app)
    {
        instance=new();
        app.Idling+=instance.Idle;
        app.ViewActivated+=instance.Activated;
    }
    internal static void Detach(UIControlledApplication app)
    {
        if (instance==null) return;
        app.Idling-=instance.Idle;
        app.ViewActivated-=instance.Activated;
        instance.Clear();
        instance.tagCommands.Dispose();
        instance.request.Dispose();
        instance=null;
    }
    internal static bool Supported(DB.View? view) => view is { IsTemplate:false } && !view.Document.IsFamilyDocument &&
        (view is DB.ViewSheet { IsPlaceholder:false } || Filterable(view));

    static bool Filterable(DB.View view) => view is DB.ViewPlan or DB.View3D or DB.ViewSection &&
        !view.IsTemplate && view.CanUseTemporaryVisibilityModes();

    void Clear()
    {
        dialog?.Close(); RemoveBar();
        viewport=null; current=null; dismissed=false; opening=false;
    }
    void Activated(object? sender,ViewActivatedEventArgs args)
    {
        if (current is not { } key) return;
        if (args.CurrentActiveView is not { } v || !Supported(v)) { Clear(); return; }
        if (!key.Doc.IsValidObject || key!=new ViewKey(v.Document,v.Id.Value))
            dialog?.Close();
    }
    void Idle(object? sender,IdlingEventArgs args)
    {
        if (sender is not UIApplication app || Environment.TickCount64<next) return;
        next=Environment.TickCount64+100;
        try { Tick(app); }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine(ex);
            Log(ex);
            overlay?.Close(); overlay=null;
            dialog?.Report("Ошибка обновления вида — "+ex.Message);
            next=Environment.TickCount64+1200;
        }
    }

    static void Log(Exception ex)
    {
        try
        {
            var dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"BotPlus.RT");
            Directory.CreateDirectory(dir);
            var file=Path.Combine(dir,"system-filter.log");
            if (File.Exists(file) && new FileInfo(file).Length>1024*1024) return;
            File.AppendAllText(file,$"{DateTime.Now:O} {ex}{Environment.NewLine}");
        }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine(error); }
    }

    void Tick(UIApplication app)
    {
        var doc=app.ActiveUIDocument;
        var view=doc?.ActiveView;
        if (doc==null || view==null || !Supported(view))
        {
            if (current!=null) Clear();
            foreach (var old in active.Keys.Where(k=>!k.Doc.IsValidObject).ToList()) active.Remove(old);
            return;
        }
        var key=new ViewKey(view.Document,view.Id.Value);
        if (current is not { } previous || !previous.Doc.IsValidObject || previous!=key)
        {
            // Moving between model views only invalidates the view-specific dialog.
            // Keep the toolbar HWND alive and do not steal focus on each Idling callback.
            dialog?.Close();
            viewport=null; dismissed=false; current=key;
            foreach (var old in active.Keys.Where(k=>!k.Doc.IsValidObject).ToList()) active.Remove(old);
        }
        var filterView=view;
        DB.Viewport? port=null;
        if (view is DB.ViewSheet sheet && sheetTarget is {} target)
        {
            port=view.Document.GetElement(new DB.ElementId(target.Port)) as DB.Viewport;
            if (port==null || port.SheetId!=sheet.Id || port.ViewId.Value!=target.View ||
                view.Document.GetElement(port.ViewId) is not DB.View placed)
            {
                dialog?.Close();
                port=null;
            }
            else filterView=placed;
        }
        var filterKey=new ViewKey(view.Document,filterView.Id.Value);
        if (active.ContainsKey(filterKey) && !filterView.IsTemporaryHideIsolateActive())
        {
            active.Remove(filterKey);
            dialog?.Close();
        }
        if (dismissed && dialog==null) return;
        using var ui=doc.GetOpenUIViews().FirstOrDefault(u=>u.ViewId==view.Id);
        if (ui==null) { RemoveBar(); overlay?.Hide(); return; }
        if (!dismissed)
        {
            var r=ui.GetWindowRectangle();
            if (bar==null) CreateBar(app,r.Left,r.Top);
            else if (viewport!=(r.Left,r.Top)) bar.Move(r.Left,r.Top);
            viewport=(r.Left,r.Top);
            funnel!.Foreground=dialog!=null ? Brushes.DeepSkyBlue :
                active.ContainsKey(filterKey) ? Brushes.DarkOrange : Brushes.Gray;
        }
        if (dialog!=null && applied!=null && (view is not DB.ViewSheet || port!=null))
            overlay?.Update(view,ui,applied,port,filterView);
    }

    void RemoveBar()
    {
        bar?.Dispose();
        bar=null;
        funnel=null;
        viewport=null;
    }

    void CreateBar(UIApplication app,int left,int top)
    {
        funnel=new Button { Content=FloatingToolbarIcons.Draw("M2,3 H18 L12,10 V16 L8,18 V10 Z",20),
            ToolTip="Фильтр систем",Width=36,Height=30,Padding=new(2),HorizontalAlignment=HorizontalAlignment.Left };
        funnel.Click+=(_,_)=> { opening=true; request.Raise(); };
        var controls=new StackPanel { Orientation=Orientation.Horizontal, Children={ funnel } };
        var freeText=new Button {
            Content=FloatingToolbarIcons.Draw("M5,7 V4 H17 V7 M11,4 V13 M8,13 H14 M2,18 L6,15 H17",20),
            Width=36, Height=30, Margin=new(3,0,0,0), Padding=new(2),
            ToolTip="Свободный текст\nРазместить марку по нескольким категориям · "+FreeTextTag.TypeName
        };
        System.Windows.Automation.AutomationProperties.SetName(freeText,"Свободный текст");
        freeText.Click+=(_,_)=>tagCommands.Queue(FreeTextTag.Id);
        controls.Children.Add(freeText);
        foreach (var id in new[] { "BotPlusAutoTags", "BotPlusNormalizeTags" })
        {
            if (RibbonNavigation.Current?.FindButton(id) is not { } tool) continue;
            var button=new Button {
                Content=new Image { Source=tool.LargeImage ?? tool.Image, Width=22, Height=22 },
                Width=36, Height=30, Margin=new(3,0,0,0), Padding=new(2),
                ToolTip=tool.Title+Environment.NewLine+tool.Description
            };
            System.Windows.Automation.AutomationProperties.SetName(button,tool.Title);
            button.Click+=(_,_)=>tagCommands.Queue(id);
            controls.Children.Add(button);
        }
        bar=new FloatingToolbar(app.MainWindowHandle,FloatingToolbar.Context.View,controls,
            ()=>{ dismissed=true; RemoveBar(); },left,top);
    }
    internal static void Open(UIApplication app)
    {
        if (instance==null) return;
        instance.opening=true;
        instance.Execute(app);
    }
    public string GetName() => "BotPlus RT · Фильтр систем";

    public void Execute(UIApplication app)
    {
        bool open=opening;
        var operation=pending;
        bool reveal=discover;
        discover=false;
        var source=dialog;
        var target=zoom;
        opening=false; pending=null; zoom=null;
        try
        {
            var uidoc=app.ActiveUIDocument;
            if (uidoc?.ActiveView is not { } host || !Supported(host)) return;
            var hostKey=new ViewKey(host.Document,host.Id.Value);
            if (open)
            {
                dismissed=false;
                Tick(app);
                var selectedView=host;
                (long Port,long View)? selected=null;
                if (host is DB.ViewSheet sheet)
                {
                    var port=SheetTargets.FilterTarget(uidoc,sheet);
                    selected=(port.Id.Value,port.ViewId.Value);
                    selectedView=SheetTargets.Resolve(sheet,port.Id.Value,port.ViewId.Value);
                    if (!Filterable(selectedView))
                        throw new InvalidOperationException("Выберите экран плана, разреза, фасада или 3D-вида.");
                }
                if (selected!=sheetTarget) dialog?.Close();
                if (dialog==null) Show(app,selectedView,selected);
                else dialog.BringForward();
                return;
            }
            if (current!=hostKey || dialog==null || index==null || dialog!=source) return;
            var view=host;
            if (host is DB.ViewSheet owner)
            {
                if (sheetTarget is not {} binding) return;
                view=SheetTargets.Resolve(owner,binding.Port,binding.View);
            }
            var key=new ViewKey(view.Document,view.Id.Value);
            if (reveal)
            {
                bool hadPreview=active.ContainsKey(key);
                if (view.IsTemporaryHideIsolateActive()!=hadPreview)
                    throw new InvalidOperationException("Режим изоляции изменился. Откройте фильтр заново.");
                if (!index.Scanned)
                {
                    var expanded=SystemFilterIndex.Discover(view,hadPreview);
                    applied=expanded.Initial.WithChoices(applied!);
                    index=expanded;
                    if (hadPreview) active[key]=(index,applied);
                    var previewCorners=overlay?.SectionCorners;
                    overlay?.Close(); overlay=null;
                    if (dialog.CanLabel) overlay=new(app.MainWindowHandle,dialog,index) { SectionCorners=previewCorners };
                }
                dialog.ShowHidden(true,index.Initial);
            }
            if (operation is {} action)
            {
                bool own=active.ContainsKey(key);
                if (view.IsTemporaryHideIsolateActive()!=own)
                    throw new InvalidOperationException("Режим изоляции изменился. Откройте фильтр заново.");
                var model=dialog.Model.Copy();
                using var bounds=model.FitSectionBox && view is DB.View3D volume
                    ? SystemSectionBox.Calculate(volume,model) : null;
                if (action==Operation.Commit && model.FitSectionBox && bounds==null)
                    throw new InvalidOperationException("Для 3D-границ нет элементов. Выберите систему или снимите флажок.");
                bool filtered=Apply(view,model,own,action,bounds);
                if (action==Operation.Commit && filtered)
                {
                    active.Remove(key);
                    // The newly hidden elements no longer belong to the baseline of a fresh preview.
                    overlay?.Close(); overlay=null;
                    try
                    {
                        uidoc.RefreshActiveView();
                        index=new(view);
                        applied=index.Initial;
                        var refreshed=applied.Copy();
                        refreshed.FitSectionBox=model.FitSectionBox;
                        dialog.Reload(refreshed);
                        if (dialog.CanLabel) overlay=new(app.MainWindowHandle,dialog,index);
                        dialog.Report(model.FitSectionBox ? "Фильтр и 3D-границы применены. Отмена — Ctrl+Z в Revit." :
                            "Настройки применены к виду. Отмена — Ctrl+Z в Revit.");
                    }
                    catch (Exception refreshError)
                    {
                        dialog.Close();
                        throw new InvalidOperationException("Настройки сохранены. Откройте фильтр заново для обновления списка.",refreshError);
                    }
                }
                else
                {
                    if (filtered) active[key]=(index,model.WithoutPendingRestore()); else active.Remove(key);
                    applied=model;
                    if (overlay!=null) overlay.SectionCorners=bounds==null ? null : SystemSectionBox.Corners(bounds);
                    if (sheetTarget!=null) uidoc.RefreshActiveView();
                    dialog.Report(model.FitSectionBox && bounds==null ? "Для 3D-границ нет элементов." :
                        model.FitSectionBox ? "Нажмите «Применить», чтобы сохранить фильтр и 3D-границы." :
                        model.Restore.Count>0 ? "Для восстановления отмеченных систем нажмите «Применить»." :
                        filtered ? "Предпросмотр. Нажмите «Применить» для сохранения на виде." :
                        action==Operation.Commit ? "Нет изменений для сохранения" : "Предпросмотр сброшен");
                }
            }
            if (target is {} k)
            {
                var ids=index.Initial.Members.Where(m=>m.Keys.Contains(k) && applied!.Visible(m)).Select(m=>new DB.ElementId(m.Id)).ToList();
                if (ids.Count>0 && sheetTarget is {} bound &&
                    host.Document.GetElement(new DB.ElementId(bound.Port)) is DB.Viewport vp)
                {
                    using var sheetUi=uidoc.GetOpenUIViews().FirstOrDefault(u=>u.ViewId==host.Id);
                    using var box=vp.GetBoxOutline();
                    sheetUi?.ZoomAndCenterRectangle(box.MinimumPoint,box.MaximumPoint);
                }
                else if (ids.Count>0) uidoc.ShowElements(ids);
                else dialog.Report("Сначала включите систему");
            }
            Tick(app);
        }
        catch (Exception ex)
        {
            Log(ex);
            if (dialog!=null) dialog.Report(ex.Message);
            else TaskDialog.Show("Фильтр систем",ex.Message);
        }
        finally
        {
            if (operation==Operation.Commit && dialog!=null) dialog.IsEnabled=true;
        }
    }

    void Show(UIApplication app,DB.View view,(long Port,long View)? selected)
    {
        var key=new ViewKey(view.Document,view.Id.Value);
        if (active.TryGetValue(key,out var session))
        {
            index=session.Index; applied=session.State;
        }
        else
        {
            if (view.IsTemporaryHideIsolateActive())
                throw new InvalidOperationException("На виде уже есть временное скрытие или изоляция. Завершите этот режим перед включением фильтра.");
            index=new(view); applied=index.Initial;
        }
        void Queue(Operation action)
        {
            if (pending==Operation.Commit || dialog==null) return;
            pending=action;
            if (request.Raise() is not (ExternalEventRequest.Accepted or ExternalEventRequest.Pending))
            {
                pending=null;
                dialog.Report("Revit занят. Повторите действие.");
                return;
            }
            if (action==Operation.Commit) dialog.IsEnabled=false;
        }
        dialog=new(applied.Copy(),()=>Queue(Operation.Preview),()=>Queue(Operation.Reset),()=>Queue(Operation.Commit),view is DB.View3D);
        dialog.Discover=()=>
        {
            discover=true;
            if (request.Raise() is not (ExternalEventRequest.Accepted or ExternalEventRequest.Pending))
            {
                discover=false;
                dialog.Report("Revit занят. Повторите действие.");
            }
        };
        sheetTarget=selected;
        if (selected!=null) dialog.Title="Фильтр систем · "+view.Name;
        dialog.Zoom=k=>{ zoom=k; request.Raise(); };
        dialog.Closed+=(_,_)=>{
            overlay?.Close(); overlay=null; dialog=null;
            discover=false; sheetTarget=null; index=null; applied=null; pending=null; zoom=null;
        };
        dialog.Show();
        if (view is DB.View3D { IsPerspective:true }) dialog.DisableLabels("В перспективе выноски недоступны");
        else
        {
            overlay=new(app.MainWindowHandle,dialog,index);
            if (applied.FitSectionBox && view is DB.View3D volume)
            {
                using var box=SystemSectionBox.Calculate(volume,applied);
                if (box!=null) overlay.SectionCorners=SystemSectionBox.Corners(box);
            }
        }

    }

    static bool Apply(DB.View view,SystemFilterModel model,bool own,Operation action,DB.BoundingBoxXYZ? bounds)
    {
        bool clear=action==Operation.Reset;
        var doc=view.Document;
        var hide=new List<DB.ElementId>();
        var show=new List<DB.ElementId>();
        var restore=new List<DB.ElementId>();
        if (!clear)
        foreach (var member in model.Members)
        {
            var id=new DB.ElementId(member.Id);
            if (member.Hidden)
            {
                // A preview never changes permanent visibility. Only explicit selections can restore it.
                if (action==Operation.Commit && model.Visible(member) && doc.GetElement(id) is {} hidden)
                {
                    if (hidden.IsHidden(view)) restore.Add(id);
                    if (!model.Background) show.Add(id);
                }
                continue;
            }
            if (model.Background && model.Visible(member)) continue;
            if (doc.GetElement(id) is not {} element) continue;
            if (model.Visible(member)) show.Add(id);
            else if (element.CanBeHidden(view)) hide.Add(id);
        }
        bool isolate=!clear && !model.Background;
        if (isolate && show.Count==0 && action==Operation.Preview && model.Restore.Count>0) isolate=false;
        if (isolate && show.Count==0)
            throw new InvalidOperationException("Для изоляции выберите хотя бы один видимый элемент или включите фон.");
        bool filtered=isolate || hide.Count!=0;
        bool fit=action==Operation.Commit && bounds!=null && view is DB.View3D;
        if (!own && !filtered && restore.Count==0 && !fit) return false;
        using var tx=new DB.Transaction(doc,action==Operation.Commit ? "BotPlus RT · Применить настройки к виду" : "BotPlus RT · Предпросмотр систем");
        tx.Start();
        if (own)
        {
            view.DisableTemporaryViewMode(DB.TemporaryViewMode.TemporaryHideIsolate);
            if (filtered) doc.Regenerate();
        }
        if (restore.Count>0)
        {
            view.UnhideElements(restore);
            if (filtered) doc.Regenerate();
        }
        if (isolate) view.IsolateElementsTemporary(show);
        else if (filtered) view.HideElementsTemporary(hide);
        if (filtered && action==Operation.Commit)
        {
            doc.Regenerate();
            if (!view.IsTemporaryHideIsolateActive())
                throw new InvalidOperationException("Revit не включил предпросмотр. Изменения не сохранены.");
            view.ConvertTemporaryHideIsolateToPermanent();
            if (view.IsTemporaryHideIsolateActive())
                view.DisableTemporaryViewMode(DB.TemporaryViewMode.TemporaryHideIsolate);
        }
        if (fit && view is DB.View3D volume)
        {
            volume.SetSectionBox(bounds!);
            volume.IsSectionBoxActive=true;
        }
        if (tx.Commit()!=DB.TransactionStatus.Committed)
            throw new InvalidOperationException("Revit не применил фильтр.");
        return filtered || restore.Count>0 || fit;
    }
}
