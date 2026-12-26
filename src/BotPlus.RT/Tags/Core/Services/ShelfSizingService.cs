using System.Globalization;
using System.Text.RegularExpressions;
using BotPlus.RT.Tags.Core.Models;

namespace BotPlus.RT.Tags.Core.Services;

/// <summary>
/// Computes rendered text widths for ADSK tags and resolves shelf lengths either by
/// selecting the closest matching family type suffix or computing the "Длина полки" parameter.
/// </summary>
public sealed partial class ShelfSizingService
{
    // Matches suffixes like "_15", "Полка 20 мм", "Полка 35мм", "L=25", "-30 мм", "(20)"
    [GeneratedRegex(@"(?:полка\s*[:=]?\s*|_|-\s*|L\s*=\s*|\()(?<len>\d+(?:[.,]\d+)?)\s*(?:мм|mm)?\)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ShelfSuffixRegex();

    [GeneratedRegex(@"(?<len>\d+(?:[.,]\d+)?)\s*(?:мм|mm)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ShelfMmRegex();

    /// <summary>
    /// Parses an encoded shelf length in sheet millimeters from an ADSK tag type name.
    /// Examples: "Размер / Расход / Скорость_15" -> 15, "Марка_Полка 20 мм" -> 20.
    /// </summary>
    public static double? ParseShelfLengthFromTypeName(string? typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName))
        {
            return null;
        }

        var trimmed = typeName.Trim();
        var match = ShelfMmRegex().Match(trimmed);
        if (!match.Success)
        {
            match = ShelfSuffixRegex().Match(trimmed);
        }

        if (!match.Success)
        {
            return null;
        }

        var raw = match.Groups["len"].Value.Replace(',', '.');
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var len) && len > 0
            ? len
            : null;
    }

    /// <summary>
    /// Rounds a required shelf width (mm) up to the nearest 5 mm step (minimum 5 mm).
    /// </summary>
    public static double RoundUpToStep5Mm(double requiredMm) =>
        Math.Max(5.0, Math.Ceiling(requiredMm / 5.0) * 5.0);

    /// <summary>
    /// Rewrites an existing ADSK tag type name to encode the requested step-5 shelf length (e.g. ADSK_Марка_15 -> ADSK_Марка_10).
    /// </summary>
    public static string? BuildTypeNameWithShelfLength(string? templateTypeName, double targetStep5Mm)
    {
        if (string.IsNullOrWhiteSpace(templateTypeName))
        {
            return null;
        }

        var trimmed = templateTypeName.Trim();
        var intLen = ((int)Math.Round(targetStep5Mm)).ToString(CultureInfo.InvariantCulture);

        var mmMatch = ShelfMmRegex().Match(trimmed);
        if (mmMatch.Success)
        {
            var lenGroup = mmMatch.Groups["len"];
            return string.Concat(trimmed.AsSpan(0, lenGroup.Index), intLen, trimmed.AsSpan(lenGroup.Index + lenGroup.Length));
        }

        var suffixMatch = ShelfSuffixRegex().Match(trimmed);
        if (suffixMatch.Success)
        {
            var lenGroup = suffixMatch.Groups["len"];
            return string.Concat(trimmed.AsSpan(0, lenGroup.Index), intLen, trimmed.AsSpan(lenGroup.Index + lenGroup.Length));
        }

        return $"{trimmed}_{intLen}";
    }

    public static string ExtractPrefixBeforeLengthForCatalog(string typeName) =>
        ExtractPrefixBeforeLength(typeName);

    /// <summary>
    /// Estimates text width on sheet (mm) for single- or multi-line tag text.
    /// Tuned for GOST/ISOCPEUR ADSK annotation fonts so short marks (R, ПМ, Пр.) fit in 5 mm shelves.
    /// </summary>
    public double EstimateTextWidthSheetMm(string text, double fontHeightMm = 2.5)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 5.0;
        }

        var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
        {
            return 5.0;
        }

        var maxLineWidth = 0.0;
        foreach (var line in lines)
        {
            var units = 0.0;
            foreach (var ch in line.Trim())
            {
                units += ch switch
                {
                    ' ' or '.' or ',' or ':' or ';' or 'i' or 'l' or 'I' or '!' or '|' => 0.23,
                    '-' or '/' or '\\' or '(' or ')' => 0.30,
                    '1' => 0.35,
                    'ж' or 'м' or 'ф' or 'ш' or 'щ' or 'ы' or 'ю' or 'Ж' or 'М' or 'Ф' or 'Ш' or 'Щ' or 'Ю' or 'W' or 'M' => 0.64,
                    '⌀' or 'Ø' or 'ø' or '°' or '%' => 0.60,
                    _ when char.IsUpper(ch) => 0.50,
                    _ when char.IsDigit(ch) => 0.44,
                    _ => 0.40
                };
            }

            var lineWidth = units * fontHeightMm;
            if (lineWidth > maxLineWidth)
            {
                maxLineWidth = lineWidth;
            }
        }

        return Math.Max(2.0, maxLineWidth);
    }

    internal static bool UseTerminalTypeName(ElementDescriptor element, TaggingRule rule) =>
        rule.Id == "axo-vent-terminals" && rule.TagFamilyName == "ADSK_M_Воздухораспределители" &&
        rule.TagTypeName == "ADSK_Марка / Расход_25" &&
        !string.IsNullOrWhiteSpace(element.TypeName) &&
        (!element.TryGetParameterValue("ADSK_Марка", ParameterScope.InstanceOrType, out _, out var mark) ||
         string.IsNullOrWhiteSpace(mark) || mark.Trim() == "?");

    /// <summary>
    /// Builds representative preview text from element parameters for shelf sizing.
    /// Supports pipe-separated parameter fallbacks ("ParamA|ParamB") and formats inline pipe tags vs multi-line riser tags accurately.
    /// </summary>
    public string BuildPreviewText(ElementDescriptor element, TaggingRule rule)
    {
        if (UseTerminalTypeName(element, rule)) return element.TypeName;
        var paramNames = rule.TextPreviewParameters.Count > 0
            ? rule.TextPreviewParameters
            : rule.FilterConditions.RequiredParameters.Select(r => r.ParameterName).ToList();

        if (paramNames.Count == 0)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(element.SystemName))
            {
                parts.Add(element.SystemName);
            }
            if (!string.IsNullOrWhiteSpace(element.TypeName))
            {
                parts.Add(element.TypeName);
            }
            return parts.Count > 0 ? string.Join("\n", parts) : element.ElementDisplayName;
        }

        var values = new List<string>();
        foreach (var rawName in paramNames)
        {
            var resolved = ResolveFirstParameterValue(element, rawName);
            if (!string.IsNullOrWhiteSpace(resolved) &&
                !values.Contains(resolved, StringComparer.OrdinalIgnoreCase))
            {
                values.Add(resolved);
            }
        }

        if (values.Count == 0)
        {
            return element.ElementDisplayName;
        }

        var typeName = rule.TagTypeName ?? string.Empty;
        var isInlinePipeTag =
            !typeName.Contains('/', StringComparison.Ordinal) &&
            !typeName.Contains("Номер", StringComparison.OrdinalIgnoreCase) &&
            (typeName.Contains("Сокращение_Диаметр", StringComparison.OrdinalIgnoreCase) ||
             typeName.Contains("Имя системы_Диаметр", StringComparison.OrdinalIgnoreCase));

        if (isInlinePipeTag && values.Count >= 2)
        {
            return string.Join("-", values);
        }

        if (typeName.Contains("Выпуск", StringComparison.OrdinalIgnoreCase))
        {
            if (typeName.Contains("отмет", StringComparison.OrdinalIgnoreCase))
                return ResolveFirstParameterValue(element, "Отметка низа|Отметка в конце|Смещение в конце")
                       ?? "Отметка ?";

            var system = ResolveFirstParameterValue(element, "Имя системы") ?? element.SystemName;
            var parts = system.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var abbr = ResolveFirstParameterValue(element, "Сокращение для системы") ?? parts.FirstOrDefault() ?? "?";
            var outletNum = ResolveFirstParameterValue(element, "ADSK_Номер выпуска|ADSK_Номер стояка")
                            ?? (parts.Length >= 2 ? parts[^1] : "?");
            var dia = ResolveFirstParameterValue(element, "Размер|Внешний диаметр") ?? "?";
            if (!dia.StartsWith('⌀') && !dia.StartsWith('Ø'))
                dia = $"⌀{dia.Replace(" мм", "", StringComparison.OrdinalIgnoreCase).Trim()}";
            return $"Выпуск {abbr}-{outletNum}\n{dia}";
        }

        if (typeName.Contains("Номер стояка", StringComparison.OrdinalIgnoreCase) &&
            !typeName.Contains("Подъем", StringComparison.OrdinalIgnoreCase) &&
            !typeName.Contains("Выпуск", StringComparison.OrdinalIgnoreCase) &&
            values.Count >= 2)
        {
            var abbr = ResolveFirstParameterValue(element, "Сокращение для системы|Имя системы") ?? values[0];
            var riserNum = ResolveFirstParameterValue(element, "ADSK_Номер стояка") ?? "?";
            var outerDia = ResolveFirstParameterValue(element, "Внешний диаметр|Размер") ?? values[^1];
            outerDia = outerDia.Replace(" мм", "", StringComparison.OrdinalIgnoreCase).Trim();
            if (!outerDia.StartsWith('⌀') && !outerDia.StartsWith('Ø'))
            {
                outerDia = $"⌀{outerDia}";
            }

            var wall = ResolveFirstParameterValue(element, "Толщина стенки");
            if (!string.IsNullOrWhiteSpace(wall))
            {
                wall = wall.Replace(" мм", "", StringComparison.OrdinalIgnoreCase).Trim();
                if (!outerDia.Contains('х', StringComparison.OrdinalIgnoreCase) &&
                    !outerDia.Contains('x', StringComparison.OrdinalIgnoreCase))
                {
                    outerDia = $"{outerDia}х{wall}";
                }
            }

            return $"Ст {abbr}-{riserNum}\n{outerDia}";
        }

        return values.Count switch
        {
            1 => values[0],
            2 => $"{values[0]}\n{values[1]}",
            _ => string.Join(" ", values)
        };
    }

    private static string? ResolveFirstParameterValue(ElementDescriptor element, string pipeSeparatedNames)
    {
        if (string.IsNullOrWhiteSpace(pipeSeparatedNames))
        {
            return null;
        }

        foreach (var candidateName in pipeSeparatedNames.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (element.TryGetParameterValue(candidateName, ParameterScope.InstanceOrType, out _, out var val) &&
                !string.IsNullOrWhiteSpace(val) &&
                val.Trim() != "?")
            {
                return val.Trim();
            }
        }

        return null;
    }

    /// <summary>
    /// Computes required shelf length (sheet mm) including configured margin.
    /// </summary>
    public double ComputeRequiredShelfSheetMm(ElementDescriptor element, TaggingRule rule)
    {
        var preview = BuildPreviewText(element, rule);
        var textWidth = EstimateTextWidthSheetMm(preview, rule.FontHeightMm);
        var margin = Math.Min(rule.ShelfMarginMm, textWidth <= 4.5 ? 1.1 : rule.ShelfMarginMm);
        return Math.Ceiling((textWidth + margin) * 2.0) / 2.0;
    }

    /// <summary>
    /// Computes target step-5 shelf length in sheet millimeters (5, 10, 15, 20, ...).
    /// </summary>
    public double ComputeTargetStep5ShelfSheetMm(ElementDescriptor element, TaggingRule rule)
    {
        if (rule.TagFamilyName == "ADSK_M_Воздуховоды")
        {
            var duct = TagNormalization.DuctShelfMm(rule.TagFamilyName, rule.TagTypeName, BuildPreviewText(element, rule),
                ResolveFirstParameterValue(element, "Имя системы"), ResolveFirstParameterValue(element, "Размер"), rule.FontHeightMm);
            if (duct.HasValue) return duct.Value;
        }
        return RoundUpToStep5Mm(ComputeRequiredShelfSheetMm(element, rule));
    }

    /// <summary>
    /// Selects the optimal tag symbol from candidates in the same family when AutoShelfMode == ByTypeName,
    /// respecting optional Left/Right direction prefixes/markers when directional types are configured.
    /// </summary>
    public TagSymbolDescriptor? SelectBestSymbolByShelfLength(
        IReadOnlyList<TagSymbolDescriptor> familySymbols,
        double requiredShelfMm,
        string? preferredBaseTypeName)
    {
        if (familySymbols.Count == 0)
        {
            return null;
        }

        var withLengths = familySymbols
            .Select(s => (Symbol: s, Length: s.ParsedShelfLengthMm ?? ParseShelfLengthFromTypeName(s.TypeName)))
            .Where(x => x.Length.HasValue)
            .OrderBy(x => x.Length!.Value)
            .ToList();

        if (withLengths.Count == 0)
        {
            return string.IsNullOrWhiteSpace(preferredBaseTypeName) ? familySymbols[0] :
                familySymbols.FirstOrDefault(s =>
                    string.Equals(s.TypeName, preferredBaseTypeName, StringComparison.OrdinalIgnoreCase));
        }

        // If preferred base type shares a prefix (e.g. "Размер / Расход / Скорость_" or "Лево_"), filter to same prefix group when possible
        if (!string.IsNullOrWhiteSpace(preferredBaseTypeName))
        {
            var basePrefix = ExtractPrefixBeforeLength(preferredBaseTypeName);
            if (!string.IsNullOrEmpty(basePrefix))
            {
                var matchingPrefix = withLengths
                    .Where(x => ExtractPrefixBeforeLength(x.Symbol.TypeName)
                        .Equals(basePrefix, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (matchingPrefix.Count == 0)
                    return familySymbols.FirstOrDefault(s =>
                        string.Equals(s.TypeName, preferredBaseTypeName, StringComparison.OrdinalIgnoreCase));
                withLengths = matchingPrefix;
            }
        }

        // Choose smallest shelf >= requiredShelfMm, or largest available if text exceeds all presets
        var sufficient = withLengths.FirstOrDefault(x => x.Length!.Value >= requiredShelfMm);
        return sufficient.Symbol ?? withLengths[^1].Symbol;
    }

    private static string ExtractPrefixBeforeLength(string typeName)
    {
        var match = ShelfMmRegex().Match(typeName);
        if (!match.Success)
        {
            match = ShelfSuffixRegex().Match(typeName);
        }
        return match.Success ? typeName[..match.Index].TrimEnd('_', '-', ' ') : typeName;
    }
}
