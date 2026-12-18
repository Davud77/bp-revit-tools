namespace BotPlus.RT;

internal sealed record SelectionRow(long Id, string Category, string Family, string[] Systems, string[] Sizes)
{
    internal string[] Values(int column) => column switch
    {
        0 => [Category],
        1 => [Family],
        2 => Systems.Length == 0 ? ["Без системы"] : Systems,
        _ => Sizes.Length == 0 ? ["Без размера"] : Sizes
    };
}

internal sealed class SelectionFilters(SelectionRow[] rows)
{
    internal readonly HashSet<string>[] Choices = [new(), new(), new(), new()];
    internal int Total => rows.Length;
    internal bool Active => Choices.Any(set => set.Count > 0);

    bool Matches(SelectionRow row, int except = -1)
    {
        for (int i = 0; i < Choices.Length; i++)
            if (i != except && Choices[i].Count != 0 && !Choices[i].Overlaps(row.Values(i)))
                return false;
        return true;
    }

    internal long[] Result() => rows.Where(row => Matches(row)).Select(row => row.Id).ToArray();

    internal IEnumerable<(string Value, int Count)> Options(int column)
    {
        var counts = rows.Where(row => Matches(row, column)).SelectMany(row => row.Values(column))
            .GroupBy(value => value).ToDictionary(group => group.Key, group => group.Count());
        foreach (var value in Choices[column]) counts.TryAdd(value, 0);
        return counts.Select(pair => (Value: pair.Key, Count: pair.Value))
            .OrderBy(pair => column == 3 ? Dimension(pair.Value, 0) : 0)
            .ThenBy(pair => column == 3 ? Dimension(pair.Value, 1) : 0)
            .ThenBy(pair => pair.Value);
    }

    static double Dimension(string value, int index) =>
        double.TryParse(value.TrimStart('Ø').Split('×').ElementAtOrDefault(index), out double number)
            ? number : double.MaxValue;

    internal void Reset()
    {
        foreach (var set in Choices) set.Clear();
    }
}
