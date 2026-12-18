using System.Diagnostics;
using System.IO;
using TaskDialog = Autodesk.Revit.UI.TaskDialog;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BotPlus.Shared;
using HeatLossViewer.Export;

namespace HeatLossViewer;

[Transaction(TransactionMode.ReadOnly)]
public class ExportViewCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var doc = commandData.Application.ActiveUIDocument?.Document;
        if (doc is null) return Result.Cancelled;
        try
        {
            var building = new RevitRoomExtractor().Extract(doc);
            if (building.Rooms.Count == 0)
            {
                new TaskDialog("Выгрузка 3D")
                {
                    MainInstruction = "Нет помещений с площадью и пригодным контуром.",
                    ExpandedContent = string.Join("\n", building.Warnings)
                }.Show();
                return Result.Cancelled;
            }
            string suffix = Guid.NewGuid().ToString("N")[..8];
            string folder = $"{OutputPaths.ProjectName(building.ProjectName)} — {building.ExportedAt:yyyy-MM-dd HH-mm-ss} — {suffix}";
            var paths = new BuildingExportWriter().Write(building, Path.Combine(OutputPaths.DirectoryFor("ОВ"), folder));
            try { Process.Start(new ProcessStartInfo(paths.Html) { UseShellExecute = true }); }
            catch (Exception ex)
            {
                new TaskDialog("Выгрузка 3D")
                {
                    MainInstruction = "Файлы сохранены. Откройте HTML вручную.",
                    MainContent = paths.Html,
                    ExpandedContent = ex.Message
                }.Show();
                return Result.Succeeded;
            }
            if (building.Warnings.Count > 0)
                new TaskDialog("Выгрузка 3D")
                {
                    MainInstruction = $"Помещений в выгрузке — {building.Rooms.Count}",
                    MainContent = $"Замечания ({building.Warnings.Count}) — на вкладке «Логи» в просмотрщике."
                }.Show();
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            message = $"Не удалось экспортировать помещения: {ex.Message}";
            return Result.Failed;
        }
    }
}
