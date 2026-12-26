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
        AutoTagCommand.Run(commandData.Application, true, ref message);
}

[Transaction(TransactionMode.Manual)]
public sealed class AutoTagCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
        Run(commandData.Application, false, ref message);

    internal static Result Run(UIApplication uiApp, bool normalize, ref string message)
    {
        var uiDoc = uiApp.ActiveUIDocument;
        if (uiDoc == null)
        {
            message = "Откройте проект Revit перед запуском плагина.";
            return Result.Failed;
        }

        var doc = uiDoc.Document;
        var activeView = uiDoc.ActiveGraphicalView ?? uiDoc.ActiveView;
        var ports = activeView is ViewSheet sheet ? SheetTargets.Selected(uiDoc,sheet) : new List<Viewport>();
        bool fromSheet = ports.Count>0;
        var selectedViews = fromSheet
            ? ports.Select(p=>doc.GetElement(p.ViewId)).OfType<View>().DistinctBy(v=>v.Id.Value).ToList()
            : GetSelectedViewsFromBrowser(doc, uiDoc.Selection.GetElementIds());
        if (activeView is ViewSheet && selectedViews.Count==0)
        {
            TaskDialog.Show("Марки","Выберите виды в диспетчере проекта или видовые экраны на листе.");
            return Result.Cancelled;
        }
        if (fromSheet && selectedViews.Count!=ports.Select(p=>p.ViewId.Value).Distinct().Count())
        {
            TaskDialog.Show("Марки","Не удалось определить виды всех выбранных экранов. Повторите выбор.");
            return Result.Cancelled;
        }
        if (fromSheet)
        {
            var unsupported=selectedViews.Where(v=>!RevitViewAdapter.ClassifyView(v).IsSupported ||
                (normalize && v is View3D { IsLocked:false })).ToList();
            if (unsupported.Count>0)
            {
                string reason=normalize ? "Не поддерживаются или требуют блокировки 3D" : "Не поддерживаются для маркировки";
                TaskDialog.Show("Марки",reason+" — "+string.Join(", ",unsupported.Select(v=>v.Name))+
                    ". Снимите их выделение или подготовьте эти виды.");
                return Result.Cancelled;
            }
        }

        if (normalize)
        {
            if (activeView == null) return Result.Cancelled;
            var selected = uiDoc.Selection.GetElementIds()
                .Where(id => doc.GetElement(id) is IndependentTag tag && tag.OwnerViewId == activeView.Id)
                .Select(id => id.Value).ToHashSet();
            var dialog = new NormalizationWindow(activeView.Name, selected.Count, selectedViews.Count, fromSheet, allowActive: activeView is not ViewSheet);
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
                    scope == NormalizationScope.Selection ? selected : null, progress, dialog.ResizeShelves, dialog.AlignElbows, dialog.ShortenLeaders, dialog.ResolveCrossings, dialog.ClearHighlight, dialog.MinMm, dialog.MaxMm);
            }
            finally
            {
                progress.Hide();
                progress.Close();
            }
            TaskDialog.Show(dialog.Title, summary);
            return Result.Succeeded;
        }

        var ids=selectedViews.Select(v=>v.UniqueId).ToArray();
        var label=fromSheet ? (selectedViews.Count==1 ? selectedViews[0].Name : $"Видовые экраны · {selectedViews.Count}") : activeView?.Name ?? "—";
        var bindings=ports.Select(p=>(p.UniqueId,p.SheetId.Value,p.ViewId.Value)).ToArray();
        if (PlacementHandler.Activate(doc,ids,label,bindings)) return Result.Succeeded;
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
            label,
            selectedViews.Count,
            availableTagFamilies);

        if (ids.Length > 0) mainVm.SetViewSelection(label,ids.Length,fromSheet);
        var mainWindow = new MainWindow(mainVm);
        SetOwnerToRevit(mainWindow, uiApp.MainWindowHandle);

        new PlacementHandler(doc, mainWindow, mainVm, ids, bindings,
            () => serializer.SaveStore(store)).Show();
        return Result.Succeeded;
    }

    internal static List<View> GetSelectedViewsFromBrowser(Document doc, IEnumerable<ElementId> ids) =>
        ids.Select(id => doc.GetElement(id)).OfType<View>()
            .Where(view => !view.IsTemplate && view is not ViewSheet)
            .DistinctBy(view => view.Id.Value).OrderBy(view => view.Id.Value).ToList();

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
