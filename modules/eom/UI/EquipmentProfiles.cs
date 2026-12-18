using Autodesk.Revit.DB;
using static Autodesk.Revit.DB.BuiltInCategory;

namespace BotPlus.Eom;

internal static class EquipmentProfiles
{
    internal const string Custom = "Пользовательский";
    internal static readonly Dictionary<string, BuiltInCategory[]> Groups = new()
    {
        ["АР"] = [OST_Doors, OST_Windows, OST_Furniture, OST_FurnitureSystems, OST_Casework,
            OST_SpecialityEquipment, OST_Entourage, OST_Planting, OST_Columns, OST_PlumbingFixtures,
            OST_DoorTags, OST_WindowTags, OST_RoomTags],
        ["КР"] = [OST_StructuralColumns, OST_StructuralFraming, OST_StructuralFoundation,
            OST_StructuralStiffener, OST_Rebar, OST_StructuralColumnTags, OST_StructuralFramingTags,
            OST_StructuralFoundationTags, OST_RebarTags],
        ["ОВ"] = [OST_MechanicalEquipment, OST_MechanicalControlDevices, OST_DuctTerminal,
            OST_DuctAccessory, OST_DuctFitting, OST_PipeAccessory, OST_PipeFitting, OST_DuctTags,
            OST_DuctTerminalTags, OST_DuctAccessoryTags, OST_DuctFittingTags, OST_MechanicalEquipmentTags,
            OST_PipeTags, OST_PipeAccessoryTags, OST_PipeFittingTags],
        ["ВК"] = [OST_PlumbingFixtures, OST_PlumbingEquipment, OST_PipeAccessory, OST_PipeFitting,
            OST_Sprinklers, OST_MechanicalEquipment, OST_PlumbingFixtureTags, OST_SprinklerTags,
            OST_PipeTags, OST_PipeAccessoryTags, OST_PipeFittingTags, OST_MechanicalEquipmentTags],
        ["СС"] = [OST_CommunicationDevices, OST_DataDevices, OST_FireAlarmDevices, OST_SecurityDevices,
            OST_TelephoneDevices, OST_NurseCallDevices, OST_CableTrayFitting, OST_ConduitFitting,
            OST_CommunicationDeviceTags, OST_DataDeviceTags, OST_FireAlarmDeviceTags,
            OST_SecurityDeviceTags, OST_TelephoneDeviceTags, OST_NurseCallDeviceTags],
        ["ЭОМ"] = [OST_ElectricalFixtures, OST_LightingFixtures, OST_LightingDevices, OST_ElectricalEquipment,
            OST_CableTrayFitting, OST_ConduitFitting, OST_ElectricalFixtureTags, OST_LightingFixtureTags,
            OST_LightingDeviceTags, OST_ElectricalEquipmentTags, OST_CableTrayTags, OST_ConduitTags]
    };

    internal static HashSet<BuiltInCategory> Resolve(string name, IEnumerable<BuiltInCategory> custom) =>
        Groups.TryGetValue(name, out var group)
            ? [.. group, OST_GenericModel, OST_GenericAnnotation, OST_DetailComponents]
            : custom.ToHashSet();
}
