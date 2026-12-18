using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace BotPlus.Eom;

/// <summary>
/// Панели ЭОМ на вкладке BotPlus RT. Состав модуля управляется галочкой «ЭОМ».
/// </summary>
public sealed class App : IExternalApplication
{
    const string Tab = "BotPlus RT";
    internal static readonly DockablePaneId EquipmentPaneId = new(new Guid("8D2A6F14-3B7E-4C59-A1D0-6E9F2C4B7A35"));
    internal static EtmPane? Etm;
    internal static EquipmentPane? Equipment;
    internal static RevitQueue? Queue;

    public Result OnStartup(UIControlledApplication app)
    {
        try { app.CreateRibbonTab(Tab); }
        catch (Autodesk.Revit.Exceptions.ArgumentException) { }
        string path = typeof(App).Assembly.Location;
        PushButtonData B(string id, string text, Type command, string tip) =>
            new("BotPlusEom" + id, text, path, command.FullName!) { ToolTip = tip, AvailabilityClassName = typeof(EomAvailable).FullName! };

        var project = app.CreateRibbonPanel(Tab, "Проект и БД");
        project.AddItem(B("Settings", "Настройки\nпроекта", typeof(ProjectSettingsCommand),
            "Нормы расчёта, запас кабеля, допустимая ΔU и маски маркировки. Проверяет семейство обозначений проводок."));
        project.AddItem(B("Catalog", "Менеджер БД", typeof(CatalogCommand), "Каталоги кабелей, автоматов и УЗО, лотков и светильников."));

        var equipment = app.CreateRibbonPanel(Tab, "Оборудование и светотехника");
        equipment.AddItem(B("Equipment", "База\nУГО", typeof(EquipmentCommand),
            "Панель с типами ЭОМ из проекта и семействами из выбранной папки. Перетащите загруженный тип на план — начнётся размещение."));
        equipment.AddItem(B("Lighting", "Расчёт\nпо Ки", typeof(LightingCommand),
            "Светотехнический расчёт по помещениям проекта и связей АР: прототипы помещений по СП 52.13330, светильник из БД, расчёт методом коэффициента использования (Ки) со сравнением светильников и расстановкой сеткой. Свойства помещений сохраняются в модели. Выделенные помещения открываются выделенными."));
        equipment.AddItem(B("LightingGrid", "Групповая\nрасстановка", typeof(LightingGridCommand),
            "Выберите помещение, тип светильника, шаг сетки по X и Y и высоту. Светильники размещаются в пределах помещения."));
        equipment.AddItem(B("Isolux", "Точечный метод\nи изолюксы", typeof(IsoluxCommand),
            "Расчёт прямой освещённости по IES размещённых светильников: цветовая карта, изолинии, Emin/Eср/Emax и равномерность. Вывод изолиний на план, экспорт PNG и CSV."));

        var routes = app.CreateRibbonPanel(Tab, "Трассы и подключение");
        routes.AddStackedItems(
            B("RouteTray", "Лоток, короб", typeof(TrayCommand), "Построение кабельного лотка штатной командой Revit. В плавающей панели можно поставить стояк. Способ прокладки по ГОСТ 21.210 выбирается в строке параметров."),
            B("RouteConduit", "Гофра, труба", typeof(ConduitCommand), "Выберите вывод прибора, точку на коробе или пустое место для свободной прокладки на одной отметке. Щелчок по стояку подключает трассу на её отметке. Shift+щелчок по начальному выводу — поставить выключатель на стену."),
            B("Wiring", "Обозначения проводок", typeof(WiringCommand), "Условные обозначения проводок ГОСТ 21.210 у всех лотков и коробов активного плана по способу прокладки, выбранному последним в строке параметров (по умолчанию «Авто»). Существующие обозначения перестраиваются по трассам."));
        var etm = app.CreateRibbonPanel(Tab, "ЭТМ и расчёты");
        etm.AddItem(B("PanelManager", "Менеджер\nщитов", typeof(PanelManagerCommand),
            "Щиты проекта, вводы, отходящие группы и потребители. Предварительный подбор защиты и кабеля по каталогу ЭОМ."));
        etm.AddItem(B("Etm", "Менеджер\nЭТМ", typeof(EtmCommand), "Схема сети в отдельном окне: источник, щиты, автоматы групп, нижестоящие щиты и неподключённое оборудование."));
        etm.AddStackedItems(
            B("Loads", "Нагрузки и КЗ", typeof(LoadsCommand), "Расчётные мощности щитов, токи групп и потери напряжения."),
            B("Protection", "Автоподбор", typeof(SelectionCommand), "Подбор автоматов и сечений кабелей из каталога по току и потере напряжения."));

        var checks = app.CreateRibbonPanel(Tab, "Индикация и проверки");
        checks.AddItem(B("Indicators", "Индикаторы\nстатуса", typeof(IndicatorsCommand),
            "Включает или выключает цветные точки у приборов: статус подключения и цвет группы. Модель не меняется."));
        checks.AddItem(B("Checks", "Мастер\nпроверок", typeof(ChecksCommand), "Неподключённые приборы, группы без щита, превышение ΔU и недостаточные сечения."));

        var docs = app.CreateRibbonPanel(Tab, "Документация");
        docs.AddItem(B("SingleLine", "Однолинейная\nсхема", typeof(SingleLineCommand), "Чертёжный вид с однолинейной схемой выбранного щита по данным ЭТМ."));
        docs.AddStackedItems(
            B("Journal", "Кабельный журнал", typeof(JournalCommand), "Выгрузка кабельного журнала и таблиц щитов в CSV для Excel."),
            B("Spec", "Спецификация", typeof(SpecCommand), Planned.Tip(Planned.Spec)),
            B("Report", "Отчёты", typeof(ReportCommand), Planned.Tip(Planned.Report)));

        Etm = new EtmPane();
        RoomLightingContext.Attach(app);
        RouteService.Register(app);
        app.Idling += RouteService.OnIdling;
        app.Idling += RouteTools.OnIdling;
        app.Idling += ConduitSelectionToolbar.OnIdling;
        app.ControlledApplication.DocumentChanged += RouteTools.OnDocumentChanged;
        app.ControlledApplication.DocumentChanged += OnEtmDocumentChanged;
        app.Idling += OnEtmIdling;
        app.SelectionChanged += RouteService.OnSelectionChanged;
        RouteOptionsBar.Start(app.MainWindowHandle);
        return Result.Succeeded;
    }

    /// <summary>База УГО следует за активным проектом.</summary>
    internal static void OnViewActivated(object? sender, Autodesk.Revit.UI.Events.ViewActivatedEventArgs e)
    {
        try { Equipment?.Follow(e.Document); } catch (Exception error) { System.Diagnostics.Trace.WriteLine(error); }
    }

    static void OnEtmDocumentChanged(object? sender, Autodesk.Revit.DB.Events.DocumentChangedEventArgs e) => Etm?.OnDocumentChanged(e);

    static void OnEtmIdling(object? sender, Autodesk.Revit.UI.Events.IdlingEventArgs e)
    {
        try { if (sender is UIApplication app) Etm?.OnIdling(app); }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine(error); }
    }

    public Result OnShutdown(UIControlledApplication app)
    {
        app.Idling -= RouteService.OnIdling;
        app.Idling -= RouteTools.OnIdling;
        app.Idling -= ConduitSelectionToolbar.OnIdling;
        LightingSwitchConnection.Reset();
        ConduitSelectionToolbar.Hide();
        app.ControlledApplication.DocumentChanged -= RouteTools.OnDocumentChanged;
        app.ControlledApplication.DocumentChanged -= OnEtmDocumentChanged;
        app.Idling -= OnEtmIdling;
        RouteTools.Shutdown();
        RoomLightingContext.Detach(app);
        app.SelectionChanged -= RouteService.OnSelectionChanged;
        RouteOptionsBar.Stop();
        RouteService.Unregister();
        Indicators.Disable();
        return Result.Succeeded;
    }
}

/// <summary>Кнопки ЭОМ доступны только в проекте (не в семействе).</summary>
public sealed class EomAvailable : IExternalCommandAvailability
{
    public bool IsCommandAvailable(UIApplication app, CategorySet categories) =>
        app.ActiveUIDocument?.Document is { IsFamilyDocument: false };
}

/// <summary>Общая обёртка команд: проверка документа и единый вывод ошибок.</summary>
public abstract class EomCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        var ui = data.Application.ActiveUIDocument;
        if (ui == null || ui.Document.IsFamilyDocument) { message = "Откройте проект Revit."; return Result.Cancelled; }
        try { return Run(ui); }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
        catch (Exception error) { TaskDialog.Show("BotPlus ЭОМ", error.Message); return Result.Failed; }
    }
    protected abstract Result Run(UIDocument ui);
}

/// <summary>Кнопка будущей функции: показывает, что она будет делать и на чём будет построена.</summary>
public abstract class PlannedCommand : EomCommand
{
    protected abstract (string Title, string What, string How) Info { get; }
    protected override Result Run(UIDocument ui)
    {
        var (title, what, how) = Info;
        new TaskDialog("BotPlus ЭОМ") { MainInstruction = title, MainContent = what, ExpandedContent = "Реализация: " + how, FooterText = "Функция запланирована и пока не работает." }.Show();
        return Result.Cancelled;
    }
}

internal static class Planned
{
    internal static readonly (string, string, string) AutoRoute = ("Автотрассировка кабеля",
        "Поиск кратчайшего пути по графу лотков и коробов, а где их нет — ортогонально по стенам и перекрытиям. Длина: Lгор + ΔZ + запас.",
        "граф из ConnectorManager трасс, алгоритм Дейкстры, ReferenceIntersector для обхода конструкций.");
    internal static readonly (string, string, string) Spec = ("Спецификация ГОСТ 21.110",
        "Оборудование, кабели и доукомплектование трасс консолями, крышками, соединителями и метизами из БД.",
        "ViewSchedule + расчётные параметры, правила комплектации в каталоге.");
    internal static readonly (string, string, string) Report = ("Отчёты для экспертизы",
        "Расчёты нагрузок, токов КЗ и освещённости со всеми формулами в Word/PDF.",
        "шаблон DOCX (OpenXML), формулы из ядра расчёта, экспорт PDF.");
    internal static readonly (string, string, string) Comb = ("Специальная выноска (гребёнка)",
        "Многополочные выноски к пучкам кабелей и трассам по настраиваемой маске.",
        "семейство марки с полками, IndependentTag + 2D-аннотация, маски из настроек проекта.");
    internal static string Tip((string Title, string What, string How) info) => info.What + " (в разработке)";
}

[Transaction(TransactionMode.Manual)] public sealed class AutoRouteCommand : PlannedCommand { protected override (string, string, string) Info => Planned.AutoRoute; }
[Transaction(TransactionMode.Manual)] public sealed class SpecCommand : PlannedCommand { protected override (string, string, string) Info => Planned.Spec; }
[Transaction(TransactionMode.Manual)] public sealed class ReportCommand : PlannedCommand { protected override (string, string, string) Info => Planned.Report; }
[Transaction(TransactionMode.Manual)] public sealed class CombCommand : PlannedCommand { protected override (string, string, string) Info => Planned.Comb; }

public sealed class EquipmentApp : IExternalApplication
{
    public Result OnStartup(UIControlledApplication app)
    {
        var panel = app.CreateRibbonPanel("BotPlus RT", "Семейства");
        panel.AddItem(new PushButtonData("BotPlusEomEquipmentMain", "База\nУГО",
            typeof(EquipmentCommand).Assembly.Location, typeof(EquipmentCommand).FullName!)
        {
            AvailabilityClassName = typeof(EomAvailable).FullName!,
            ToolTip = "Семейства проекта и библиотеки. Загрузка, размещение и фильтр по разделам."
        });
        App.Queue = new RevitQueue();
        App.Equipment = new EquipmentPane(app.MainWindowHandle);
        app.RegisterDockablePane(App.EquipmentPaneId, "BotPlus База УГО", App.Equipment);
        app.ViewActivated += App.OnViewActivated;
        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication app)
    {
        app.ViewActivated -= App.OnViewActivated;
        App.Equipment?.Close();
        App.Equipment = null;
        App.Queue?.Dispose();
        App.Queue = null;
        return Result.Succeeded;
    }
}
