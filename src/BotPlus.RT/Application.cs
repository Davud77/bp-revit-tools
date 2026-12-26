using System.Reflection;
using Autodesk.Revit.UI;
using BotPlus.Shared;

namespace BotPlus.RT;

/// <summary>One Revit entry point owns the startup and shutdown order of all modules.</summary>
public sealed class Application : IExternalApplication
{
    readonly List<IExternalApplication> started = [];
    RibbonNavigation? ribbon;

    public Result OnStartup(UIControlledApplication application)
    {
        try
        {
            try { application.CreateRibbonTab("BotPlus RT"); }
            catch (Autodesk.Revit.Exceptions.ArgumentException) { }
            BotPlusSettings.Load();
            TagCopyOptions.Reset();
            ribbon = new RibbonNavigation(application);
            string root = Path.GetDirectoryName(typeof(Application).Assembly.Location)!;
            foreach (var (panel, file, type) in new[]
            {
                ("MCP", "modules/codex-mcp/plugin/BP.Revit.AI.dll", "BP.Revit.AI.PluginApplication"),
                ("Ac2Revit", "modules/ac2revit/dist/Revit2026/Ac2Revit.dll", "Ac2Revit.App"),
                ("ОВ", "modules/ov/HeatLossViewer.dll", "HeatLossViewer.App"),
                ("Отверстия", "modules/openings/BotPlus.Openings.dll", "BotPlus.Openings.App"),
                ("База УГО", "modules/eom/BotPlus.Eom.dll", "BotPlus.Eom.EquipmentApp"),
                ("ЭОМ", "modules/eom/BotPlus.Eom.dll", "BotPlus.Eom.App")
            })
                StartModule(application, root, panel, file, type);
            if (!BotPlusSettings.HiddenPanels.Contains("Марки"))
            {
                var tags=application.CreateRibbonPanel("BotPlus RT","Марки");
                tags.AddItem(new PushButtonData("BotPlusMatchTags","Сопоставить",typeof(Application).Assembly.Location,typeof(MatchTagCommand).FullName!){ToolTip="Выберите эталонную марку, затем обведите марки рамкой. Каждая группа сопоставляется сразу. Esc — завершить."});
                tags.AddItem(new PushButtonData("BotPlusCopyTags","Копировать\nмарки",typeof(Application).Assembly.Location,typeof(CopyTagCommand).FullName!){ToolTip="Выберите эталонную марку, затем обведите оборудование рамкой. Марки создаются сразу. Область копирования — в строке под лентой. Esc — завершить."});
                tags.AddItem(new PushButtonData("BotPlusAutoTags","Авторасстановка",typeof(Application).Assembly.Location,typeof(Tags.RevitApi.AutoTagCommand).FullName!){ToolTip="Расставить марки на активном виде, на выбранных видовых экранах листа или на видах из диспетчера."});
                tags.AddItem(new PushButtonData("BotPlusNormalizeTags","Нормализация",typeof(Application).Assembly.Location,typeof(Tags.RevitApi.NormalizeTagsCommand).FullName!){ToolTip="Подобрать длину полок под текст и выровнять перегибы выносок по горизонтали до 2 мм. Обработать выделенные марки, активный вид, выбранные видовые экраны листа или виды из диспетчера."});
            }
            if (!BotPlusSettings.HiddenPanels.Contains("Спецификации"))
            {
                var schedules = application.CreateRibbonPanel("BotPlus RT", "Спецификации");
                schedules.AddItem(new PushButtonData("BotPlusParameterSum", "Сумма\nпараметров", typeof(Application).Assembly.Location,
                    typeof(ParameterSumCommand).FullName!) { ToolTip = "Сумма параметров выделенных элементов с округлением и коэффициентом." });
                schedules.AddItem(new PushButtonData("BotPlusScheduleNumbering", "Нумерация", typeof(Application).Assembly.Location,
                    typeof(ScheduleNumberingCommand).FullName!) { ToolTip = "Пронумеровать элементы в порядке строк активной спецификации.",
                    AvailabilityClassName = typeof(ScheduleNumberingAvailable).FullName! });
                // The same command on Revit's contextual tab of an open schedule.
                ScheduleContext.Attach(application);
            }
            if (!BotPlusSettings.HiddenPanels.Contains("Виды"))
            {
                var views = application.CreateRibbonPanel("BotPlus RT", "Виды");
                views.AddItem(new PushButtonData("BotPlusViewportTitle", "Заголовок\nсверху", typeof(Application).Assembly.Location,
                    typeof(ViewportTitleCommand).FullName!) { ToolTip = "Применить тип «Заголовок на листе» и выровнять заголовок по центру на 5 мм выше вида. Выделите экраны или откройте лист без выделения для настройки автоматического оформления." });
                ViewportTitles.Attach(application);
                views.AddItem(new PushButtonData("BotPlusViewManager", "Менеджер\nвидов", typeof(Application).Assembly.Location,
                    typeof(ViewManagerCommand).FullName!) { ToolTip = "Найти, открыть, переименовать и дублировать виды, назначить фильтры видимости." });
                // «Открыть вид» живёт только на контекстной вкладке: появляется при выборе видового экрана или разреза.
                views.AddItem(new PushButtonData("BotPlusViewRange", "Секущий\nдиапазон", typeof(Application).Assembly.Location, typeof(ViewRangeCommand).FullName!)
                    { ToolTip = "Управление секущим диапазоном плана с помощью ползунков: уровень и смещение каждой плоскости, предпросмотр после паузы, шаблон обновляется по кнопке «Принять».",
                      AvailabilityClassName = typeof(ViewRangeAvailable).FullName! });
                ViewportContext.Attach(application);
                SystemFilterService.Attach(application);
                views.AddItem(new PushButtonData("BotPlusSystems", "Фильтр\nсистем", typeof(Application).Assembly.Location, typeof(SystemFilterCommand).FullName!)
                    { ToolTip = "Выбор систем и временные выноски на виде или на одном выбранном видовом экране листа.", AvailabilityClassName = typeof(SystemFilterAvailable).FullName! });
            }
            if (!BotPlusSettings.HiddenPanels.Contains("Листы"))
            {
                var sheets = application.CreateRibbonPanel("BotPlus RT", "Листы");
                sheets.AddItem(new PushButtonData("BotPlusSheetManager", "Менеджер\nлистов", typeof(Application).Assembly.Location,
                    typeof(SheetManagerCommand).FullName!) { ToolTip = "Создать, дублировать, переименовать и перенумеровать листы." });
                sheets.AddItem(new PushButtonData("BotPlusSheetStamp", "Штамп", typeof(Application).Assembly.Location,
                    typeof(SheetStampCommand).FullName!) { ToolTip = "Просмотреть и заполнить угловую основную надпись листа по форме 3." });
                sheets.AddItem(new PushButtonData("BotPlusSheetExport", "Экспорт\nлистов", typeof(Application).Assembly.Location,
                    typeof(SheetExportCommand).FullName!) { ToolTip = "Экспорт выбранных листов в PDF, DWG, DXF, DWF и DWFx." });
            }
            if (!BotPlusSettings.HiddenPanels.Contains("Копирование"))
            {
                var copying = application.CreateRibbonPanel("BotPlus RT", "Копирование");
                copying.AddItem(new PushButtonData("BotPlusCopyFromLink", "Копировать\nиз связи", typeof(Application).Assembly.Location,
                    typeof(CopyFromLinkCommand).FullName!));
                copying.AddItem(new PushButtonData("BotPlusCopyFromProject", "Копировать\nиз проекта", typeof(Application).Assembly.Location,
                    typeof(CopyFromProjectCommand).FullName!));
            }
            ribbon.CapturePanels(application);
            StartModule(application, root, "Горячие клавиши", "modules/hotkeys/BotPlus.Hotkeys.dll", "BotPlus.Hotkeys.App");
            ribbon.Complete();
            StartupUpdates.Attach(application);
            QuickSelection.Attach(application);
            application.SelectionChanged += Tags.RevitApi.PlacementHandler.BrowserSelectionChanged;
            ViewTabService.Attach(application);
            return Result.Succeeded;
        }
        catch (Exception error)
        {
            OnShutdown(application);
            TaskDialog.Show("BotPlus RT", "Ошибка загрузки модулей:\n" + error.GetBaseException().Message);
            return Result.Failed;
        }
    }

    void StartModule(UIControlledApplication application, string root, string panel, string file, string type)
    {
        if (BotPlusSettings.HiddenPanels.Contains(panel)) return;
        if (panel == "Ac2Revit")
            Assembly.LoadFrom(Path.Combine(Path.GetDirectoryName(Path.Combine(root,file))!, "BotPlus.Ac2Revit.Core.dll"));
        var assembly = Assembly.LoadFrom(Path.Combine(root, file));
        var module = (IExternalApplication)Activator.CreateInstance(assembly.GetType(type, throwOnError: true)!)!;
        // Include the failing module so partially registered handlers are cleaned up.
        started.Add(module);
        if (module.OnStartup(application) != Result.Succeeded)
            throw new InvalidOperationException($"Не удалось загрузить модуль {type}.");
        ribbon!.CapturePanels(application, panel);
    }

    public Result OnShutdown(UIControlledApplication application)
    {
        ViewportTitles.Detach(application);
        ribbon?.Dispose();
        ribbon = null;
        StartupUpdates.Detach(application);
        application.SelectionChanged -= Tags.RevitApi.PlacementHandler.BrowserSelectionChanged;
        QuickSelection.Detach(application);
        ViewTabService.Detach(application);
        SystemFilterService.Detach(application);
        ViewportContext.Detach(application);
        ScheduleContext.Detach(application);
        foreach (var module in started.AsEnumerable().Reverse())
        {
            try { module.OnShutdown(application); }
            catch (Exception error) { System.Diagnostics.Trace.WriteLine(error); }
        }
        started.Clear();
        return Result.Succeeded;
    }
}
