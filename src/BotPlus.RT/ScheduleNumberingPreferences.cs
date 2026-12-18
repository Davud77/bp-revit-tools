using System.IO;
using System.Text.Json;

namespace BotPlus.RT;

internal sealed record ScheduleNumberingPreferences(long ParameterId, string ParameterName, long? SortId, string? SortName, bool SelectedOnly)
{
    internal static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "BotPlus RT", "schedule-numbering.json");

    internal static ScheduleNumberingPreferences? Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<ScheduleNumberingPreferences>(File.ReadAllText(path)) is { ParameterName.Length: > 0 } preferences
                ? preferences : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    internal NumberingParameter? FindParameter(IReadOnlyList<NumberingParameter> choices)
    {
        var matches = choices.Where(item => item.Name == ParameterName).ToArray();
        return matches.FirstOrDefault(item => item.Id == ParameterId) ?? (matches.Length == 1 ? matches[0] : null);
    }

    internal NumberingSortParameter? FindSort(IReadOnlyList<NumberingSortParameter> choices)
    {
        if (SortId == null) return null;
        var matches = choices.Where(item => item.Name == SortName).ToArray();
        return matches.FirstOrDefault(item => item.Id == SortId) ?? (matches.Length == 1 ? matches[0] : null);
    }
}
