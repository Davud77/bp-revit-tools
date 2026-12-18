using System.Globalization;
using System.IO;
using System.Text.Json;

namespace BotPlus.RT;

internal sealed record SumPreferences(int Digits = 3, double Factor = 1, HashSet<string>? Selected = null)
{
    internal static string PathName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "BotPlus RT", "parameter-sum.json");

    internal static SumPreferences Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new();
            // Keep the 2.2.1 format without generating converters for a record
            // with a parameterized constructor and a HashSet inside Revit.
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new();
            int digits = 3;
            double factor = 1;
            HashSet<string>? selected = null;
            if (root.TryGetProperty("Digits", out var d) && d.ValueKind == JsonValueKind.Number &&
                d.TryGetInt32(out int n) && n is >= 0 and <= 9) digits = n;
            if (root.TryGetProperty("Factor", out var f) && f.ValueKind == JsonValueKind.Number &&
                f.TryGetDouble(out double value) && double.IsFinite(value)) factor = value;
            if (root.TryGetProperty("Selected", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                selected = [];
                foreach (var item in items.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } key)
                        selected.Add(key);
            }
            return new(digits, factor, selected);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    internal void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = File.Create(temp))
            using (var writer = new Utf8JsonWriter(file))
            {
                writer.WriteStartObject();
                writer.WriteNumber("Digits", Digits);
                writer.WriteNumber("Factor", Factor);
                if (Selected == null) writer.WriteNull("Selected");
                else
                {
                    writer.WriteStartArray("Selected");
                    foreach (var key in Selected) writer.WriteStringValue(key);
                    writer.WriteEndArray();
                }
                writer.WriteEndObject();
            }
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    internal static bool Parse(string text, out double value) =>
        double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
        && double.IsFinite(value);
}

internal sealed record SumRow(string Name, string Value, string Unit, string Adjusted, int Count);

internal sealed class ParameterTotal(string key, string name, string unit)
{
    internal string Key => key;
    internal string Name => name;
    internal string Unit => unit;
    double sum;
    int count;
    string? text;

    internal void Add(double value, int copies = 1)
    {
        sum += value * copies;
        count += copies;
    }

    internal void AddText(string value, int copies = 1)
    {
        text = text == null || text == value ? value : "Разные значения";
        count += copies;
    }

    internal SumRow Row(SumPreferences settings)
    {
        string Format(double value) => Math.Round(value, settings.Digits, MidpointRounding.AwayFromZero)
            .ToString(settings.Digits == 0 ? "0" : "0." + new string('#', settings.Digits), CultureInfo.GetCultureInfo("ru-RU"));
        return text != null || count == 0
            ? new(name, text ?? "—", unit, "", count)
            : new(name, Format(sum), unit, Format(sum * settings.Factor), count);
    }
}
