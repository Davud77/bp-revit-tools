using System.Diagnostics;
using System.Reflection;
using Autodesk.Revit.UI;
using UIFramework;

namespace BotPlus.Hotkeys;

internal static class CommandCatalog
{
    internal const string Tab = "BotPlus RT";
    internal const string Panel = "Горячие клавиши";
    static readonly MethodInfo? GetNativeItem = typeof(RibbonItem).GetMethod("getRibbonItem", BindingFlags.Instance | BindingFlags.NonPublic);

    internal static CommandChoice[] ReadNative(out string? warning)
    {
        warning = null;
        try
        {
            var reserved = ShortcutKeyManager.ReservedKeys.Where(item => !string.IsNullOrEmpty(item.Value))
                .ToLookup(item => item.Value, item => item.Key, StringComparer.Ordinal);
            var commands = ShortcutsHelper.Commands.Values.Where(item => !string.IsNullOrWhiteSpace(item.CommandId))
                .Select(item => new CommandChoice(
                    item.CommandId, Clean(item.CommandName, item.CommandId), item.CommandPaths ?? "",
                    item.Shortcuts.Concat(reserved[item.CommandId]).Where(key => !string.IsNullOrWhiteSpace(key))
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                    Native: true, Reserved: item.IsReserved)).ToArray();
            if (commands.Length > 0) return commands;
        }
        catch (Exception error) { Trace.WriteLine(error); }
        warning = "Revit не предоставил штатный каталог. Показаны команды, доступные через API.";
        return [];
    }

    internal static CommandChoice[] Read(UIApplication app, out string? warning)
    {
        var choices = ReadNative(out warning).ToDictionary(item => item.Id, StringComparer.Ordinal);
        if (choices.Count == 0)
        {
            foreach (var command in Enum.GetValues<PostableCommand>())
            {
                var id = RevitCommandId.LookupPostableCommandId(command);
                if (id != null) choices.TryAdd(id.Name, new(id.Name, command.ToString(), "Revit API", []));
            }
        }

        foreach (var panel in app.GetRibbonPanels(Tab).Where(panel => panel.Name is not ("Избранное" or Panel)))
        {
            var items = panel.GetItems();
            var buttons = items.OfType<PushButton>().Concat(items.OfType<PulldownButton>().SelectMany(menu => menu.GetItems()));
            foreach (var button in buttons)
            {
                var native = GetNativeItem?.Invoke(button, null) as Autodesk.Windows.RibbonItem;
                if (string.IsNullOrEmpty(native?.Id)) continue;
                var id = RevitCommandId.LookupCommandId(native.Id);
                if (id == null || choices.ContainsKey(id.Name)) continue;
                choices.TryAdd(id.Name, new(id.Name, Clean(button.ItemText, button.Name), $"{Tab} › {panel.Name}", []));
            }
        }
        return choices.Values.OrderBy(choice => choice.Title, StringComparer.Create(new("ru-RU"), true)).ToArray();
    }

    internal static string[] ReservedKeys()
    {
        try { return ShortcutKeyManager.ReservedKeys.Keys.ToArray(); }
        catch (Exception error) { Trace.WriteLine(error); return []; }
    }

    static string Clean(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Replace('\n', ' ').Trim();
}

