using System.Windows.Interop;
using BotPlus.RT.Tags.Core.Services;
using BotPlus.RT.Tags.UI.ViewModels;
using BotPlus.RT.Tags.UI.Views;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace BotPlus.RT.Tags.RevitApi;

[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public sealed class NormalizeTagsCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
        AutoTagCommand.Run(commandData, true, ref message);
}

[Transaction(TransactionMode.Manual)]
public sealed class AutoTagCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
        Run(commandData, false, ref message);

    internal static Result Run(ExternalCommandData commandData, bool normalize, ref string message)
    {
        var uiApp = commandData.Application;
        var uiDoc = uiApp.ActiveUIDocument;
        if (uiDoc == null)
        {
            message = "Откройте проект Revit перед запуском плагина.";
            return Result.Failed;
        }

        var doc = uiDoc.Document;
        var activeView = uiDoc.ActiveView;
        var selectedViews = GetSelectedViewsFromBrowser(uiDoc);

        if (normalize)
        {
            if (activeView == null) return Result.Cancelled;
            var selected = uiDoc.Selection.GetElementIds()
                .Where(id => doc.GetElement(id) is IndependentTag { HasLeader: true } tag && tag.OwnerViewId == activeView.Id)
                .Select(id => id.Value).ToHashSet();
            var dialog = new NormalizationWindow(activeView.Name, selected.Count, selectedViews.Count);
            SetOwnerToRevit(dialog, uiApp.MainWindowHandle);
            if (dialog.ShowDialog() != true) return Result.Cancelled;

            var scope = dialog.SelectedScope;
            var views = scope == NormalizationScope.BrowserViews ? selectedViews : new List<View> { activeView };
            var progress = new ProgressWindow { Title = dialog.Title };
            SetOwnerToRevit(progress, uiApp.MainWindowHandle);
            progress.Show();
            string summary;
            try
            {
                summary = new ExistingTagNormalizer().Run(doc, views,
                    scope == NormalizationScope.Selection ? selected : null, progress, dialog.ResizeShelves, dialog.AlignElbows, dialog.CompactLayout);
            }
            finally
            {
                progress.Hide();
                progress.Close();
            }
            TaskDialog.Show(dialog.Title, summary);
            return Result.Succeeded;
        }

        if (PlacementHandler.Activate(doc)) return Result.Succeeded;
        var serializer = new ProfileSerializer();
        var store = serializer.LoadOrCreateDefault();

        // Collect tag families available in current document for dropdown hints in UI
        var availableTagFamilies = new FilteredElementCollector(doc)
            .OfClass(typeof(FamilySymbol))
            .Cast<FamilySymbol>()
            .Where(fs => fs.Category?.IsTagCategory == true && !string.IsNullOrWhiteSpace(fs.FamilyName))
            .GroupBy(fs => fs.FamilyName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(fs => fs.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n).ToArray(),
                StringComparer.OrdinalIgnoreCase);

        var mainVm = new MainViewModel(
            store,
            serializer,
            activeView?.Name ?? "—",
            selectedViews.Count,
            availableTagFamilies);

        var mainWindow = new MainWindow(mainVm);
        SetOwnerToRevit(mainWindow, uiApp.MainWindowHandle);

        new PlacementHandler(doc, mainWindow, mainVm, selectedViews.Select(v => v.UniqueId).ToArray(),
            () => serializer.SaveStore(store)).Show();
        return Result.Succeeded;
    }

    private static List<View> GetSelectedViewsFromBrowser(UIDocument uiDoc)
    {
        var doc = uiDoc.Document;
        var views = new List<View>();

        foreach (var id in uiDoc.Selection.GetElementIds())
        {
            if (doc.GetElement(id) is View v && !v.IsTemplate)
            {
                views.Add(v);
            }
        }

        return views;
    }

    internal static Lock3DDecision PromptFor3DLock(View3D view3D)
    {
        var td = new TaskDialog("Блокировка 3D-вида")
        {
            MainInstruction = $"3D-вид «{view3D.Name}» не заблокирован.",
            MainContent = "Для создания марок на 3D-виде Revit требует сохранения и блокировки ориентации (SaveOrientationAndLock).",
            CommonButtons = TaskDialogCommonButtons.None
        };

        td.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Заблокировать этот 3D-вид и продолжить");
        td.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Заблокировать все 3D-виды в пакете");
        td.AddCommandLink(TaskDialogCommandLinkId.CommandLink3, "Пропустить этот вид (записать в лог)");

        var res = td.Show();
        return res switch
        {
            TaskDialogResult.CommandLink1 => Lock3DDecision.LockThis,
            TaskDialogResult.CommandLink2 => Lock3DDecision.LockAll,
            _ => Lock3DDecision.SkipView
        };
    }

    internal static void SetOwnerToRevit(System.Windows.Window window, IntPtr mainWindowHandle)
    {
        if (mainWindowHandle != IntPtr.Zero)
        {
            new WindowInteropHelper(window).Owner = mainWindowHandle;
        }
    }
}
