using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace BotPlus.RT;

[Transaction(TransactionMode.Manual)]
public sealed class ViewportTitleCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        var ui = data.Application.ActiveUIDocument;
        if (ui?.ActiveView is not ViewSheet sheet)
        {
            TaskDialog.Show(ViewportTitles.Title, "Откройте лист и завершите редактирование вида.");
            return Result.Cancelled;
        }
        var ids = ui.Selection.GetElementIds();
        if (ids.Count == 0)
        {
            var dialog = new TaskDialog(ViewportTitles.Title)
            {
                MainInstruction = "Заголовки видовых экранов",
                MainContent = "Тип «Заголовок на листе», по центру на 5 мм выше вида. Для отдельных экранов выделите их перед запуском.",
                CommonButtons = TaskDialogCommonButtons.Cancel
            };
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Оформить все видовые экраны текущего листа");
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2,
                (ViewportTitles.Enabled ? "Выключить" : "Включить") + " автооформление новых экранов до перезапуска Revit");
            switch (dialog.Show())
            {
                case TaskDialogResult.CommandLink2:
                    ViewportTitles.Enabled = !ViewportTitles.Enabled;
                    return Result.Succeeded;
                case TaskDialogResult.CommandLink1: ids = sheet.GetAllViewports(); break;
                default: return Result.Cancelled;
            }
        }
        try
        {
            var screens = ids.Select(ui.Document.GetElement).OfType<Viewport>().Where(v => v.SheetId == sheet.Id).ToList();
            string? issue = ViewportTitles.Apply(ui.Document, screens);
            if (issue != null) TaskDialog.Show(ViewportTitles.Title, issue);
            return Result.Succeeded;
        }
        catch (Exception error) { message = error.Message; return Result.Failed; }
    }
}

internal static class ViewportTitles
{
    internal const string Title = "Заголовок сверху";
    const string TypeName = "Заголовок на листе";
    internal static bool Enabled = true;
    static Document? pendingDoc;
    static readonly HashSet<ElementId> pending = [];

    internal static void Attach(UIControlledApplication app)
    {
        Enabled = true;
        app.ControlledApplication.DocumentChanged += Changed;
        app.Idling += Idle;
    }

    internal static void Detach(UIControlledApplication app)
    {
        app.ControlledApplication.DocumentChanged -= Changed;
        app.Idling -= Idle;
        Clear();
    }

    static void Clear()
    {
        pending.Clear();
        pendingDoc = null;
    }

    // DocumentChanged is read-only. Defer writes until placement is complete.
    static void Changed(object? sender, DocumentChangedEventArgs args)
    {
        try
        {
            if (!Enabled) return;
            var doc = args.GetDocument();
            if (args.Operation != UndoOperation.TransactionCommitted)
            {
                if (doc == pendingDoc) Clear();
                return;
            }
            if (doc.IsFamilyDocument || doc.ActiveView is not ViewSheet sheet) return;
            using var filter = new ElementClassFilter(typeof(Viewport));
            foreach (var id in args.GetAddedElementIds(filter))
            {
                if (doc.GetElement(id) is not Viewport vp || vp.SheetId != sheet.Id) continue;
                if (pendingDoc != doc) Clear();
                pendingDoc = doc;
                pending.Add(id);
            }
        }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
    }

    static void Idle(object? sender, IdlingEventArgs args)
    {
        if (pendingDoc is not { } doc) return;
        try
        {
            if (!Enabled || !doc.IsValidObject || sender is not UIApplication app ||
                app.ActiveUIDocument?.Document != doc || doc.ActiveView is not ViewSheet sheet || doc.IsReadOnly)
            { Clear(); return; }
            if (doc.IsModifiable) return;
            var screens = pending.Select(doc.GetElement).OfType<Viewport>().Where(v => v.SheetId == sheet.Id).ToList();
            Clear();
            if (Apply(doc, screens) is string issue) System.Diagnostics.Trace.WriteLine(issue);
        }
        catch (Exception ex) { Clear(); System.Diagnostics.Trace.WriteLine(ex); }
    }

    internal static string? Apply(Document doc, List<Viewport> screens)
    {
        if (screens.Count == 0) return "На листе или в выделении нет видовых экранов.";
        var type = screens[0].GetValidTypes().FirstOrDefault(id => doc.GetElement(id)?.Name == TypeName);
        if (type == null) return $"В проекте нет типа видового экрана «{TypeName}».";
        using var tx = new Transaction(doc, Title);
        tx.Start();
        int skipped = 0;
        string? reason = null;
        foreach (var screen in screens)
        {
            using var sub = new SubTransaction(doc);
            sub.Start();
            try
            {
                if (screen.Pinned) throw new InvalidOperationException("Экран закреплён.");
                if (screen.GetTypeId() != type)
                {
                    screen.ChangeTypeId(type);
                    doc.Regenerate();
                }
                Position(screen);
                if (sub.Commit() != TransactionStatus.Committed) skipped++;
            }
            catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
            catch (Exception ex)
            {
                if (sub.GetStatus() == TransactionStatus.Started) sub.RollBack();
                skipped++;
                reason ??= ex.Message;
            }
        }
        if (skipped == screens.Count) tx.RollBack();
        else if (tx.Commit() != TransactionStatus.Committed) return "Revit не сохранил изменения заголовков.";
        return skipped == 0 ? null : $"Пропущено {skipped} из {screens.Count}. {reason}";
    }

    static void Position(Viewport vp)
    {
        using var box = vp.GetBoxOutline();
        double x = (box.MinimumPoint.X + box.MaximumPoint.X) / 2;
        double y = box.MaximumPoint.Y + 5 / 304.8;
        for (int pass = 0; pass <= 2; pass++)
        {
            using var label = vp.GetLabelOutline();
            if (label.IsEmpty) throw new InvalidOperationException("Заголовок не отображается.");
            double dx = x - (label.MinimumPoint.X + label.MaximumPoint.X) / 2;
            double dy = y - label.MinimumPoint.Y;
            if (Math.Max(Math.Abs(dx), Math.Abs(dy)) < 0.05 / 304.8) return;
            if (pass == 2) break;
            vp.LabelOffset += vp.Rotation switch
            {
                ViewportRotation.Clockwise => new XYZ(-dy, dx, 0),
                ViewportRotation.Counterclockwise => new XYZ(dy, -dx, 0),
                _ => new XYZ(dx, dy, 0)
            };
            vp.Document.Regenerate();
        }
        throw new InvalidOperationException("Не удалось выровнять заголовок.");
    }
}
