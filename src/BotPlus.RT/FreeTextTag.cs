using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

namespace BotPlus.RT;

internal static class FreeTextTag
{
    internal const string Id = "BotPlusFreeTextTag";
    internal const string TypeName = FreeTextNames.Type;

    internal static void Start(UIDocument ui)
    {
        var view = ui.ActiveView;
        if (view is ViewSheet || view is View3D { IsLocked: false } or View3D { IsPerspective: true })
            throw new InvalidOperationException("Откройте план, разрез, фасад или заблокированный ортогональный 3D-вид.");

        var doc = ui.Document;
        var symbol = Resolve(ui);
        if (symbol == null) return;
        if (ui.CanPlaceElementType(symbol))
        {
            ui.PostRequestForElementTypePlacement(symbol);
            return;
        }

        // Some annotation types do not support interactive type placement.
        // Use the explicit symbol overload so another project's default tag cannot be substituted.
        while (true)
        {
            var target = ui.Selection.PickObject(ObjectType.Element, "Свободный текст — выберите элемент (Esc для выхода)");
            var head = ui.Selection.PickPoint("Укажите положение марки");
            using var tx = new Transaction(doc, "Разместить марку «Свободный текст»");
            tx.Start();
            if (!symbol.IsActive) symbol.Activate();
            IndependentTag.Create(doc, symbol.Id, view.Id, target, true, TagOrientation.Horizontal, head);
            if (tx.Commit() != TransactionStatus.Committed) return;
        }
    }

    static FamilySymbol? Resolve(UIDocument ui)
    {
        var doc = ui.Document;
        using var families = new FilteredElementCollector(doc);
        var tags = families.OfClass(typeof(Family)).Cast<Family>()
            .Where(f => f.FamilyCategory?.Id.Value == (long)BuiltInCategory.OST_MultiCategoryTags)
            .Select(f => new { Family = f, Rank = FreeTextNames.Rank(f.Name, FreeTextNames.Family) })
            .OrderByDescending(x => x.Rank).ThenBy(x => x.Family.Name).ToList();
        if (tags.Count == 0)
            throw new InvalidOperationException($"В проекте «{doc.Title}» нет марок по нескольким категориям. Загрузите «{FreeTextNames.Family}» в проект.");

        IEnumerable<FamilySymbol> Symbols(Family f) =>
            f.GetFamilySymbolIds().Select(id => doc.GetElement(id)).OfType<FamilySymbol>()
                .OrderByDescending(s => FreeTextNames.Rank(s.Name, TypeName)).ThenBy(s => s.Name);
        if (tags[0].Rank > 0 && (tags.Count == 1 || tags[0].Rank > tags[1].Rank))
            return Symbols(tags[0].Family).FirstOrDefault()
                ?? throw new InvalidOperationException($"В семействе «{tags[0].Family.Name}» нет типов.");

        var options = tags.SelectMany(t => Symbols(t.Family)
            .Select(s => (Label: t.Family.Name + " — " + s.Name, Symbol: s))).ToList();
        var index = FreeTextPicker.Choose(ui.Application.MainWindowHandle, options.Select(x => x.Label).ToArray());
        return index < 0 ? null : options[index].Symbol;
    }
}
