using System.ComponentModel;
using System.IO;
using System.Numerics;
using System.Text.RegularExpressions;

namespace BotPlus.RT;

internal sealed class SheetRow(long id, string number, string name) : INotifyPropertyChanged
{
    internal long Id => id;
    internal long? CreatedId { get; set; }
    public SheetRow Row => this;
    internal string OriginalNumber { get; } = number;
    internal string OriginalName { get; } = name;
    internal long CollectionId { get; init; } = -1;
    internal long? BlockId { get; init; }
    internal long? SourceId { get; init; }
    internal int DuplicateMode { get; init; }
    internal bool Changed => Id == 0 || Number != OriginalNumber || Name != OriginalName || Edits.Any();
    internal long? InstanceId { get; set; }
    readonly Dictionary<string,string> original = [];
    readonly Dictionary<string,string> values = [];
    public Dictionary<string,bool> Writable { get; } = SheetList.Labels.Keys.ToDictionary(k => k, _ => true);
    internal IEnumerable<string> Edits => SheetList.Labels.Keys.Where(k =>
        Writable[k] && this[k] != original.GetValueOrDefault(k, ""));

    internal string Initial(string key) => original.GetValueOrDefault(key, "");
    internal void Load(string key, string value, bool writable)
    {
        original[key] = values[key] = value;
        Writable[key] = writable;
    }

    public string this[string key]
    {
        get => key switch { "Number" => Number, "Name" => Name, _ => values.GetValueOrDefault(key, "") };
        set
        {
            if (key == "Number") Number = value;
            else if (key == "Name") Name = value;
            else values[key] = value ?? "";
            PropertyChanged?.Invoke(this, new("Item[]"));
        }
    }
    public string Number { get; set; } = number;
    public string Name { get; set; } = name;
    public string Block { get; init; } = "—";
    public string Group { get; set; } = "Без коллекции";
    public string State => SourceId != null ? "Копия" : Id == 0 ? "Новый" : "";
    public int? Width { get; init; }
    public int? Height { get; init; }
    public string Orientation => Width == null || Height == null ? "—" : Width == Height ? "Квадрат" :
        Width > Height ? "Альбомная" : "Книжная";
    public string Color { get; set; } = "Из настроек";
    public Dictionary<string,string> Fields { get; } = [];
    bool marked;
    public bool Marked
    {
        get => marked;
        set
        {
            if (marked == value) return;
            marked = value;
            PropertyChanged?.Invoke(this, new(nameof(Marked)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

internal static class SheetList
{
    [System.Runtime.InteropServices.DllImport("shlwapi.dll", EntryPoint = "StrCmpLogicalW", ExactSpelling = true,
        CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    internal static extern int Compare(string? left, string? right);

    internal static int DefaultOrder(SheetRow a, SheetRow b)
    {
        int group = Compare(a.Group, b.Group);
        if (group != 0) return group;
        int section = Compare(a["Section"], b["Section"]);
        return section != 0 ? section : Compare(a.Number, b.Number);
    }

    internal static readonly Dictionary<string,string> Labels = new()
    {
        ["Section"] = "Раздел проекта", ["Stage"] = "Стадия", ["Format"] = "Формат А",
        ["Factor"] = "Кратность", ["Portrait"] = "Книжная ориентация", ["Custom"] = "Нестандартный размер"
    };

    internal static string Next(string key, string source, int offset, bool copy)
    {
        if (copy || key is not ("Number" or "Name")) return source;
        var digits = Regex.Match(source, "[0-9]+", RegexOptions.RightToLeft);
        if (!digits.Success) return source;
        var next = (BigInteger.Parse(digits.Value) + offset).ToString().PadLeft(digits.Length, '0');
        return source[..digits.Index] + next + source[(digits.Index + digits.Length)..];
    }

    internal static int AsInteger(string key, string text)
    {
        if (key == "Portrait" && text is "Книжная" or "Альбомная") return text == "Книжная" ? 1 : 0;
        if (key == "Custom" && text is "Да" or "Нет") return text == "Да" ? 1 : 0;
        if (key == "Format") text = text.Trim().TrimStart('A', 'А', 'a', 'а');
        if (int.TryParse(text, out var n) && (key == "Format" && n >= 0 || key == "Factor" && n >= 1)) return n;
        throw new InvalidOperationException($"Проверьте поле «{Labels[key]}» — значение «{text}» недопустимо.");
    }

    static bool Hidden(char c) => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format ||
        c is '\u00a0' or '\u202f' or '\u2007' or '\u034f' or '\u2800' or '\u3164' ||
        c >= '\u2000' && c <= '\u200a';

    internal static string Visible(string value) => new(value.Where(c => !Hidden(c)).ToArray());
    internal static string? Suggest(string number, IEnumerable<string> existing)
    {
        string clean = Visible(number.Trim());
        var used = existing.Select(s => s.Trim()).Where(s => Visible(s).Equals(clean, StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (used.Count == 0) return null;
        foreach (char symbol in "\u200b\u200c\u200d\u2060\u200e\u200f")
            if (!used.Contains(clean + symbol)) return clean + symbol;
        string candidate = clean + "\u200b\u200b";
        while (used.Contains(candidate)) candidate += "\u200b";
        return candidate;
    }

    internal static void Validate(IEnumerable<SheetRow> rows)
    {
        foreach (var collection in rows.GroupBy(r => r.CollectionId))
        {
            var numbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in collection)
            {
                foreach (var key in row.Edits.Where(k => k is not ("Section" or "Stage")))
                    AsInteger(key, row[key]);
                if (string.IsNullOrWhiteSpace(Visible(row.Number)) || string.IsNullOrWhiteSpace(row.Name))
                    throw new InvalidOperationException("Заполните номер и название каждого листа.");
                if (!numbers.Add(row.Number.Trim()))
                    throw new InvalidOperationException($"Повторяется номер листа «{row.Number}» в одной коллекции.");
            }
        }
    }

    internal static string FileStem(string text, HashSet<string> used)
    {
        var stem = new string(text.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
        stem = stem[..Math.Min(stem.Length, 110)].Trim().TrimEnd('.');
        if (stem.Length == 0) stem = "Лист";
        var unique = stem;
        for (int i = 2; !used.Add(unique); i++) unique = $"{stem} ({i})";
        return unique;
    }
}
