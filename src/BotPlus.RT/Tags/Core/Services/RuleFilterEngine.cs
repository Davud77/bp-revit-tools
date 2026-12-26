using System.Text.RegularExpressions;
using BotPlus.RT.Tags.Core.Models;

namespace BotPlus.RT.Tags.Core.Services;

public sealed record RuleEvaluationResult(
    bool IsMatch,
    SkipReason? SkipReason = null,
    string? Details = null);

/// <summary>
/// Evaluates ADSK tagging rules against ElementDescriptor instances,
/// including subcategory differentiation, nested components, and "?" parameter protection.
/// </summary>
public sealed class RuleFilterEngine
{
    public bool MatchesCategory(ElementDescriptor element, TaggingRule rule)
    {
        if (string.Equals(rule.Category, "MultiCategory", StringComparison.OrdinalIgnoreCase))
        {
            return rule.MultiCategories.Count == 0 ||
                   rule.MultiCategories.Contains(element.CategoryName, StringComparer.OrdinalIgnoreCase);
        }

        return string.Equals(element.CategoryName, rule.Category, StringComparison.OrdinalIgnoreCase);
    }

    public RuleEvaluationResult Evaluate(
        ElementDescriptor element,
        TaggingRule rule,
        bool skipAlreadyTaggedBySameFamily, bool skipAlreadyTaggedByAnyFamily = false)
    {
        if (!rule.IsEnabled)
        {
            return new RuleEvaluationResult(false, SkipReason.FilteredOut, "Правило отключено.");
        }

        if (!MatchesCategory(element, rule))
        {
            return new RuleEvaluationResult(false, SkipReason.FilteredOut,
                $"Категория '{element.CategoryName}' не соответствует правилу '{rule.Category}'.");
        }

        // 1. Nested family filter
        switch (rule.NestedMode)
        {
            case NestedElementMode.IgnoreNested when element.IsNested:
                return new RuleEvaluationResult(false, SkipReason.FilteredOut, "Вложенное семейство (IgnoreNested).");
            case NestedElementMode.OnlyNested when !element.IsNested:
                return new RuleEvaluationResult(false, SkipReason.FilteredOut, "Не является вложенным семейством (OnlyNested).");
        }

        var filters = rule.FilterConditions;

        // 2. Wall kind differentiation (OST_Walls)
        switch (filters.WallKind)
        {
            case WallKindFilter.ExcludeCurtain when element.IsCurtainWall:
                return new RuleEvaluationResult(false, SkipReason.FilteredOut, "Витражная стена исключена фильтром.");
            case WallKindFilter.OnlyCurtain when !element.IsCurtainWall:
                return new RuleEvaluationResult(false, SkipReason.FilteredOut, "Обычная стена исключена фильтром витражей.");
        }

        // 3. Floor structural vs finish differentiation (OST_Floors)
        if (filters.FloorFunction != FloorFunctionFilter.Any && element.IsStructuralFloor.HasValue)
        {
            if (filters.FloorFunction == FloorFunctionFilter.StructuralOnly && !element.IsStructuralFloor.Value)
            {
                return new RuleEvaluationResult(false, SkipReason.FilteredOut, "Ненесущий пол/отделка исключён фильтром.");
            }
            if (filters.FloorFunction == FloorFunctionFilter.FinishOrNonStructuralOnly && element.IsStructuralFloor.Value)
            {
                return new RuleEvaluationResult(false, SkipReason.FilteredOut, "Несущее перекрытие исключено фильтром полов.");
            }
        }

        // 4. Family / Type / System name patterns
        if (!MatchesText(element.FamilyName, filters.FamilyNamePattern, filters.FamilyMatchMode))
        {
            return new RuleEvaluationResult(false, SkipReason.FilteredOut,
                $"Семейство '{element.FamilyName}' не проходит фильтр '{filters.FamilyNamePattern}'.");
        }

        if (!MatchesText(element.TypeName, filters.TypeNamePattern, filters.TypeMatchMode))
        {
            return new RuleEvaluationResult(false, SkipReason.FilteredOut,
                $"Типоразмер '{element.TypeName}' не проходит фильтр '{filters.TypeNamePattern}'.");
        }

        if (!MatchesText(element.SystemName, filters.SystemNamePattern, filters.SystemMatchMode))
        {
            return new RuleEvaluationResult(false, SkipReason.FilteredOut,
                $"Система '{element.SystemName}' не проходит фильтр '{filters.SystemNamePattern}'.");
        }

        // 5. Additional parameter value filters (supports "ParamA|ParamB" fallback alternatives)
        foreach (var pf in filters.ParameterFilters)
        {
            if (string.IsNullOrWhiteSpace(pf.ParameterName))
            {
                continue;
            }

            var hasParam = TryGetAnyParameterValue(element, pf.ParameterName, pf.Scope, out var exists, out var val) && exists;
            if (pf.MustBeEmpty)
            {
                if (hasParam && !string.IsNullOrWhiteSpace(val) && val.Trim() != "?")
                {
                    return new RuleEvaluationResult(false, SkipReason.FilteredOut,
                        $"Параметр '{pf.ParameterName}' заполнен ('{val}'), ожидалось пустое значение.");
                }
                continue;
            }

            if (!hasParam)
            {
                return new RuleEvaluationResult(false, SkipReason.FilteredOut,
                    $"Параметр фильтра '{pf.ParameterName}' отсутствует.");
            }
            if (!MatchesText(val ?? string.Empty, pf.ExpectedValue, pf.MatchMode))
            {
                return new RuleEvaluationResult(false, SkipReason.FilteredOut,
                    $"Значение параметра '{pf.ParameterName}'='{val}' не соответствует '{pf.ExpectedValue}'.");
            }
        }

        // 6. Segment orientation (vertical risers vs horizontal runs), unconnected lower end & minimum length
        if (filters.RequireUnconnectedLowerEnd && !element.HasUnconnectedLowerEnd)
        {
            return new RuleEvaluationResult(false, SkipReason.FilteredOut, "У участка нет открытого нижнего конца (не выпуск).");
        }
        if (filters.SegmentOrientation != SegmentOrientationFilter.Any && element.IsLinear)
        {
            if (filters.SegmentOrientation == SegmentOrientationFilter.VerticalOnly && !element.IsVertical)
            {
                return new RuleEvaluationResult(false, SkipReason.FilteredOut, "Горизонтальный участок исключён (только стояки).");
            }
            if (filters.SegmentOrientation == SegmentOrientationFilter.HorizontalOnly && element.IsVertical)
            {
                return new RuleEvaluationResult(false, SkipReason.FilteredOut, "Вертикальный стояк исключён (только горизонтальные).");
            }
        }

        if (rule.DeduplicationMode != DeduplicationMode.CollectorBranches && filters.MinSegmentLengthMm > 0 && element.IsLinear &&
            element.VisibleLengthMm < filters.MinSegmentLengthMm)
        {
            return new RuleEvaluationResult(false, SkipReason.TooShortSegment,
                $"Длина видимого участка {element.VisibleLengthMm:F0} мм < порога {filters.MinSegmentLengthMm:F0} мм.");
        }

        if (skipAlreadyTaggedByAnyFamily && element.ExistingTagFamiliesOnView.Count > 0)
            return new RuleEvaluationResult(false, SkipReason.AlreadyTagged,
                $"На виде уже есть марка: {string.Join(", ", element.ExistingTagFamiliesOnView)}.");

        // 7. Idempotency: check if already tagged by same family (supports pipe-separated fallback alternatives)
        if (skipAlreadyTaggedBySameFamily && !string.IsNullOrWhiteSpace(rule.TagFamilyName))
        {
            var famCandidates = rule.TagFamilyName.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (famCandidates.Any(fc => element.ExistingTagFamiliesOnView.Contains(fc)))
            {
                return new RuleEvaluationResult(false, SkipReason.AlreadyTagged,
                    $"Элемент уже замаркирован семейством '{rule.TagFamilyName}'.");
            }
        }

        // 8. Required non-empty parameters check (protection against "?" tags; supports "ParamA|ParamB" alternatives)
        foreach (var req in filters.RequiredParameters)
        {
            if (string.IsNullOrWhiteSpace(req.ParameterName))
            {
                continue;
            }

            if (!TryGetAnyParameterValue(element, req.ParameterName, req.Scope, out var exists, out var value) || !exists)
            {
                return new RuleEvaluationResult(false, SkipReason.MissingRequiredParameter,
                    $"Отсутствует обязательный параметр '{req.ParameterName}'.");
            }

            var trimmed = value?.Trim();
            if (string.IsNullOrWhiteSpace(trimmed) || trimmed == "?")
            {
                return new RuleEvaluationResult(false, SkipReason.EmptyRequiredParameter,
                    $"Пустое значение обязательного параметра '{req.ParameterName}'.");
            }
        }

        return new RuleEvaluationResult(true);
    }

    private static bool TryGetAnyParameterValue(
        ElementDescriptor element,
        string parameterNamesPipeSeparated,
        ParameterScope scope,
        out bool exists,
        out string? value)
    {
        var names = parameterNamesPipeSeparated.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var anyExists = false;

        foreach (var name in names)
        {
            if (element.TryGetParameterValue(name, scope, out var curExists, out var curVal) && curExists)
            {
                anyExists = true;
                if (!string.IsNullOrWhiteSpace(curVal) && curVal.Trim() != "?")
                {
                    exists = true;
                    value = curVal;
                    return true;
                }
            }
        }

        exists = anyExists;
        value = null;
        return anyExists;
    }

    public static bool MatchesText(string? input, string? pattern, FilterMatchMode mode)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return true;
        }

        var value = input ?? string.Empty;
        return mode switch
        {
            FilterMatchMode.Contains => value.Contains(pattern, StringComparison.OrdinalIgnoreCase),
            FilterMatchMode.Equals => string.Equals(value.Trim(), pattern.Trim(), StringComparison.OrdinalIgnoreCase),
            FilterMatchMode.Regex => SafeRegexMatch(value, pattern),
            _ => true
        };
    }

    private static bool SafeRegexMatch(string input, string pattern)
    {
        try
        {
            return Regex.IsMatch(input, pattern, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
