namespace BotPlus.Hotkeys;

internal sealed record CommandChoice(string Id, string Title, string Paths, string[] NativeKeys, bool Native = false, bool Reserved = false);

internal sealed class AssignmentRules
{
    readonly Dictionary<string, CommandChoice> commands;
    readonly HashSet<Shortcut> reserved = [];
    readonly List<(Shortcut Key, CommandChoice Command)> stock = [];

    internal AssignmentRules(IEnumerable<CommandChoice> catalog, IEnumerable<string> reservedKeys)
    {
        commands = catalog.ToDictionary(command => command.Id, StringComparer.Ordinal);
        foreach (string key in reservedKeys)
            if (Shortcut.TryParse(key, out var shortcut)) reserved.Add(shortcut);
        foreach (var command in commands.Values)
            foreach (string key in command.NativeKeys)
                if (Shortcut.TryParse(key, out var shortcut)) stock.Add((shortcut, command));
    }

    internal string? Check(string commandId, Shortcut key)
    {
        if (!commands.TryGetValue(commandId, out var command)) return "Команда отсутствует в текущем каталоге Revit.";
        if (command.Reserved || reserved.Contains(key)) return "Команда или сочетание зарезервировано Revit.";

        foreach (var item in stock)
            if (key == item.Key && item.Command.Id != commandId)
                return $"Это сочетание используется в Revit командой «{item.Command.Title}».";
        if (!key.IsSequence || stock.Any(item => item.Key == key && item.Command.Id == commandId)) return null;
        foreach (var item in stock)
            if (item.Key.IsSequence && item.Key.Keys[0] == key.Keys[0])
                return $"Выберите другое начало или добавьте модификатор. В Revit есть последовательность «{item.Key}».";
        return null;
    }

    internal HashSet<Shortcut> EnglishSequencesAlreadyAssigned(IEnumerable<ShortcutBinding> bindings)
    {
        var result = new HashSet<Shortcut>();
        foreach (var binding in bindings)
            if (Shortcut.TryParse(binding.Keys, out var shortcut) && shortcut.IsSequence &&
                stock.Any(item => item.Key == shortcut && item.Command.Id == binding.CommandId))
                result.Add(shortcut);
        return result;
    }

    internal ShortcutBinding[] RussianNativeSequences()
    {
        var sequences = stock.Where(item => item.Key.IsSequence && item.Command.Native).ToLookup(item => item.Key);
        var aliases = new List<ShortcutBinding>();
        foreach (var sequence in sequences)
        {
            var choices = sequence.Select(item => item.Command).DistinctBy(command => command.Id).ToArray();
            if (choices.Length != 1 || choices[0].Reserved || reserved.Contains(sequence.Key)) continue;
            if (sequences.Any(other => other.Key != sequence.Key &&
                (sequence.Key.Keys.StartsWith(other.Key.Keys, StringComparison.Ordinal) ||
                 other.Key.Keys.StartsWith(sequence.Key.Keys, StringComparison.Ordinal)))) continue;
            aliases.Add(new(sequence.Key.ToString(), choices[0].Id, true));
        }
        return [.. aliases];
    }
}
