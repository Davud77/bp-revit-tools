using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

namespace BotPlus.RT;

[Transaction(TransactionMode.Manual)]
public sealed class CopyFromProjectCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) =>
        CopyCommands.Run(data.Application, fromLink: false, ref message);
}

[Transaction(TransactionMode.Manual)]
public sealed class CopyFromLinkCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) =>
        CopyCommands.Run(data.Application, fromLink: true, ref message);
}

internal sealed record CopySource(Document Document, string Label, RevitLinkInstance? Link = null)
{
    public override string ToString() => Label;
    public string Details => string.IsNullOrWhiteSpace(Document.PathName) ? Label : Label + "\n" + Document.PathName;
}

internal static class CopyCommands
{
    internal static Result Run(UIApplication app, bool fromLink, ref string message)
    {
        var title = fromLink ? "Копировать из связи" : "Копировать из проекта";
        if (app.ActiveUIDocument is not { Document.IsFamilyDocument: false } ui)
        {
            TaskDialog.Show(title, "Откройте проект Revit.");
            return Result.Cancelled;
        }

        try
        {
            var projects = app.Application.Documents.Cast<Document>()
                .Where(doc => !doc.IsLinked && !doc.IsFamilyDocument)
                .OrderBy(doc => doc.Title)
                .Select(doc => new CopySource(doc, ProjectLabel(doc, ui.Document))).ToList();
            var destinations = projects.Where(project => !project.Document.IsReadOnly).ToList();
            var sources = fromLink
                ? new FilteredElementCollector(ui.Document).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>()
                    .Select(link => (Link: link, Document: link.GetLinkDocument()))
                    .Where(item => item.Document != null)
                    .OrderBy(item => item.Link.Name)
                    .Select(item => new CopySource(item.Document!, $"{item.Document!.Title} · ID {item.Link.Id}", item.Link)).ToList()
                : projects;
            if (fromLink) destinations.RemoveAll(project => !project.Document.Equals(ui.Document));
            if (sources.Count == 0 || destinations.Count == 0 || (!fromLink && projects.Count < 2))
            {
                TaskDialog.Show(title, fromLink
                    ? "Нужны текущий проект с правом записи и хотя бы одна загруженная связь RVT."
                    : "Откройте в этом сеансе Revit два проекта. Для проекта назначения требуется право записи.");
                return Result.Cancelled;
            }

            var dialog = new CopyWindow(app.MainWindowHandle, title, sources, destinations, ui.Document, fromLink);
            while (dialog.Show())
            {
                var source = dialog.Source!;
                if (dialog.PickRequested)
                {
                    try
                    {
                        var picked = ui.Selection.PickObjects(ObjectType.LinkedElement, new LinkedFilter(source),
                            "Выберите элементы указанной связи и нажмите «Готово». Esc — отмена.");
                        dialog.SetPicked(picked.Select(reference => reference.LinkedElementId).Distinct().ToArray());
                    }
                    catch (Autodesk.Revit.Exceptions.OperationCanceledException) { }
                    continue;
                }
                if (dialog.Monitor)
                    return StartMonitoring(ui, source.Link!, title);

                var outcome = ElementCopy.Transfer(source, dialog.Destination!.Document, dialog.SelectedIds());
                TaskDialog.Show(title, $"Выбрано элементов: {outcome.Requested}. Создано элементов с учётом зависимостей: {outcome.Created}."
                    + (outcome.DuplicateTypes ? "\nДля совпадающих имён использованы типы проекта назначения." : ""));
                return Result.Succeeded;
            }
            return Result.Cancelled;
        }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
        catch (Exception error)
        {
            message = error.GetBaseException().Message;
            return Result.Failed;
        }
    }

    static string ProjectLabel(Document doc, Document active)
    {
        var label = doc.Title;
        return doc.Equals(active) ? label + " (текущий)" : label;
    }

    static Result StartMonitoring(UIDocument ui, RevitLinkInstance link, string title)
    {
        // The public API can query monitoring relationships. Native Copy/Monitor creates them.
        var app = ui.Application;
        var command = RevitCommandId.LookupPostableCommandId(PostableCommand.CopyMonitorSelectLink);
        if (!app.CanPostCommand(command))
        {
            TaskDialog.Show(title, "Штатный режим мониторинга недоступен на текущем виде. Откройте рабочий план.");
            return Result.Cancelled;
        }
        var previous = ui.Selection.GetElementIds();
        ui.Selection.SetElementIds([link.Id]);
        try { app.PostCommand(command); }
        catch
        {
            ui.Selection.SetElementIds(previous);
            throw;
        }
        return Result.Succeeded;
    }

    sealed class LinkedFilter(CopySource source) : ISelectionFilter
    {
        public bool AllowElement(Element element) => element.Id == source.Link!.Id;

        public bool AllowReference(Reference reference, XYZ point) =>
            reference.ElementId == source.Link!.Id &&
            ElementCopy.CanOffer(source.Document.GetElement(reference.LinkedElementId));
    }
}
