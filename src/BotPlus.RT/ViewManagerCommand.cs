using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace BotPlus.RT;

[Transaction(TransactionMode.Manual)]
public sealed class ViewManagerCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        try
        {
            var ui = data.Application.ActiveUIDocument;
            if (ui == null || ui.Document.IsFamilyDocument) return Result.Cancelled;
            var doc = ui.Document;
            var filters = new FilteredElementCollector(doc).OfClass(typeof(FilterElement)).Cast<FilterElement>()
                .Where(f => f is ParameterFilterElement or SelectionFilterElement)
                .OrderBy(f => f.Name).ToDictionary(f => f.Id.Value, f => f.Name);
            var sheets = new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>()
                .Where(s => !s.IsPlaceholder).ToDictionary(s => s.Id.Value, s => s.SheetNumber);
            var placements = new FilteredElementCollector(doc).OfClass(typeof(Viewport)).Cast<Viewport>()
                .Select(v => (View: v.ViewId.Value, Sheet: v.SheetId.Value))
                .Concat(new FilteredElementCollector(doc).OfClass(typeof(ScheduleSheetInstance)).Cast<ScheduleSheetInstance>()
                    .Where(s => !s.IsTitleblockRevisionSchedule).Select(s => (View: s.ScheduleId.Value, Sheet: s.OwnerViewId.Value)))
                .Where(p => sheets.ContainsKey(p.Sheet)).ToLookup(p => p.View, p => sheets[p.Sheet]);

            var rows = new List<ViewManagerRow>();
            var controlled = new Dictionary<long, bool>();
            var graphics = new ElementId(BuiltInParameter.VIS_GRAPHICS_FILTERS);
            foreach (View view in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
            {
                if (view.IsTemplate || view is ViewSheet or ViewSchedule { IsTitleblockRevisionSchedule: true } ||
                    view.ViewType is ViewType.Internal or ViewType.Undefined or ViewType.ProjectBrowser or ViewType.SystemBrowser ||
                    !view.CanBePrinted && view.ViewType != ViewType.ThreeD) continue;
                var template = doc.GetElement(view.ViewTemplateId) as View;
                if (template != null && !controlled.ContainsKey(template.Id.Value))
                    controlled[template.Id.Value] = template.GetTemplateParameterIds().Contains(graphics)
                        && !template.GetNonControlledTemplateParameterIds().Contains(graphics);
                bool allowed = view.AreGraphicsOverridesAllowed();
                string restriction = !allowed ? "Недоступны" :
                    template != null && controlled[template.Id.Value] ? "Заданы шаблоном" :
                    view.GetPrimaryViewId() != ElementId.InvalidElementId ? "См. основной вид" : "";
                var row = new ViewManagerRow(view.Id.Value, view.Name,
                    doc.GetElement(view.GetTypeId())?.Name ?? view.ViewType.ToString(),
                    view.GenLevel?.Name ?? "Без уровня", template?.Name ?? "Без шаблона",
                    string.Join(", ", placements[view.Id.Value].Distinct().Order()), restriction, filters);
                if (allowed) row.Assigned.UnionWith(view.GetFilters().Select(id => id.Value).Where(filters.ContainsKey));
                rows.Add(row);
            }
            var window = new ViewManagerWindow(doc.Title, rows.OrderBy(r => r.Kind).ThenBy(r => r.Name).ToList(),
                filters, ui.ActiveView.Id.Value, changes => Apply(doc, changes));
            new WindowInteropHelper(window) { Owner = data.Application.MainWindowHandle };
            if (window.ShowDialog() != true) return Result.Cancelled;
            if (window.OpenId is long id && id != ui.ActiveView.Id.Value)
                ui.RequestViewChange((View)doc.GetElement(new ElementId(id)));
            return Result.Succeeded;
        }
        catch (Exception ex) { message = ex.Message; return Result.Failed; }
    }

    static void Apply(Document doc, List<ViewManagerRow> changes)
    {
        if (changes.Count == 0) return;
        var modes = new[] { ViewDuplicateOption.Duplicate, ViewDuplicateOption.WithDetailing, ViewDuplicateOption.AsDependent };
        foreach (var row in changes)
        {
            var view = (View)doc.GetElement(new ElementId(row.Id));
            if (row.CopyMode >= 0 && !view.CanViewBeDuplicated(modes[row.CopyMode]))
                throw new InvalidOperationException($"«{row.Original}» не поддерживает выбранный способ дублирования.");
            if (row.Changes.Count > 0 && view.GetDependentViewIds().Count > 0 &&
                System.Windows.MessageBox.Show($"Фильтры «{row.Original}» могут измениться и на зависимых видах. Продолжить?",
                    "Менеджер видов", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question,
                    System.Windows.MessageBoxResult.No) != System.Windows.MessageBoxResult.Yes)
                throw new InvalidOperationException("Изменения отменены.");
        }
        using var tx = new Transaction(doc, "BotPlus • Менеджер видов");
        tx.Start();
        var renamed = changes.Where(r => r.Name.Trim() != r.Original).ToList();
        View Resolve(ViewManagerRow r) => (View)doc.GetElement(new ElementId(r.Id));
        foreach (var row in renamed) Resolve(row).Name = "BP_" + Guid.NewGuid().ToString("N");
        foreach (var row in changes)
        {
            try
            {
                var view = Resolve(row);
                if (row.Name.Trim() != row.Original) view.Name = row.Name.Trim();
                foreach (var (key, add) in row.Changes)
                {
                    var filter = new ElementId(key);
                    if (add) view.AddFilter(filter);
                    else view.RemoveFilter(filter);
                }
            }
            catch (Exception ex) { throw new InvalidOperationException($"«{row.Original}» — {ex.Message}", ex); }
        }
        foreach (var row in changes.Where(r => r.CopyMode >= 0))
            Resolve(row).Duplicate(modes[row.CopyMode]);
        if (tx.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit не применил изменения.");
    }
}
