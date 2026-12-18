using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace BotPlus.RT;

internal sealed class QuickSelection : IExternalEventHandler
{
    static QuickSelection? instance;
    readonly ExternalEvent request;
    SelectionBar? bar;
    Document? document;
    HashSet<long> current = [];
    SelectionFilters? filters;
    bool dirty = true;
    bool pending;

    QuickSelection() => request = ExternalEvent.Create(this);

    internal static void Attach(UIControlledApplication app)
    {
        instance = new();
        app.SelectionChanged += instance.Changed;
        app.ViewActivated += instance.Activated;
        app.Idling += instance.Idle;
    }

    internal static void Detach(UIControlledApplication app)
    {
        if (instance == null) return;
        app.SelectionChanged -= instance.Changed;
        app.ViewActivated -= instance.Activated;
        app.Idling -= instance.Idle;
        instance.bar?.Dispose();
        instance.request.Dispose();
        instance = null;
    }

    void Changed(object? sender, SelectionChangedEventArgs args) => dirty = true;
    void Activated(object? sender, ViewActivatedEventArgs args) => dirty = true;

    void Idle(object? sender, IdlingEventArgs args)
    {
        if (sender is not UIApplication ui) return;
        try
        {
            if (pending) Execute(ui);
            else if (dirty || document?.IsValidObject == false) Sync(ui);
        }
        catch (Exception error) { Fail(error); }
    }

    void Sync(UIApplication ui)
    {
        dirty = false;
        var active = ui.ActiveUIDocument;
        var ids = active?.Selection.GetElementIds().Select(id => id.Value).ToHashSet() ?? [];
        if (Equals(document, active?.Document) && current.SetEquals(ids)) return;

        document = active?.Document;
        current = ids;
        filters = null;
        pending = false;
        bar?.Clear();
        if (ids.Count < 2) return;
        bar ??= new SelectionBar(ui.MainWindowHandle, Queue);
        // Prepare common selections before the first click. For large selections
        // read only on demand, with an already visible loading indicator.
        if (ids.Count <= 1000) filters = Read(active!.Document);
        bar.Display(filters, ids.Count);
    }

    SelectionFilters Read(Document doc) =>
        new(current.Select(id => SelectionReader.Read(doc, new ElementId(id))).ToArray());

    void Queue()
    {
        if (pending) return;
        pending = true;
        // Idling also drains pending work if Revit defers or rejects Raise.
        request.Raise();
    }

    public void Execute(UIApplication ui)
    {
        if (!pending) return;
        try
        {
            Sync(ui);
            if (!pending || document == null || bar == null) return;
            pending = false;
            if (filters == null)
            {
                filters = Read(document);
                bar.Loaded(filters);
                return;
            }
            var result = filters.Result().Select(id => new ElementId(id)).Where(id => document.GetElement(id) != null).ToList();
            if (!current.SetEquals(result.Select(id => id.Value)))
            {
                ui.ActiveUIDocument.Selection.SetElementIds(result);
                current = result.Select(id => id.Value).ToHashSet();
                dirty = true;
            }
            bar.Display(filters, current.Count);
        }
        catch (Exception error) { Fail(error); }
    }

    void Fail(Exception error)
    {
        System.Diagnostics.Trace.WriteLine(error);
        document = null;
        current.Clear();
        filters = null;
        pending = dirty = false;
        bar?.Clear();
    }

    public string GetName() => "BotPlus RT • Фильтр выделения";
}
