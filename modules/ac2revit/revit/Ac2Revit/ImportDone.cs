using Autodesk.Revit.UI;
using System.Diagnostics;

namespace Ac2Revit;

/// <summary>Small closing dialog of an import: «Импорт завершён» with «ОК» and «Открыть лог».</summary>
public static class ImportDone
{
    public static void Show(string? logPath, string? fallbackReport = null, Outcome? wallGeometry = null, Outcome? hatches = null, Outcome? roof = null)
    {
        var dialog = new TaskDialog("BotPlus RT") { MainInstruction = "Импорт завершён", CommonButtons = TaskDialogCommonButtons.Ok, DefaultButton = TaskDialogResult.Ok };
        if (wallGeometry != null)
        {
            dialog.MainContent = wallGeometry.Message;
            if (wallGeometry.Status == "partial") dialog.MainInstruction = "Импорт завершён с расхождениями или непроверенными стенами";
        }
        if(hatches!=null || roof!=null)
        {
            dialog.MainContent=string.Join("\n\n",new[]{wallGeometry?.Message,hatches?.Message,roof?.Message}.Where(t=>!string.IsNullOrWhiteSpace(t)));
            if(hatches?.Status=="partial" && wallGeometry?.Status!="partial")
                dialog.MainInstruction="Импорт завершён с ограничениями переноса штриховок";
        }
        string? target = logPath != null && File.Exists(logPath) ? logPath : fallbackReport != null && File.Exists(fallbackReport) ? fallbackReport : null;
        if (target != null) dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Открыть лог");
        if (dialog.Show() == TaskDialogResult.CommandLink1 && target != null)
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
            catch (Exception) { /* The log is next to the model; failing to open it must not fail the import. */ }
        }
    }

    /// <summary>The per-save log written beside the RVT, or null when the model has no path yet.</summary>
    public static string? LogBeside(string modelPath) => string.IsNullOrEmpty(modelPath) ? null : Path.ChangeExtension(modelPath, ".botplus-import.log");
}
