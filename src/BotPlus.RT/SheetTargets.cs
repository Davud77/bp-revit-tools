using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace BotPlus.RT;

internal static class SheetTargets
{
    internal static List<Viewport> Selected(UIDocument ui, ViewSheet sheet) =>
        ui.Selection.GetElementIds().Select(id => ui.Document.GetElement(id)).OfType<Viewport>()
            .Where(p => p.SheetId == sheet.Id).OrderBy(p => p.Id.Value).ToList();

    internal static Viewport FilterTarget(UIDocument ui, ViewSheet sheet)
    {
        var selected=Selected(ui,sheet);
        if (selected.Count!=1)
            throw new InvalidOperationException("Для фильтра систем выделите один видовой экран на текущем листе.");
        return selected[0];
    }

    internal static View Resolve(ViewSheet sheet, long viewportId, long viewId)
    {
        if (sheet.Document.GetElement(new ElementId(viewportId)) is not Viewport port ||
            port.SheetId!=sheet.Id || port.ViewId.Value!=viewId ||
            sheet.Document.GetElement(port.ViewId) is not View view)
            throw new InvalidOperationException("Видовой экран удалён или заменён. Откройте фильтр заново.");
        return view;
    }
}
