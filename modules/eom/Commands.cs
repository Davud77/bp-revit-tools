using System.Text;
using System.Windows.Controls;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using ComboBox = System.Windows.Controls.ComboBox;

namespace BotPlus.Eom;

[Transaction(TransactionMode.Manual)]
public sealed class ProjectSettingsCommand : EomCommand
{
    protected override Result Run(UIDocument ui)
    {
        var doc = ui.Document;
        if (ProjectSettingsWindow.Edit(EomStore.Settings(doc)) is not { } edit) return Result.Cancelled;
        using var t = new Transaction(doc, "ЭОМ: настройки проекта"); t.Start();
        string report = "Настройки сохранены в модели.";
        var settings = edit.Settings;
        if (edit.CreateLines)
        {
            int removed = WiringSymbols.RemoveOldGraphics(doc);
            var (ready, message) = WiringSymbols.Ensure(doc, ui.Application.Application);
            report += "\n" + (message == "" ? $"Обозначения проводок ГОСТ 21.210: семейство «{WiringSymbols.Family}» есть в проекте ({WiringSymbols.Types(doc).Count} типов)." : message);
            if (removed > 0) report += $"\nУдалены прежние образцы линий и фильтры трасс ЭОМ: {removed}.";
            settings = settings with { LinesCreated = ready };
        }
        EomStore.SaveSettings(doc, settings);
        t.Commit();
        TaskDialog.Show("BotPlus ЭОМ", report);
        return Result.Succeeded;
    }
}

[Transaction(TransactionMode.ReadOnly)]
public sealed class CatalogCommand : EomCommand
{
    protected override Result Run(UIDocument ui) { CatalogWindow.Show(); return Result.Succeeded; }
}

[Transaction(TransactionMode.Manual)]
public sealed class EquipmentCommand : EomCommand
{
    protected override Result Run(UIDocument ui)
    {
        App.Equipment?.Refresh(ui.Document);
        App.Equipment?.ReloadLibrary();
        ui.Application.GetDockablePane(App.EquipmentPaneId).Show();
        return Result.Succeeded;
    }
}

/// <summary>
/// Светотехнический расчёт по схеме nanoCAD BIM Электро: свойства помещений (прототип СП 52.13330 или вручную) → светильник из БД →
/// расчёт методом Ки → расстановка сеткой. Свойства помещений хранятся в модели; выделенные в Revit помещения выделяются в окне.
/// </summary>
[Transaction(TransactionMode.Manual)]
public sealed class LightingCommand : EomCommand
{
    protected override Result Run(UIDocument ui) => Open(ui);

    internal static Result Open(UIDocument ui)
    {
        var doc = ui.Document;
        var rooms = Rooms.Collect(doc);
        if (rooms.Count == 0) { TaskDialog.Show("BotPlus ЭОМ", "В проекте и связях нет размещённых помещений."); return Result.Cancelled; }
        var ctx = new LightingContext(EomCatalog.Load(), PrototypeLibrary.Load(), FixtureTypes(doc));
        var stored = EomStore.RoomLights(doc);
        var rows = rooms.Select(r => r.Stored(stored) is { } light ? new LightRow(r, light, true) : new LightRow(r, ctx.Auto(r), false)).ToList();
        var preselected = ui.Selection.GetElementIds().Select(doc.GetElement).OfType<Autodesk.Revit.DB.Architecture.Room>().Select(r => r.UniqueId).ToHashSet();
        if (LightingWindow.Show(rows, ctx, preselected, room => Rooms.ShowOnPlan(ui, room),
                selectedRooms => Rooms.ExistingLights(ui, selectedRooms)) is not { } outcome) return Result.Cancelled;

        using var t = new Transaction(doc, outcome.Place.Count > 0 ? "ЭОМ: расстановка светильников" : "ЭОМ: светотехнические свойства помещений"); t.Start();
        int total = 0; var problems = new List<string>(); var types = new List<string>();
        int removed = outcome.Delete.Count;
        if (removed > 0) doc.Delete(outcome.Delete.ToArray());
        // Каждый светильник БД ставится своим типом: тип с именем светильника в связанном семействе, данные БД записаны в параметры.
        var symbols = new Dictionary<LuminaireItem, FamilySymbol>();
        foreach (var lum in outcome.Place.Select(r => r.Result!.Luminaire).Distinct())
            symbols[lum] = FixtureSync.Ensure(doc, lum, types);
        if (symbols.Count > 0) doc.Regenerate();
        foreach (var row in outcome.Place)
        {
            var light = row.Light;
            var (gridRows, gridCols) = row.PlaceGrid;
            double mount = light.MountM > 0 ? light.MountM : row.Geometry.HeightM;
            var placed = Rooms.Place(doc, row.Room, symbols[row.Result!.Luminaire], gridRows, gridCols, row.PlaceCount, mount);
            if (removed > 0 && placed.Count == 0)
                throw new InvalidOperationException($"{row.Number} {row.Name}: не найдено точек для замены. Расстановка отменена.");
            row.Light = light with { Placed = [.. light.Placed, .. placed] };
            total += placed.Count;
            if (placed.Count < row.PlaceCount) problems.Add($"{row.Number} {row.Name}: размещено {placed.Count} из {row.PlaceCount} — контур слишком сложный для сетки.");
        }
        foreach (var row in rows)
            stored[row.Room.Key] = row.Light with { Placed = row.Light.Placed.Where(uid => doc.GetElement(uid) != null).ToList() };
        EomStore.SaveRoomLights(doc, stored);
        if (t.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit отменил сохранение расчёта по Ки.");
        if (outcome.Place.Count == 0) return Result.Succeeded;
        ctx.Catalog.Save();
        new TaskDialog("BotPlus ЭОМ")
        {
            MainInstruction = $"Размещено светильников: {total} в {outcome.Place.Count} помещениях" + (removed > 0 ? $", удалено прежних: {removed}" : ""),
            MainContent = string.Join("\n", types) + (problems.Count > 0 ? "\n\n" + string.Join("\n", problems) : ""),
        }.Show();
        return Result.Succeeded;
    }

    /// <summary>
    /// Типы осветительных приборов, которые можно поставить на уровень, с габаритами из параметров типа. Лампами и вложенными
    /// компонентами считаются семейства с «лампа»/«lamp» в имени (но не «светильник») и семейства, все экземпляры которых
    /// вложены в другие семейства. Они идут в конце списка и помечаются, чтобы их не связали со светильником по ошибке.
    /// </summary>
    static List<FixtureType> FixtureTypes(Document doc)
    {
        var instances = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_LightingFixtures).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>()
            .GroupBy(i => i.Symbol.Id).ToDictionary(g => g.Key, g => (Total: g.Count(), Nested: g.Count(i => i.SuperComponent != null)));
        static bool LampName(string name)
        {
            string n = name.ToLowerInvariant();
            return (n.Contains("ламп") || n.Contains("lamp")) && !n.Contains("светильн") && !n.Contains("luminaire");
        }
        return new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_LightingFixtures).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
            .Where(Rooms.CanPlace)
            .Select(s =>
            {
                var (total, nested) = instances.TryGetValue(s.Id, out var c) ? c : (0, 0);
                bool component = LampName(s.FamilyName) || (total > 0 && nested == total);
                return new FixtureType(s.Id, s.FamilyName, s.Name, component, total - nested,
                    FixtureSync.ReadMm(s, FixtureSync.LengthNames), FixtureSync.ReadMm(s, FixtureSync.WidthNames), FixtureSync.ReadMm(s, FixtureSync.HeightNames));
            })
            .OrderBy(s => s.Component).ThenBy(s => s.Name, NaturalComparer.Instance).ToList();
    }
}

/// <summary>Штатное построение лотка/короба Revit. Обозначение проводки ГОСТ 21.210 ставит IUpdater (см. RouteService).</summary>
public abstract class RouteCommand : EomCommand
{
    static readonly HashSet<string> warned = [];
    protected abstract PostableCommand Command { get; }
    protected override Result Run(UIDocument ui)
    {
        PrepareWiring(ui);
        if (Command == PostableCommand.CableTray)
            RouteTools.StartTray(ui);
        else
            ui.Application.PostCommand(RevitCommandId.LookupPostableCommandId(Command));
        return Result.Succeeded;
    }

    internal static void PrepareWiring(UIDocument ui)
    {
        var doc = ui.Document;
        if (RouteService.Current != WiringSymbols.None)
        {
            // Семейство обозначений есть в шаблоне АДСК; в другом файле копируем его из открытого файла АДСК.
            using var t = new Transaction(doc, "ЭОМ: обозначения проводок ГОСТ"); t.Start();
            WiringSymbols.RemoveOldGraphics(doc);
            var (ready, message) = WiringSymbols.Ensure(doc, ui.Application.Application);
            t.Commit();
            if (!ready && warned.Add(doc.PathName + doc.Title))
                new TaskDialog("BotPlus ЭОМ") { MainInstruction = "Трасса будет построена без обозначения проводки", MainContent = message }.Show();
        }
    }
}
[Transaction(TransactionMode.Manual)] public sealed class TrayCommand : RouteCommand { protected override PostableCommand Command => PostableCommand.CableTray; }
[Transaction(TransactionMode.Manual)] public sealed class ManualConduitCommand : RouteCommand { protected override PostableCommand Command => PostableCommand.Conduit; }
[Transaction(TransactionMode.Manual)] public sealed class ConduitCommand : EomCommand
{
    protected override Result Run(UIDocument ui) => ConduitThroughLightsCommand.Route(ui);
}

/// <summary>Обозначает способ прокладки (ГОСТ 21.210) у всех лотков и коробов активного плана, перестраивает существующие обозначения.</summary>
[Transaction(TransactionMode.Manual)]
public sealed class WiringCommand : EomCommand
{
    protected override Result Run(UIDocument ui)
    {
        var doc = ui.Document; var view = ui.ActiveView;
        if (view is not ViewPlan || view.IsTemplate) { TaskDialog.Show("BotPlus ЭОМ", "Откройте план этажа: обозначения проводок ставятся на плане."); return Result.Cancelled; }
        string choice = RouteService.Current == WiringSymbols.None ? WiringSymbols.Auto : RouteService.Current;
        using var t = new Transaction(doc, "ЭОМ: обозначения проводок ГОСТ"); t.Start();
        int removed = WiringSymbols.RemoveOldGraphics(doc);
        var (ready, message) = WiringSymbols.Ensure(doc, ui.Application.Application);
        if (!ready) { t.RollBack(); TaskDialog.Show("BotPlus ЭОМ", message); return Result.Cancelled; }
        var report = WiringSymbols.Mark(doc, view, choice);
        t.Commit();
        var text = new StringBuilder();
        if (message != "") text.AppendLine(message);
        text.AppendLine($"Способ прокладки: {choice}.");
        text.AppendLine($"Новых обозначений: {report.Added}, перестроено: {report.Updated}, пропущено: {report.Skipped} (вертикальные участки и короткие отрезки не обозначаются).");
        if (report.MissingTypes.Count > 0) text.AppendLine($"В семействе нет типов: {string.Join(", ", report.MissingTypes)}. Доступны: {string.Join(", ", WiringSymbols.Types(doc).Keys.Order())}.");
        if (report.Errors.Count > 0) text.AppendLine("Ошибки размещения:\n" + string.Join("\n", report.Errors));
        if (report.Added == 0 && WiringSymbols.LastError is { } last && !report.Errors.Contains(last)) text.AppendLine("Последняя ошибка при построении трассы: " + last);
        if (WiringSymbols.Types(doc).Values.FirstOrDefault() is { } sample) text.AppendLine($"Семейство «{WiringSymbols.Family}»: {WiringSymbols.Describe(sample)}.");
        if (new FilteredElementCollector(doc, view.Id).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>().FirstOrDefault(i => i.Symbol?.FamilyName == WiringSymbols.Family) is { } placedOne)
            text.AppendLine(WiringSymbols.LengthParameter(placedOne) is { } length ? $"Длина обозначения задаётся параметром «{length.Definition.Name}»." : "Параметра длины в семействе нет: обозначение повторяется вдоль трассы.");
        if (removed > 0) text.AppendLine($"Удалены прежние образцы линий и фильтры трасс ЭОМ: {removed}.");
        TaskDialog.Show("BotPlus ЭОМ", text.ToString().TrimEnd());
        return Result.Succeeded;
    }
}

[Transaction(TransactionMode.Manual)]
public sealed class ConnectCommand : EomCommand
{
    sealed class DevicesOnly : ISelectionFilter
    {
        public bool AllowElement(Element e) => e is FamilyInstance && e.Category is { } c && c.BuiltInCategory != BuiltInCategory.OST_ElectricalEquipment && Network.DeviceCategories.Contains(c.BuiltInCategory);
        public bool AllowReference(Reference r, XYZ p) => false;
    }
    sealed class PanelsOnly(IReadOnlyCollection<ElementId> sources) : ISelectionFilter
    {
        public bool AllowElement(Element e) => e is FamilyInstance && e.Category?.BuiltInCategory == BuiltInCategory.OST_ElectricalEquipment
            && !sources.Contains(e.Id);
        public bool AllowReference(Reference r, XYZ p) => false;
    }
    protected override Result Run(UIDocument ui)
    {
        var doc = ui.Document;
        var filter = new DevicesOnly();
        var ids = ui.Selection.GetElementIds().Where(id => filter.AllowElement(doc.GetElement(id))).ToList();
        if (ids.Count == 0)
            ids = ui.Selection.PickObjects(ObjectType.Element, filter, "Выберите розетки, светильники и другие приборы группы и нажмите «Готово»").Select(r => r.ElementId).ToList();
        return ConnectToPanel(ui, ids);
    }

    internal static Result ConnectToPanel(UIDocument ui, IReadOnlyCollection<ElementId> ids)
    {
        var doc = ui.Document;
        // Revit создаёт группу только из приборов со свободным силовым соединителем; остальные отсеиваем заранее и называем.
        var noConnector = new List<string>(); var busy = new List<string>(); var ready = new List<ElementId>();
        foreach (var id in ids)
        {
            var fi = (FamilyInstance)doc.GetElement(id);
            string name = $"{fi.Symbol.FamilyName}: {fi.Name} (ID {id.Value})";
            if (!Network.HasPowerConnector(fi)) noConnector.Add(name);
            else if (Network.InPowerCircuit(fi)) busy.Add(name);
            else ready.Add(id);
        }
        string Skipped()
        {
            var text = new StringBuilder();
            if (noConnector.Count > 0) text.Append($"\n\nБез силового электрического соединителя в семействе ({noConnector.Count}):\n" + string.Join("\n", noConnector.Take(8)) + (noConnector.Count > 8 ? "\n…" : ""));
            if (busy.Count > 0) text.Append($"\n\nУже подключены к другой группе ({busy.Count}):\n" + string.Join("\n", busy.Take(8)) + (busy.Count > 8 ? "\n…" : ""));
            return text.ToString();
        }
        if (ready.Count == 0)
        {
            TaskDialog.Show("BotPlus ЭОМ", "Подключать нечего: ни у одного выбранного прибора нет свободного силового соединителя." + Skipped() +
                "\n\nСемейство можно подключить к щиту, только если в нём есть электрический соединитель типа «Силовой». Обычные модели и аннотации без соединителя Revit в цепь не включает.");
            return Result.Cancelled;
        }
        var panel = (FamilyInstance)doc.GetElement(ui.Selection.PickObject(ObjectType.Element, new PanelsOnly(ids), "Выберите щит"));
        if (panel.MEPModel is not ElectricalEquipment equipment)
        {
            TaskDialog.Show("BotPlus ЭОМ", "У выбранного оборудования нет модели распределительного щита.");
            return Result.Cancelled;
        }
        var panelName = Network.Text(panel, BuiltInParameter.RBS_ELEC_PANEL_NAME);
        if (string.IsNullOrWhiteSpace(panelName)) panelName = panel.Name;
        var distribution = equipment.DistributionSystem;
        if (distribution == null)
        {
            TaskDialog.Show("BotPlus ЭОМ", $"У питающего щита «{panelName}» (ID {panel.Id.Value}) не задан тип питающей сети.\n\nВыберите питающий щит на виде, задайте «Тип питающей сети» в свойствах Revit и повторите подключение.");
            return Result.Cancelled;
        }
        var distributionName = distribution.Name;

        using var t = new Transaction(doc, "ЭОМ: подключение к щиту");
        if (t.Start() != TransactionStatus.Started) return Result.Failed;
        ElectricalSystem system;
        try { system = ElectricalSystem.Create(doc, ready, ElectricalSystemType.PowerCircuit); }
        catch (Autodesk.Revit.Exceptions.ArgumentException)
        {
            t.RollBack();
            TaskDialog.Show("BotPlus ЭОМ", "Revit не создал группу из выбранных приборов. Обычно причина — разное напряжение или число полюсов у соединителей. Выберите приборы с одинаковыми параметрами питания.");
            return Result.Cancelled;
        }
        try
        {
            doc.Regenerate();
            system.SelectPanel(panel);
            doc.Regenerate();
            if (system.BaseEquipment?.Id != panel.Id)
                throw new InvalidOperationException("Revit не подтвердил назначение выбранного щита.");
        }
        catch (Autodesk.Revit.Exceptions.RegenerationFailedException)
        {
            t.RollBack();
            throw;
        }
        catch (Exception error) when (error is InvalidOperationException or Autodesk.Revit.Exceptions.ApplicationException)
        {
            var description = DescribeCircuit(system);
            t.RollBack();
            TaskDialog.Show("BotPlus ЭОМ", $"Щит «{panelName}» (ID {panel.Id.Value}) не принял цепь.\nЦепь: {description}.\nСистема распределения щита: {distributionName}.\n\n{error.Message}");
            return Result.Cancelled;
        }
        if (t.Commit() != TransactionStatus.Committed) return Result.Failed;
        App.Etm?.Refresh(doc);
        if (noConnector.Count + busy.Count > 0)
            TaskDialog.Show("BotPlus ЭОМ", "Часть выбранных приборов пропущена." + Skipped());
        return Result.Succeeded;
    }

    static string DescribeCircuit(ElectricalSystem circuit) =>
        $"{UnitUtils.ConvertFromInternalUnits(circuit.Voltage, UnitTypeId.Volts):0.##} В · полюсов {circuit.PolesNumber}";
}

[Transaction(TransactionMode.ReadOnly)]
public sealed class EtmCommand : EomCommand
{
    protected override Result Run(UIDocument ui)
    {
        App.Etm?.Refresh(ui.Document);
        App.Etm?.ShowWindow(ui.Application.MainWindowHandle);
        return Result.Succeeded;
    }
}

[Transaction(TransactionMode.ReadOnly)]
public sealed class LoadsCommand : EomCommand
{
    protected override Result Run(UIDocument ui)
    {
        var doc = ui.Document; var settings = EomStore.Settings(doc); var catalog = EomCatalog.Load();
        var net = Network.Read(doc, settings);
        var rows = new List<TableRow>();
        foreach (var p in net.Panels)
        {
            var load = EomCalc.PanelLoad(p.Circuits.Select(c => c.Input));
            double cos = load.S > 0 ? load.P / load.S : 1;
            rows.Add(new(p.Id, p.Name, "Итого по щиту", $"{load.P / 1000:0.###}", $"{load.Q / 1000:0.###}", $"{load.S / 1000:0.###}", $"{cos:0.00}", $"{EomCalc.Current(load.P, cos, 3, settings):0.#}", "", "—", ""));
            foreach (var c in p.Circuits)
            {
                var r = EomCalc.Select(c.Input, settings, catalog);
                rows.Add(new(c.Id, "", EomSettings.Mark(settings.GroupMask, p.Name, c.Input.Number) + " " + c.Input.Name, $"{c.Input.ActivePowerW / 1000:0.###}", "", "", $"{c.Input.PowerFactor:0.00}",
                    $"{r.CurrentA:0.#}", $"{r.VoltageDrop:0.##}", "—", r.Problem));
            }
        }
        TableWindow.Show("Нагрузки и КЗ",
            $"Расчёт по {settings.LoadNorm}, Кс = 1 (коэффициенты спроса по нормам — в разработке). ΔU — по подобранному кабелю с запасом длины {settings.CableReserve:0.#}%. Токи КЗ (ГОСТ 28249-93, петля «фаза-ноль») — в разработке.",
            ["Щит", "Группа", "Pр, кВт", "Qр, квар", "Sр, кВА", "cos φ", "Iр, А", "ΔU, %", "Iкз, кА", "Замечание"], rows, ui);
        return Result.Succeeded;
    }
}

[Transaction(TransactionMode.Manual)]
public sealed class SelectionCommand : EomCommand
{
    protected override Result Run(UIDocument ui)
    {
        var doc = ui.Document; var settings = EomStore.Settings(doc); var catalog = EomCatalog.Load();
        var net = Network.Read(doc, settings);
        var results = net.AllCircuits.Select(c => (Circuit: c, Result: EomCalc.Select(c.Input, settings, catalog))).ToList();
        var rows = results.Select(x => new TableRow(x.Circuit.Id, x.Circuit.Input.Panel, EomSettings.Mark(settings.GroupMask, x.Circuit.Input.Panel, x.Circuit.Input.Number),
            $"{x.Result.CurrentA:0.#}", x.Result.Breaker?.Name ?? "—", x.Result.Cable?.Name ?? "—", $"{x.Result.Cable?.AllowedCurrent:0}", $"{x.Result.CableLengthM:0.#}",
            $"{x.Result.VoltageDrop:0.##}", x.Result.Ok ? "" : x.Result.Problem));
        bool write = false;
        TableWindow.Show("Автоподбор защит и сечений",
            $"Автомат: ближайший In ≥ Iр. Кабель: минимальное сечение с Iдоп ≥ In и ΔU ≤ {settings.VoltageDropLimit:0.##}%. Заполнение лотков — в разработке. «Записать» сохранит номинал автомата в группу Revit и кабель в данные ЭОМ.",
            ["Щит", "Группа", "Iр, А", "Автомат", "Кабель", "Iдоп, А", "L, м", "ΔU, %", "Замечание"], rows, ui,
            ("Записать в модель", w => { write = true; w.Close(); }));
        if (!write) return Result.Cancelled;
        using var t = new Transaction(doc, "ЭОМ: автоподбор"); t.Start();
        int count = 0;
        foreach (var (c, r) in results)
        {
            if (r.Breaker == null || r.Cable == null) continue;
            var system = doc.GetElement(c.Id);
            var rating = system.get_Parameter(BuiltInParameter.RBS_ELEC_CIRCUIT_RATING_PARAM);
            if (rating is { IsReadOnly: false }) rating.Set(UnitUtils.ConvertToInternalUnits(r.Breaker.Rating, UnitTypeId.Amperes));
            EomStore.SaveChoice(system, new(r.Cable.Name, r.Breaker.Name, r.CableLengthM));
            count++;
        }
        t.Commit();
        App.Etm?.Refresh(doc);
        TaskDialog.Show("BotPlus ЭОМ", $"Записано групп: {count} из {results.Count}.");
        return Result.Succeeded;
    }
}

[Transaction(TransactionMode.ReadOnly)]
public sealed class IndicatorsCommand : EomCommand
{
    protected override Result Run(UIDocument ui)
    {
        if (Indicators.Enabled) Indicators.Disable();
        else
        {
            int count = Indicators.Enable(ui.Document, Network.Read(ui.Document, EomStore.Settings(ui.Document)));
            if (count == 0) { Indicators.Disable(); TaskDialog.Show("BotPlus ЭОМ", "В проекте нет приборов с силовыми соединителями."); return Result.Cancelled; }
        }
        ui.RefreshActiveView();
        return Result.Succeeded;
    }
}

[Transaction(TransactionMode.ReadOnly)]
public sealed class ChecksCommand : EomCommand
{
    protected override Result Run(UIDocument ui)
    {
        var doc = ui.Document; var settings = EomStore.Settings(doc); var catalog = EomCatalog.Load();
        var net = Network.Read(doc, settings);
        var rows = new List<TableRow>();
        foreach (var d in net.Unconnected) rows.Add(new(d.Id, "Ошибка", "Прибор не подключён к сети", $"{d.Category}: {d.Name}"));
        foreach (var c in net.Orphans) rows.Add(new(c.Id, "Ошибка", "Группа без щита", $"Группа {c.Input.Number} {c.Input.Name}"));
        foreach (var c in net.AllCircuits)
        {
            var r = EomCalc.Select(c.Input, settings, catalog);
            string name = EomSettings.Mark(settings.GroupMask, c.Input.Panel, c.Input.Number);
            if (!r.Ok) rows.Add(new(c.Id, "Ошибка", "Подбор невозможен", $"{name}: {r.Problem}"));
            if (c.RatingA > 0 && c.RatingA < r.CurrentA) rows.Add(new(c.Id, "Ошибка", "Автомат меньше расчётного тока", $"{name}: In {c.RatingA:0} А < Iр {r.CurrentA:0.#} А"));
            var chosen = catalog.Cables.FirstOrDefault(x => x.Name == c.Cable);
            if (chosen != null && c.RatingA > 0 && chosen.AllowedCurrent < c.RatingA) rows.Add(new(c.Id, "Ошибка", "Кабель не защищён автоматом", $"{name}: Iдоп {chosen.AllowedCurrent:0} А < In {c.RatingA:0} А"));
            if (chosen != null)
            {
                double drop = EomCalc.VoltageDrop(r.CurrentA, r.CableLengthM, chosen, c.Input.PowerFactor, c.Input.Poles, settings);
                if (drop > settings.VoltageDropLimit) rows.Add(new(c.Id, "Ошибка", "Превышение ΔU", $"{name}: {drop:0.##}% > {settings.VoltageDropLimit:0.##}%"));
            }
            if (c.Input.LengthM <= 0) rows.Add(new(c.Id, "Предупреждение", "Нет длины группы", $"{name}: Revit не рассчитал длину — проверьте путь цепи"));
        }
        if (rows.Count == 0) rows.Add(new(null, "OK", "Ошибок не найдено", ""));
        TableWindow.Show("Мастер проверок",
            "Проверяются подключение приборов, группы без щита, автоматы и сечения, потеря напряжения. Несрабатывание автомата при КЗ, переполнение лотков и разрывы трасс — в разработке. Двойной щелчок — показать в модели.",
            ["Уровень", "Проверка", "Описание"], rows, ui);
        return Result.Succeeded;
    }
}

[Transaction(TransactionMode.Manual)]
public sealed class SingleLineCommand : EomCommand
{
    protected override Result Run(UIDocument ui)
    {
        var doc = ui.Document; var settings = EomStore.Settings(doc);
        var panels = Network.Read(doc, settings).Panels.Where(p => p.Circuits.Count > 0).ToList();
        if (panels.Count == 0) { TaskDialog.Show("BotPlus ЭОМ", "В проекте нет щитов с подключёнными группами. Выделите приборы на виде и нажмите «Подключить к панели» на плавающей панели."); return Result.Cancelled; }
        var window = EomUi.Window("Однолинейная схема", 480, 260);
        var list = new ComboBox { Width = 300, ItemsSource = panels.Select(p => $"{p.Name} — групп: {p.Circuits.Count}").ToList(), SelectedIndex = 0 };
        var sheet = new CheckBox { Content = "Разместить на новом листе", IsChecked = true, Margin = new System.Windows.Thickness(0, 8, 0, 0) };
        var body = new StackPanel(); body.Children.Add(EomUi.Row("Щит", list)); body.Children.Add(sheet);
        bool ok = false;
        EomUi.Layout(window, body, EomUi.Hint("Создаётся чертёжный вид: шина, отходящие линии с аппаратами и таблица групп по данным ЭТМ."),
            EomUi.Buttons(EomUi.Button("Создать", () => { ok = true; window.Close(); }, true), EomUi.Button("Отмена", window.Close)));
        window.ShowDialog();
        if (!ok) return Result.Cancelled;
        using var t = new Transaction(doc, "ЭОМ: однолинейная схема"); t.Start();
        var view = SingleLine.Draw(doc, panels[list.SelectedIndex], settings, EomCatalog.Load());
        View target = sheet.IsChecked == true ? SingleLine.PlaceOnSheet(doc, view) : view;
        t.Commit();
        ui.ActiveView = target;
        return Result.Succeeded;
    }
}

[Transaction(TransactionMode.ReadOnly)]
public sealed class JournalCommand : EomCommand
{
    protected override Result Run(UIDocument ui)
    {
        var doc = ui.Document; var settings = EomStore.Settings(doc); var catalog = EomCatalog.Load();
        var net = Network.Read(doc, settings);
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "CSV для Excel (*.csv)|*.csv",
            FileName = $"{BotPlus.Shared.OutputPaths.ProjectName(doc.Title)} — кабельный журнал.csv", InitialDirectory = BotPlus.Shared.OutputPaths.DirectoryFor("ЭОМ") };
        if (dialog.ShowDialog() != true) return Result.Cancelled;
        static string Q(string v) => v.Contains(';') || v.Contains('"') ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
        var csv = new StringBuilder();
        csv.AppendLine("Кабельный журнал");
        csv.AppendLine("Марка кабеля;Откуда;Куда;Кабель;Длина с запасом, м;Автомат;Pу, кВт;Iр, А;ΔU, %");
        foreach (var c in net.AllCircuits)
        {
            var r = EomCalc.Select(c.Input, settings, catalog);
            string cable = c.Cable.Length > 0 ? c.Cable : r.Cable?.Name ?? "";
            string to = string.Join(", ", c.Devices.Select(d => d.Name).Distinct().Take(3)) + (c.Devices.Count > 3 ? " …" : "");
            csv.AppendLine(string.Join(";", new[] { EomSettings.Mark(settings.CableMask, c.Input.Panel, c.Input.Number), c.Input.Panel, to, cable, r.CableLengthM.ToString("0.#"),
                c.RatingA > 0 ? $"{c.RatingA:0} А" : r.Breaker?.Name ?? "", (c.Input.ActivePowerW / 1000).ToString("0.###"), r.CurrentA.ToString("0.#"), r.VoltageDrop.ToString("0.##") }.Select(Q)));
        }
        csv.AppendLine();
        csv.AppendLine("Таблица щитов");
        csv.AppendLine("Щит;Групп;Pр, кВт;Qр, квар;Sр, кВА");
        foreach (var p in net.Panels)
        {
            var load = EomCalc.PanelLoad(p.Circuits.Select(c => c.Input));
            csv.AppendLine(string.Join(";", Q(p.Name), p.Circuits.Count, (load.P / 1000).ToString("0.###"), (load.Q / 1000).ToString("0.###"), (load.S / 1000).ToString("0.###")));
        }
        File.WriteAllText(dialog.FileName, csv.ToString(), new UTF8Encoding(true));
        TaskDialog.Show("BotPlus ЭОМ", $"Кабельный журнал сохранён: {dialog.FileName}\nГрупп: {net.AllCircuits.Count()}, щитов: {net.Panels.Count}.");
        return Result.Succeeded;
    }
}
