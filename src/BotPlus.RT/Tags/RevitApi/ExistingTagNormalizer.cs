using BotPlus.RT.Tags.Core.Geometry;
using BotPlus.RT.Tags.Core.Services;
using Autodesk.Revit.DB;

namespace BotPlus.RT.Tags.RevitApi;

internal sealed class ExistingTagNormalizer
{
    private readonly List<string> _details = new();
    private int _created, _elbows, _shelfFailures, _skipped;

    public string Run(Document doc, IReadOnlyList<View> views,
        HashSet<long>? selected, ITaggingProgressSink progress, bool resizeShelves, bool alignElbows, bool shorten, bool resolveCrossings, bool clearHighlight, double minMm, double maxMm)
    {
        var compact = shorten || resolveCrossings;
        var geometry = resizeShelves || alignElbows || compact;
        var targets = new List<(View View, ElementId Id)>();
        var graphics = new List<(View View, ElementId Id)>();
        foreach (var view in views)
        {
            if (!FilteredElementCollector.IsViewValidForElementIteration(doc, view.Id))
            {
                Skip(view.Name, "вид недоступен");
                continue;
            }
            var canEdit = RevitViewAdapter.ClassifyView(view).IsSupported && view is not View3D { IsLocked: false };
            if (geometry && !canEdit) Skip(view.Name, "геометрия недоступна на этом виде");
            foreach (var tag in new FilteredElementCollector(doc, view.Id).OfClass(typeof(IndependentTag)).Cast<IndependentTag>())
            {
                if (tag.OwnerViewId != view.Id || selected != null && !selected.Contains(tag.Id.Value)) continue;
                if (clearHighlight) graphics.Add((view, tag.Id));
                if (geometry && canEdit && tag.HasLeader) targets.Add((view, tag.Id));
            }
        }

        int checkedCount = clearHighlight ? graphics.Count : targets.Count;
        if (checkedCount == 0) return "В выбранной области нет подходящих марок." + Details();
        using var tx = new Transaction(doc, "BotPlus RT — нормализация выносок");
        tx.Start();
        var changed = new HashSet<long>();
        var failed = new HashSet<long>();
        for (var i = 0; (resizeShelves || alignElbows) && i < targets.Count; i++)
        {
            var (view, id) = targets[i];
            progress.ReportProgress(i + 1, targets.Count, $"Нормализация • {view.Name} • {i + 1}/{targets.Count}");
            if (progress.IsCancellationRequested)
            {
                tx.RollBack();
                return "Нормализация отменена. Все изменения отменены.";
            }

            using var item = new SubTransaction(doc);
            item.Start();
            try
            {
                var tag = (IndependentTag)doc.GetElement(id);
                if (tag.Pinned || tag.GroupId != ElementId.InvalidElementId || tag.IsOrphaned)
                    throw new InvalidOperationException("закреплена, входит в группу или потеряна связь");
                var resized = false;
                var created = false;
                if (resizeShelves)
                {
                    using var shelf = new SubTransaction(doc);
                    shelf.Start();
                    try
                    {
                        resized = FitShelf(doc, view, tag, out created);
                        if (shelf.Commit() != TransactionStatus.Committed)
                            throw new InvalidOperationException("Revit отклонил изменение полки");
                    }
                    catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
                    catch (Exception ex) when (alignElbows)
                    {
                        if (shelf.GetStatus() == TransactionStatus.Started) shelf.RollBack();
                        resized = created = false;
                        _shelfFailures++;
                        if (_details.Count < 10) _details.Add($"#{id.Value} — полка: {ex.Message}");
                    }
                }
                var elbows = alignElbows ? LeaderGeometry.Normalize(doc, view, tag) : 0;
                if (resized || elbows > 0)
                {
                    if (item.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit отклонил изменение");
                    changed.Add(id.Value);
                    _elbows += elbows;
                    if (created) _created++;
                }
                else
                {
                    item.RollBack();
                }
            }
            catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
            catch (Exception ex)
            {
                if (item.GetStatus() == TransactionStatus.Started) item.RollBack();
                failed.Add(id.Value);
                Skip($"#{id.Value}", ex.Message);
            }
        }

        int moved = 0, blocked = 0, excluded = 0;
        if (compact)
        {
            foreach (var group in targets.Where(t => !failed.Contains(t.Id.Value)).GroupBy(t => t.View))
            {
                doc.Regenerate();
                var result = new CompactTagPass(doc, group.Key, progress, shorten, resolveCrossings, minMm, maxMm)
                    .Run(group.Select(t => t.Id).ToList(), changed, _details);
                if (progress.IsCancellationRequested)
                {
                    tx.RollBack();
                    return "Нормализация отменена. Все изменения отменены.";
                }
                moved += result.Moved;
                blocked += result.Blocked;
                excluded += result.Excluded;
            }
        }
        int cleared = 0;
        for (int i = 0; i < graphics.Count; i++)
        {
            var (view, id) = graphics[i];
            progress.ReportProgress(i + 1, graphics.Count, $"Снятие красного цвета · {view.Name}");
            if (progress.IsCancellationRequested)
            {
                tx.RollBack();
                return "Нормализация отменена. Все изменения отменены.";
            }
            try
            {
                using var settings = view.GetElementOverrides(id);
                using var color = settings.ProjectionLineColor;
                if (color is not { IsValid: true, Red: 255, Green: 64, Blue: 64 }) continue;
                settings.SetProjectionLineColor(Color.InvalidColorValue);
                view.SetElementOverrides(id, settings);
                changed.Add(id.Value);
                cleared++;
            }
            catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
            catch (Exception ex)
            {
                failed.Add(id.Value);
                Skip($"#{id.Value} — цвет", ex.Message);
            }
        }
        if (changed.Count == 0) tx.RollBack();
        else if (tx.Commit() != TransactionStatus.Committed) return "Revit не сохранил изменения.";
        var unchanged = checkedCount - changed.Count - failed.Count(id => !changed.Contains(id));
        return $"Видов в обработке: {views.Count}\nПроверено марок: {checkedCount}\nИзменено: {changed.Count}" +
               (clearHighlight ? $"\nСнят красный цвет: {cleared}" : "") +
               (alignElbows ? $"\nИсправлено перегибов: {_elbows}" : "") +
               (resizeShelves ? $"\nСоздано типоразмеров: {_created}\nНе удалось подобрать полку: {_shelfFailures}" : "") +
               (compact ? $"\nПеремещено: {moved}   С помехами: {blocked}\nНе подходят для переноса: {excluded}" : "") +
               $"\nБез изменений: {unchanged}   Пропуски: {_skipped}" + Details();
    }

    internal static bool HasShelf(IndependentTag tag, FamilySymbol symbol) =>
        Shelf(tag) != null || Shelf(symbol) != null || TagNormalization.EncodedLength(symbol.Name).HasValue;

    private static bool Scaled(Parameter parameter, FamilySymbol symbol, int scale) =>
        scale > 1 && TagNormalization.EncodedLength(symbol.Name) is double encoded &&
        Math.Abs(UnitConvert.FeetToMm(parameter.AsDouble()) - encoded * scale) < 0.5;

    internal static double? ShelfWidthMm(IndependentTag tag, FamilySymbol symbol, int scale)
    {
        var parameter = Shelf(tag) ?? Shelf(symbol);
        if (parameter == null) return TagNormalization.EncodedLength(symbol.Name);
        var length = UnitConvert.FeetToMm(parameter.AsDouble());
        return Scaled(parameter, symbol, scale) ? length / scale : length;
    }

    private static double? MeasureLabel(Document doc, View view, IndependentTag tag, FamilySymbol symbol, string text)
    {
        var instance = Shelf(tag);
        var parameter = instance ?? Shelf(symbol);
        if (parameter == null || parameter.IsReadOnly || tag.TagOrientation != TagOrientation.Horizontal) return null;
        var frame = RevitViewAdapter.BuildViewFrame(view);
        using var probe = new SubTransaction(doc);
        probe.Start();
        try
        {
            const double probeMm = 1;
            var length = UnitConvert.MmToFeet(probeMm * (Scaled(parameter, symbol, view.Scale) ? view.Scale : 1));
            if (instance != null)
            {
                if (!instance.Set(length)) return null;
            }
            else
            {
                // A temporary type keeps every other instance of the source type untouched.
                var temp = (FamilySymbol)symbol.Duplicate($"BP_probe_{Guid.NewGuid():N}");
                if (temp.LookupParameter(parameter.Definition.Name)?.Set(length) != true) return null;
                if (!temp.IsActive) temp.Activate();
                if (tag.ChangeTypeId(temp.Id) != ElementId.InvalidElementId) return null;
            }
            var bounds = LeaderGeometry.IsolatedBounds(doc, view, tag, frame);
            if (tag.TagText != text) return null;
            var width = frame.ModelFeetToSheetMm(bounds.Width);
            return width > probeMm + 0.01 ? width : null;
        }
        finally
        {
            if (probe.GetStatus() == TransactionStatus.Started) probe.RollBack();
        }
    }

    private static double? DuctLength(IndependentTag tag, FamilySymbol symbol, string text, double height)
    {
        if (symbol.FamilyName != "ADSK_M_Воздуховоды") return null;
        foreach (var id in tag.GetTaggedLocalElementIds())
        {
            var host = tag.Document.GetElement(id);
            if (host == null) continue;
            var system = RevitConverters.ReadParameterAsString(host.get_Parameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM))
                ?? RevitConverters.ReadParameterAsString(host.LookupParameter("Имя системы"));
            var size = RevitConverters.ReadParameterAsString(host.LookupParameter("Размер"));
            var mm = TagNormalization.DuctShelfMm(symbol.FamilyName, symbol.Name, text, system, size, height);
            if (mm.HasValue) return mm;
        }
        return null;
    }

    private static double ResolveShelf(Document doc, View view, IndependentTag tag, FamilySymbol symbol,
        string text, out double? measured)
    {
        measured = null;
        var height = FontHeightMm(tag, symbol);
        // The ADSK system/diameter family can include the host in the bounds even with no leader.
        if (TagNormalization.IsSystemDiameterLabel(symbol.FamilyName, symbol.Name, text))
            return TagNormalization.PlacementWidth(text, height, null);
        if (DuctLength(tag, symbol, text, height) is double duct) return duct;
        var right = view.RightDirection;
        var oblique = Math.Max(Math.Abs(right.X), Math.Max(Math.Abs(right.Y), Math.Abs(right.Z))) < 0.999999;
        if (!oblique)
        {
            try { measured = MeasureLabel(doc, view, tag, symbol, text); }
            catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { measured = null; }
            catch (InvalidOperationException) { measured = null; }
        }
        if (symbol.Category?.BuiltInCategory == BuiltInCategory.OST_PipeTags)
            measured = TagNormalization.PipeLabelWidth(text, height, measured);
        return TagNormalization.LabelShelfMm(text, height, measured, oblique);
    }

    internal static void FitPlacedShelf(Document doc, View view, IndependentTag tag, FamilySymbol symbol,
        Core.Models.TaggingRule rule)
    {
        string text;
        try { text = tag.TagText; }
        catch (Autodesk.Revit.Exceptions.InvalidOperationException) { return; }
        if (string.IsNullOrWhiteSpace(text) || text.Contains('?')) return;
        var byInstance = rule.AutoShelfMode == Core.Models.AutoShelfMode.ByInstanceParameter;
        var instance = byInstance ? tag.LookupParameter(rule.ShelfLengthParameterName) : null;
        if (byInstance && (instance == null || instance.IsReadOnly || instance.StorageType != StorageType.Double)) return;
        if (!byInstance && !HasShelf(tag, symbol)) return;

        var mm = ResolveShelf(doc, view, tag, symbol, text, out _);
        if (byInstance)
        {
            var target = UnitConvert.MmToFeet(mm * (rule.ShelfParameterIsModelUnits ? view.Scale : 1));
            if (Math.Abs(instance!.AsDouble() - target) > 1e-5 && !instance.Set(target))
                throw new InvalidOperationException("Не удалось изменить полку экземпляра.");
        }
        else if (ShelfWidthMm(tag, symbol, view.Scale) is double width &&
                 Math.Abs(width - mm) > 0.01)
        {
            Resize(tag, symbol, mm, view.Scale, out _);
        }
    }

    private bool FitShelf(Document doc, View view, IndependentTag tag, out bool created)
    {
        var symbol = (FamilySymbol)doc.GetElement(tag.GetTypeId());
        var text = tag.TagText;
        created = false;
        if (!HasShelf(tag, symbol)) return false;
        if (string.IsNullOrWhiteSpace(text) || text.Contains('?'))
            throw new InvalidOperationException("нет достоверного текста марки");
        var mm = ResolveShelf(doc, view, tag, symbol, text, out var measured);
        var head = tag.TagHeadPosition;
        var elbows = tag.GetTaggedReferences()
            .Where(x => tag.IsLeaderVisible(x) && tag.HasLeaderElbow(x))
            .Select(x => (Reference: x, Point: tag.GetLeaderElbow(x))).ToList();
        if (!Resize(tag, symbol, mm, view.Scale, out created)) return false;
        doc.Regenerate();
        if (!tag.TagHeadPosition.IsAlmostEqualTo(head))
        {
            tag.TagHeadPosition = head;
            doc.Regenerate();
        }
        if (measured.HasValue)
        {
            var actual = Shelf(tag) ?? Shelf((FamilySymbol)doc.GetElement(tag.GetTypeId()));
            if (actual == null) throw new InvalidOperationException("после смены типа не найдена полка");
            var length = UnitConvert.FeetToMm(actual.AsDouble());
            if (Scaled(actual, (FamilySymbol)doc.GetElement(tag.GetTypeId()), view.Scale)) length /= view.Scale;
            if (Math.Abs(length - mm) > 0.01 || length + 0.001 < measured.Value + 1)
                throw new InvalidOperationException("Revit не сохранил нужную длину полки");
        }
        if (elbows.Any(e => !tag.HasLeaderElbow(e.Reference) ||
            !tag.GetLeaderElbow(e.Reference).IsAlmostEqualTo(e.Point)))
            throw new InvalidOperationException("изменилось положение локтя выноски");
        if (!tag.HasLeader || !tag.TagHeadPosition.IsAlmostEqualTo(head) || tag.TagText != text)
            throw new InvalidOperationException("семейство изменяет положение или подпись");
        return true;
    }

    private void Skip(string name, string reason)
    {
        _skipped++;
        if (_details.Count < 10) _details.Add($"{name} — {reason}");
    }

    private string Details() => _details.Count == 0 ? "" : "\n\n" + string.Join("\n", _details);

    internal static double FontHeightMm(IndependentTag tag, FamilySymbol symbol)
    {
        foreach (var name in new[] { "Высота текста", "Размер текста", "ADSK_Высота текста", "Text Size" })
        {
            var p = tag.LookupParameter(name) ?? symbol.LookupParameter(name);
            if (p?.StorageType != StorageType.Double || p.Definition.GetDataType() != SpecTypeId.Length) continue;
            var height = UnitConvert.FeetToMm(p.AsDouble());
            if (height is > 0 and <= 25) return height;
        }
        return 2.5;
    }

    private static Parameter? Shelf(Element element)
    {
        foreach (var name in new[] { "BP_Длина полки", "Длина полки", "ADSK_Длина полки",
                                      "Ширина полки", "L полки", "Полка", "Длина выноски", "Shelf Length" })
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            var p = element.LookupParameter(name);
            if (p is { StorageType: StorageType.Double } &&
                p.Definition.GetDataType() == SpecTypeId.Length) return p;
        }
        // Some ADSK types use a generic length name. Require a match to the encoded shelf size.
        if (element is FamilySymbol symbol && TagNormalization.EncodedLength(symbol.Name) is double encoded)
        {
            foreach (var name in new[] { "Длина текста", "Длина", "Ширина" })
            {
                var parameter = symbol.LookupParameter(name);
                if (parameter is { StorageType: StorageType.Double } &&
                    parameter.Definition.GetDataType() == SpecTypeId.Length &&
                    Math.Abs(UnitConvert.FeetToMm(parameter.AsDouble()) - encoded) < 0.01)
                    return parameter;
            }
        }
        return null;
    }

    private static bool Resize(IndependentTag tag, FamilySymbol symbol, double mm, int scale, out bool created)
    {
        created = false;
        var encoded = TagNormalization.EncodedLength(symbol.Name);
        var instanceParam = Shelf(tag);
        var param = instanceParam ?? Shelf(symbol);
        var scaled = param != null && Scaled(param, symbol, scale);
        var target = UnitConvert.MmToFeet(mm * (scaled ? scale : 1));
        if (param != null && Math.Abs(param.AsDouble() - target) < 1e-5) return false;
        if (instanceParam != null)
        {
            if (instanceParam.IsReadOnly || !instanceParam.Set(target)) throw new InvalidOperationException("параметр экземпляра недоступен");
            return true;
        }

        // Reuse a matching symbol or duplicate it. Never change a shared type in place.
        if (param == null && !encoded.HasValue)
            throw new InvalidOperationException("нет параметра полки или типоразмера с длиной");
        var name = TagNormalization.TypeName(symbol.Name, mm);
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("не определён тип полки");
        var next = symbol.Family.GetFamilySymbolIds().Select(id => (FamilySymbol)tag.Document.GetElement(id))
            .FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        if (next == null)
        {
            if (param == null || param.IsReadOnly) throw new InvalidOperationException($"нет типа «{name}» и изменяемой полки");
            next = (FamilySymbol)symbol.Duplicate(name);
            created = true;
            if (next.LookupParameter(param.Definition.Name)?.Set(target) != true) throw new InvalidOperationException("длина типа недоступна");
        }
        else if (Shelf(next) is Parameter length && Math.Abs(length.AsDouble() - target) > 1e-5)
            throw new InvalidOperationException("длина полки не соответствует имени типа");
        if (next.Id == symbol.Id) return false;
        if (!next.IsActive) next.Activate();
        if (tag.ChangeTypeId(next.Id) != ElementId.InvalidElementId)
            throw new InvalidOperationException("потребовалась замена элемента");
        return true;
    }
}
