using Autodesk.Revit.DB;
using static Autodesk.Revit.DB.BuiltInParameter;

namespace BotPlus.RT;

internal static class SelectionReader
{
    static string Mm(double feet) => UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters).ToString("0.##");

    internal static SelectionRow Read(Document doc, ElementId id)
    {
        var systems = new HashSet<string>();
        var sizes = new HashSet<string>();
        var familyName = "Без семейства";
        var category = "Без категории";
        void AddSystem(string? name)
        {
            if (!string.IsNullOrWhiteSpace(name)) systems.Add(name.Trim());
        }
        void AddSize(double diameter, double width, double height)
        {
            if (diameter > 0) sizes.Add("Ø" + Mm(diameter));
            else if (width > 0 && height > 0) sizes.Add(Mm(width) + "×" + Mm(height));
        }
        try
        {
            var element = doc.GetElement(id);
            category = element.Category?.Name ?? category;
            var type = doc.GetElement(element.GetTypeId()) as ElementType;
            if (!string.IsNullOrWhiteSpace(type?.FamilyName)) familyName = type.FamilyName;
            foreach (var key in new[] { RBS_PIPING_SYSTEM_TYPE_PARAM, RBS_DUCT_SYSTEM_TYPE_PARAM })
            {
                var p = element.get_Parameter(key);
                if (p?.HasValue != true) continue;
                if (p.StorageType == StorageType.ElementId)
                    AddSystem(doc.GetElement(p.AsElementId())?.Name);
                else AddSystem(p.AsValueString() ?? p.AsString());
            }
            double Length(BuiltInParameter key) =>
                element.get_Parameter(key) is { HasValue: true, StorageType: StorageType.Double } p ? p.AsDouble() : 0;
            AddSize(Math.Max(Length(RBS_PIPE_DIAMETER_PARAM), Length(RBS_CURVE_DIAMETER_PARAM)),
                Length(RBS_CURVE_WIDTH_PARAM), Length(RBS_CURVE_HEIGHT_PARAM));

            // A reducer or a multi-system family can belong to several choices.
            var manager = element switch
            {
                FamilyInstance family => family.MEPModel?.ConnectorManager,
                MEPCurve curve when sizes.Count == 0 || systems.Count == 0 => curve.ConnectorManager,
                _ => null
            };
            if (manager != null)
                foreach (Connector connector in manager.Connectors)
                {
                    try
                    {
                        if (connector.ConnectorType == ConnectorType.Logical) continue;
                        if (connector.Shape == ConnectorProfileType.Round) AddSize(2 * connector.Radius, 0, 0);
                        else if (connector.Shape is ConnectorProfileType.Rectangular or ConnectorProfileType.Oval)
                            AddSize(0, connector.Width, connector.Height);
                        if (connector.MEPSystem is { } system) AddSystem(doc.GetElement(system.GetTypeId())?.Name);
                    }
                    catch (Exception error) { System.Diagnostics.Trace.WriteLine(error.Message); }
                }
            if (systems.Count == 0)
                foreach (var name in new[] { "ADSK_Система_Тип", "Тип системы", "System Type" })
                {
                    var p = element.LookupParameter(name);
                    AddSystem(p?.AsString() ?? p?.AsValueString());
                    if (systems.Count > 0) break;
                }
            if (sizes.Count == 0)
                foreach (var source in new[] { element, type })
                {
                    if (source == null) continue;
                    foreach (var name in new[] { "Диаметр", "Diameter", "Номинальный диаметр", "Nominal Diameter" })
                        if (source.LookupParameter(name) is { StorageType: StorageType.Double, HasValue: true } p &&
                            p.Definition.GetDataType() == SpecTypeId.Length && p.AsDouble() > 0)
                        {
                            AddSize(p.AsDouble(), 0, 0);
                            break;
                        }
                    if (sizes.Count > 0) break;
                }
        }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine(error.Message); }
        return new(id.Value, category, familyName, systems.ToArray(), sizes.ToArray());
    }
}
