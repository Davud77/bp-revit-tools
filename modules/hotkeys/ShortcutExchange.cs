using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace BotPlus.Hotkeys;

internal static class ShortcutExchange
{
    internal static (ShortcutBinding[] Bindings, int Unsupported) ReadRevitXml(string file)
    {
        using var reader = XmlReader.Create(file, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            MaxCharactersInDocument = 16_000_000
        });
        var root = XDocument.Load(reader).Root;
        if (root?.Name != "Shortcuts") throw new InvalidDataException("Ожидается файл Revit KeyboardShortcuts.xml.");
        var result = new List<ShortcutBinding>();
        int unsupported = 0;
        foreach (var item in root.Elements("ShortcutItem"))
        {
            string? id = (string?)item.Attribute("CommandId");
            if (string.IsNullOrWhiteSpace(id)) continue;
            var keys = ((string?)item.Attribute("Shortcuts") ?? "").Split('#', StringSplitOptions.RemoveEmptyEntries);
            foreach (string text in keys)
            {
                if (Shortcut.TryParse(text, out var shortcut)) result.Add(new(shortcut.ToString(), id, true));
                else unsupported++;
            }
        }
        return ([.. result], unsupported);
    }

    internal static void WriteRevitXml(string file, IEnumerable<ShortcutBinding> bindings, IEnumerable<CommandChoice> commands)
    {
        var choices = commands.ToDictionary(command => command.Id, StringComparer.Ordinal);
        var root = new XElement("Shortcuts");
        foreach (var group in bindings.Where(binding => binding.Enabled).GroupBy(binding => binding.CommandId))
        {
            choices.TryGetValue(group.Key, out var command);
            root.Add(new XElement("ShortcutItem",
                new XAttribute("CommandId", group.Key),
                new XAttribute("CommandName", command?.Title ?? group.Key),
                new XAttribute("Paths", command?.Paths ?? ""),
                new XAttribute("Shortcuts", string.Join("#", group.Select(binding => AsRevitKey(binding.Keys))))));
        }

        string pending = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            new XDocument(root).Save(pending);
            File.Move(pending, file, overwrite: true);
        }
        finally { File.Delete(pending); }
    }

    static string AsRevitKey(string value)
    {
        if (!Shortcut.TryParse(value, out var shortcut)) return value;
        string key = shortcut.Keys;
        return key.Length > 1 && key[0] == 'F' && key[1..].All(char.IsAsciiDigit)
            ? value[..^key.Length] + "Fn" + key[1..]
            : value.Replace(Shortcut.Space, ' ');
    }
}
