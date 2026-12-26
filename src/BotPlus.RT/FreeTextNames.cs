namespace BotPlus.RT;

internal static class FreeTextNames
{
    internal const string Family = "BP_M_Свободный текст";
    internal const string Type = "BP_Комментарий_20";

    static string Key(string value) => new string(value.Normalize().ToUpperInvariant()
        .Where(c => !char.IsWhiteSpace(c) && c is not ('_' or '-' or '\u200B' or '\uFEFF'))
        .ToArray()).Replace('В', 'B').Replace('Р', 'P').Replace('М', 'M');

    internal static int Rank(string name, string expected) =>
        name == expected ? 2 : Key(name) == Key(expected) ? 1 : 0;
}
