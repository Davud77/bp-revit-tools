namespace BotPlus.RT;

internal sealed class ViewManagerRow(long id, string name, string kind, string level, string template,
    string sheets, string restriction, IReadOnlyDictionary<long, string> filters)
{
    internal long Id => id;
    internal string Original { get; } = name;
    public string Name { get; set; } = name;
    public string Kind => kind;
    public string Level => level;
    public string Template => template;
    public string Sheets => sheets;
    public string Restriction => restriction;
    public bool Marked { get; set; }
    internal HashSet<long> Assigned { get; } = [];
    internal Dictionary<long, bool> Changes { get; } = [];
    internal int CopyMode { get; set; } = -1;
    public string Copies => CopyMode switch { 0 => "Обычная", 1 => "С деталями", 2 => "Зависимая", _ => "" };
    public string FilterNames => string.Join(", ", Assigned.Where(HasFilter)
        .Concat(Changes.Where(p => p.Value).Select(p => p.Key)).Select(key => filters.GetValueOrDefault(key)));
    public string State => string.Join(", ", new[] { Name.Trim() != Original ? "Имя" : "",
        Changes.Count > 0 ? "Фильтры" : "", Copies }.Where(s => s.Length > 0));
    internal bool HasFilter(long key) => Changes.GetValueOrDefault(key, Assigned.Contains(key));
    internal void SetFilter(long key, bool add)
    {
        if (restriction.Length != 0 || !filters.ContainsKey(key)) return;
        if (Assigned.Contains(key) == add) Changes.Remove(key);
        else Changes[key] = add;
    }

    internal bool Matches(string query, string? type, string? floor, string? style, int placement, long? filter) =>
        (type == null || type == Kind) && (floor == null || floor == Level) &&
        (style == null || style == Template) && (placement == 0 || (placement == 1) == (Sheets.Length > 0)) &&
        (filter == null || HasFilter(filter.Value)) &&
        (query.Length == 0 || $"{Name} {Kind} {Level} {Template} {Sheets} {FilterNames}".Contains(query, StringComparison.OrdinalIgnoreCase));
}
