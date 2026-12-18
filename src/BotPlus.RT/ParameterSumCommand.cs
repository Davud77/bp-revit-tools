using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System.Windows.Interop;

namespace BotPlus.RT;

[Transaction(TransactionMode.ReadOnly)]
public sealed class ParameterSumCommand : IExternalCommand
{
    static ParameterSumWindow? window;

    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        var ui = data.Application;
        if (window != null)
        {
            window.Activate();
            Refresh(ui, window);
            return Result.Succeeded;
        }
        var handler = new RefreshHandler();
        var request = ExternalEvent.Create(handler);
        try
        {
            var dialog = new ParameterSumWindow(SumPreferences.PathName, () =>
                request.Raise() is ExternalEventRequest.Accepted or ExternalEventRequest.Pending);
            new WindowInteropHelper(dialog) { Owner = ui.MainWindowHandle };
            window = handler.Target = dialog;
            dialog.Closed += (_,_) =>
            {
                window = handler.Target = null;
                request.Dispose();
            };
            dialog.Show();
            Refresh(ui, dialog);
            return Result.Succeeded;
        }
        catch (Exception error)
        {
            if (handler.Target is { } dialog) dialog.Close();
            else request.Dispose();
            message = "Ошибка при открытии окна расчёта. " + error.GetBaseException().Message;
            return Result.Failed;
        }
    }

    sealed class RefreshHandler : IExternalEventHandler
    {
        internal ParameterSumWindow? Target;
        public string GetName() => "BotPlus RT • Сумма параметров";
        public void Execute(UIApplication app)
        {
            if (Target is { } target) Refresh(app, target);
        }
    }

    static void Refresh(UIApplication app, ParameterSumWindow target)
    {
        try
        {
            var active = app.ActiveUIDocument;
            var ids = active?.Selection.GetElementIds();
            if (active == null || ids == null || ids.Count == 0)
            {
                target.ShowTotals([], 0, 0);
                return;
            }
            var reader = new ParameterSumReader(active.Document);
            target.ShowTotals(reader.Read(ids), ids.Count, reader.Skipped);
        }
        catch (Exception error) { target.Error(error.Message); }
    }
}

internal sealed class ParameterSumReader(Document doc)
{
    readonly Units units = doc.GetUnits();
    readonly Dictionary<string, ParameterTotal> totals = [];
    readonly Dictionary<string, (ForgeTypeId? Id, string Label)> formats = [];
    internal int Skipped { get; private set; }

    internal ParameterTotal[] Read(ICollection<ElementId> ids)
    {
        var types = new Dictionary<ElementId,int>();
        foreach (var id in ids)
        {
            if (doc.GetElement(id) is not { } element) { Skipped++; continue; }
            Collect(element, false, 1);
            var type = element.GetTypeId();
            if (type != ElementId.InvalidElementId) types[type] = types.GetValueOrDefault(type) + 1;
        }
        foreach (var (id, copies) in types)
            if (doc.GetElement(id) is { } type) Collect(type, true, copies);
        return totals.Values.OrderBy(t => t.Name).ThenBy(t => t.Unit).ToArray();
    }

    void Collect(Element element, bool type, int copies)
    {
        foreach (Parameter p in element.GetOrderedParameters())
        {
            try
            {
                if (p.StorageType == StorageType.None) continue;
                var definition = p.Definition;
                var spec = definition.GetDataType();
                bool number = p.StorageType == StorageType.Double ||
                    (p.StorageType == StorageType.Integer && spec != SpecTypeId.Boolean.YesNo);
                var name = definition.Name + (type ? " (тип)" : "");
                var identity = p.IsShared ? p.GUID.ToString() : p.Id.Value < 0 ? p.Id.Value.ToString() : definition.Name;
                var key = $"{type}|{identity}|{spec.TypeId}|{p.StorageType}";
                var format = p.StorageType == StorageType.Double ? Format(spec) : (null, "");
                if (!totals.TryGetValue(key, out var total))
                    totals[key] = total = new(key, name, format.Item2);
                if (!p.HasValue) continue;
                if (number)
                {
                    double value = p.StorageType == StorageType.Integer ? p.AsInteger() : p.AsDouble();
                    if (format.Item1 != null) value = UnitUtils.ConvertFromInternalUnits(value, format.Item1);
                    total.Add(value, copies);
                }
                else
                {
                    var value = p.StorageType == StorageType.String ? p.AsString() : p.AsValueString();
                    if (p.StorageType == StorageType.ElementId && string.IsNullOrWhiteSpace(value))
                        value = doc.GetElement(p.AsElementId())?.Name;
                    if (!string.IsNullOrWhiteSpace(value)) total.AddText(value, copies);
                }
            }
            catch (Exception error)
            {
                Skipped += copies;
                System.Diagnostics.Trace.WriteLine(error.Message);
            }
        }
    }

    (ForgeTypeId? Id, string Label) Format(ForgeTypeId spec)
    {
        if (formats.TryGetValue(spec.TypeId, out var known)) return known;
        (ForgeTypeId?, string) result;
        if (spec == SpecTypeId.Length) result = (UnitTypeId.Meters, "м");
        else if (spec == SpecTypeId.Area) result = (UnitTypeId.SquareMeters, "м²");
        else if (spec == SpecTypeId.Volume) result = (UnitTypeId.CubicMeters, "м³");
        else if (spec == SpecTypeId.Mass) result = (UnitTypeId.Kilograms, "кг");
        else if (spec == SpecTypeId.Number || !UnitUtils.IsMeasurableSpec(spec)) result = (null, "");
        else
        {
            var options = units.GetFormatOptions(spec);
            var id = options.GetUnitTypeId();
            var symbol = options.GetSymbolTypeId();
            result = (id, string.IsNullOrEmpty(symbol.TypeId) ? LabelUtils.GetLabelForUnit(id) : LabelUtils.GetLabelForSymbol(symbol));
        }
        return formats[spec.TypeId] = result;
    }
}
