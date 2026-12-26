using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace BotPlus.Hotkeys;

[Flags]
internal enum ShortcutModifiers { None = 0, Ctrl = 1, Alt = 2, Shift = 4 }

internal readonly record struct Shortcut(ShortcutModifiers Modifiers, string Keys)
{
    const string English = "QWERTYUIOP[]ASDFGHJKL;'ZXCVBNM,.`";
    const string Russian = "ЙЦУКЕНГШЩЗХЪФЫВАПРОЛДЖЭЯЧСМИТЬБЮЁ";

    internal const char Space = '␣';
    internal bool IsSequence => Modifiers == ShortcutModifiers.None && !IsFunctionKey(Keys);

    internal static bool TryParse(string? text, out Shortcut result)
    {
        result = default;
        string remainder = (text ?? "").ToUpperInvariant();
        if (remainder.EndsWith("+ ", StringComparison.Ordinal)) remainder = remainder[..^1] + Space;
        if (remainder.Contains('+')) remainder = remainder.Trim();
        var modifiers = ShortcutModifiers.None;
        while (remainder.IndexOf('+') is int split and > 0)
        {
            var flag = remainder[..split].Trim() switch
            {
                "CTRL" => ShortcutModifiers.Ctrl,
                "ALT" => ShortcutModifiers.Alt,
                "SHIFT" => ShortcutModifiers.Shift,
                _ => ShortcutModifiers.None
            };
            if (flag == ShortcutModifiers.None || modifiers.HasFlag(flag)) return false;
            modifiers |= flag;
            remainder = remainder[(split + 1)..].Trim();
        }
        if (remainder.StartsWith("FN", StringComparison.Ordinal)) remainder = "F" + remainder[2..];
        if (remainder == "ПРОБЕЛ" || modifiers != ShortcutModifiers.None && remainder == "SPACE")
            remainder = Space.ToString();
        var keys = string.Concat(remainder.Replace(' ', Space).Select(ToEnglish));
        bool valid = IsFunctionKey(keys) || (modifiers == ShortcutModifiers.None
            ? keys == "␣" || keys.Length is >= 2 and <= 5 && keys.All(IsSequenceKey)
            : keys.Length == 1 && IsChordKey(keys[0]));
        if (!valid) return false;
        result = new(modifiers, keys);
        return true;
    }

    internal static bool IsSequenceKey(char key) => key == Space || char.IsAsciiLetterUpper(key) || char.IsAsciiDigit(key) ||
        English.Contains(key) || key is '-' or '=' or '/' or '\\';
    internal static bool IsChordKey(char key) => IsSequenceKey(key) || key == '+';
    internal static char ToEnglish(char key) => Russian.IndexOf(key) is int i and >= 0 ? English[i] : key;
    static char ToRussian(char key) => English.IndexOf(key) is int i and >= 0 ? Russian[i] : key;
    static bool IsFunctionKey(string keys) =>
        keys.Length is 2 or 3 && keys[0] == 'F' && int.TryParse(keys.AsSpan(1), out int number) &&
        number is >= 1 and <= 12 && keys == $"F{number}";

    internal static string NativeRussian(string display)
    {
        if (display.Contains(' ') && TryParse(display, out var shortcut)) return shortcut.RussianText;
        int separator = display.LastIndexOf('+');
        string keys = display[(separator + 1)..];
        if (keys.Length is < 1 or > 5 || !keys.All(IsSequenceKey) || IsFunctionKey(keys) ||
            keys.StartsWith("Fn", StringComparison.OrdinalIgnoreCase)) return display;
        return display[..(separator + 1)] + string.Concat(keys.Select(ToRussian));
    }

    internal string RussianText => Format(russian: true);
    public override string ToString() => Format(russian: false);

    string Format(bool russian) =>
        (Modifiers.HasFlag(ShortcutModifiers.Ctrl) ? "Ctrl+" : "") +
        (Modifiers.HasFlag(ShortcutModifiers.Shift) ? "Shift+" : "") +
        (Modifiers.HasFlag(ShortcutModifiers.Alt) ? "Alt+" : "") +
        (russian && !IsFunctionKey(Keys) ? string.Concat(Keys.Select(ToRussian)) : Keys);
}

internal sealed record ShortcutBinding(string Keys, string CommandId, bool Enabled);

internal static class ShortcutStore
{
    static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    internal static ShortcutBinding[] Load(string path)
    {
        try { return Read(path); }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }

    internal static ShortcutBinding[] Read(string path) =>
        Validate(JsonSerializer.Deserialize<ShortcutBinding[]>(File.ReadAllText(path)) ??
                 throw new InvalidDataException("Ожидается список назначений BotPlus."));

    internal static void Save(string path, IEnumerable<ShortcutBinding> bindings)
    {
        var validated = Validate(bindings);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(pending, JsonSerializer.Serialize(validated, Format));
            File.Move(pending, path, overwrite: true);
        }
        finally { File.Delete(pending); }
    }

    internal static ShortcutBinding[] Validate(IEnumerable<ShortcutBinding> bindings)
    {
        var used = new HashSet<Shortcut>();
        var normalized = new List<ShortcutBinding>();
        foreach (var binding in bindings)
        {
            if (binding is null || !Shortcut.TryParse(binding.Keys, out var keys) || string.IsNullOrWhiteSpace(binding.CommandId))
                throw new InvalidDataException("В файле горячих клавиш есть некорректное назначение.");
            if (used.Contains(keys) || keys.IsSequence && used.Any(existing => SequencesOverlap(keys, existing)))
                throw new InvalidDataException($"Сочетание {keys} совпадает с другим назначением или начинает его.");
            used.Add(keys);
            normalized.Add(binding with { Keys = keys.ToString() });
        }
        return [.. normalized];
    }

    static bool SequencesOverlap(Shortcut first, Shortcut second) => first.IsSequence && second.IsSequence &&
        (first.Keys.StartsWith(second.Keys, StringComparison.Ordinal) || second.Keys.StartsWith(first.Keys, StringComparison.Ordinal));
}
