namespace BotPlus.Hotkeys;

internal sealed class ShortcutMatcher(IEnumerable<ShortcutBinding> bindings, IReadOnlySet<Shortcut>? nativeEnglish = null)
{
    const long TimeoutMilliseconds = 1800;
    readonly Dictionary<Shortcut, string> commands = ReadEnabled(bindings);
    string prefix = "";
    long lastStroke;
    bool lastRussian;

    internal void Reset() => prefix = "";

    internal bool Match(Shortcut stroke, bool russian, long now, out string? command)
    {
        command = null;
        if (stroke.Modifiers != ShortcutModifiers.None || stroke.Keys.Length != 1)
        {
            Reset();
            return commands.TryGetValue(stroke, out command);
        }
        if (russian != lastRussian || now - lastStroke >= TimeoutMilliseconds) Reset();
        lastStroke = now;
        lastRussian = russian;
        string keys = prefix + stroke.Keys;
        if (FindSequence(keys, russian, out command)) return true;
        if (prefix.Length > 0 && FindSequence(stroke.Keys, russian, out command)) return true;
        Reset();
        return false;
    }

    bool FindSequence(string keys, bool russian, out string? command)
    {
        command = null;
        bool matchedPrefix = false;
        foreach (var (shortcut, id) in commands)
        {
            if (!shortcut.IsSequence || (!russian && nativeEnglish?.Contains(shortcut) == true) ||
                !shortcut.Keys.StartsWith(keys, StringComparison.Ordinal)) continue;
            if (keys == shortcut.Keys)
            {
                command = id;
                Reset();
                return true;
            }
            matchedPrefix = true;
        }
        if (matchedPrefix) prefix = keys;
        return matchedPrefix;
    }

    static Dictionary<Shortcut, string> ReadEnabled(IEnumerable<ShortcutBinding> bindings)
    {
        var result = new Dictionary<Shortcut, string>();
        foreach (var binding in bindings)
            if (binding.Enabled && Shortcut.TryParse(binding.Keys, out var key))
                result.Add(key, binding.CommandId);
        return result;
    }
}
