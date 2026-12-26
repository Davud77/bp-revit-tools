using BotPlus.RT.Tags.Core.Geometry;
using System.Globalization;

namespace BotPlus.RT.Tags.Core.Services;

public sealed class TagNormalization
{
    public const double MaxElbowLengthMm = 2;

    // All coordinates are projected onto the view plane. The head width is not part of the leader.
    public static Vec2 HorizontalElbow(Vec2 old, Vec2 head, Rect2D box, double maxLength)
    {
        var horizontal = Math.Abs(old.Y - head.Y) < 1e-8;
        var left = old.X < box.Center.X;
        var edge = left ? box.MinX : box.MaxX;
        var distance = left ? edge - old.X : old.X - edge;
        if (horizontal && distance <= maxLength) return old;
        var length = distance > 0 ? Math.Min(distance, maxLength) : maxLength;
        return new Vec2(edge + (left ? -length : length), head.Y);
    }

    // Some families place the insertion point at an end of the shelf, others at its centre.
    // Use the isolated head to identify the origin, then use the parameter for the line length.
    public static Rect2D ShelfBounds(Rect2D measured, Vec2 head, double width, string? family = null, double? lineStart = null)
    {
        if (!double.IsFinite(width) || width <= 0) return measured;
        // Projected world bounds can be wider than the annotation, or centred on
        // the insertion point. Prefer a real horizontal line, then known family origins.
        var center = measured.Center.X;
        if (lineStart.HasValue) center = lineStart.Value + width / 2;
        else if (family == "ADSK_M_Трубы_Сокращение для системы") center = head.X + width / 2;
        else if (family == "ADSK_M_Оборудование") center = head.X;
        else if (Math.Abs(head.X - measured.MinX) < width * 0.1) center = head.X + width / 2;
        else if (Math.Abs(head.X - measured.MaxX) < width * 0.1) center = head.X - width / 2;
        else if (Math.Abs(head.X - center) < width * 0.1) center = head.X;
        return new Rect2D(center - width / 2, measured.MinY, center + width / 2, measured.MaxY);
    }

    public static Vec2 SideElbow(Rect2D shelf, Vec2 head, double endX, double gap, double previousX)
    {
        var right = endX > shelf.Center.X ||
                    (Math.Abs(endX - shelf.Center.X) < 1e-8 && previousX >= shelf.Center.X);
        return new Vec2(right ? shelf.MaxX + gap : shelf.MinX - gap, head.Y);
    }

    public static Vec2 ShelfElbow(Vec2 old, Vec2 head, Rect2D shelf, double endX, double oneMm)
    {
        // A knee inside the family line hides the horizontal leg behind the shelf.
        if (old.X >= shelf.MinX - 1e-8 && old.X <= shelf.MaxX + 1e-8)
        {
            return SideElbow(shelf, head, endX, oneMm, old.X);
        }
        return HorizontalElbow(old, head, shelf, MaxElbowLengthMm * oneMm);
    }

    // The box can include hidden geometry even with the leader disabled.
    // Keep an isolated, plausible measurement; for inflated text-only bounds use the label estimate.
    public static Rect2D TextOnlyBounds(Rect2D measured, Vec2 head, double estimatedWidth)
    {
        if (estimatedWidth <= 0 || !double.IsFinite(estimatedWidth)) return measured;
        if (measured.Width <= 2 * estimatedWidth &&
            Math.Abs(measured.Center.X - head.X) <= estimatedWidth) return measured;
        return new Rect2D(head.X - estimatedWidth / 2, measured.MinY, head.X + estimatedWidth / 2, measured.MaxY);
    }

    // Keep the planned diagonal fixed. Move the entire head away from its elbow.
    public static PlacementCandidate AlignShelf(PlacementCandidate candidate, Vec2 head, Rect2D shelf, double gap)
    {
        var dx = candidate.IsLeftSide
            ? candidate.ElbowScreen.X - gap - shelf.MaxX
            : candidate.ElbowScreen.X + gap - shelf.MinX;
        var shift = new Vec2(dx, candidate.ElbowScreen.Y - head.Y);
        return candidate with { HeadScreen = head + shift, TagBoxScreen = shelf.Translate(shift) };
    }

    // IndependentTag.TagText can concatenate the two labels without a separator.
    // Split only at a verified parameter boundary, never by guessing where digits end.
    internal static double? DuctShelfMm(string family, string type, string text, string? system, string? size, double height)
    {
        if (family != "ADSK_M_Воздуховоды" || !type.StartsWith("Имя системы / Размер_", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(system) || string.IsNullOrWhiteSpace(size)) return null;
        static string Compact(string value) => string.Concat(value.Where(c => !char.IsWhiteSpace(c)))
            .Replace('х', 'x').Replace('×', 'x');
        if (!string.Equals(Compact(text), Compact(system + size), StringComparison.OrdinalIgnoreCase)) return null;
        return PlacementWidth(system.Trim() + "\n" + size.Trim(), height, null);
    }

    // A world-aligned Revit box on an oblique view includes part of the text height.
    // Use the same paper-width estimate for newly placed and existing tags in that case.
    // A hidden Revit leader can still enlarge the bounding box to the host.
    // Reject implausible widths before both sizing and verification of the resized type.
    internal static bool IsSystemDiameterLabel(string family, string type, string text) =>
        family == "ADSK_M_Трубы_Сокращение для системы" &&
        type.StartsWith("Сокращение_Диаметр_", StringComparison.Ordinal) &&
        text.IndexOfAny(['⌀', 'Ø', 'ø']) >= 0 && !text.Contains('\n') && !text.Contains('\r');

    internal static double? PipeLabelWidth(string text, double height, double? measured)
    {
        if (measured is not > 0 || !double.IsFinite(measured.Value)) return null;
        var estimate = new ShelfSizingService().EstimateTextWidthSheetMm(text, height);
        return measured.Value > Math.Max(estimate * 1.55, estimate + height) ? null : measured;
    }

    internal static double LabelShelfMm(string text, double height, double? measuredWidth, bool oblique)
    {
        if (oblique || measuredWidth is not > 0) return PlacementWidth(text, height, null);
        return ShelfForWidth(measuredWidth.Value);
    }

    public static double PlacementWidth(string text, double height, double? measuredWidth)
    {
        // On oblique views the projected world box is an upper bound. Discard implausible extents.
        var estimate = new ShelfSizingService().EstimateTextWidthSheetMm(text, height);
        var width = measuredWidth is > 1 && measuredWidth <= 2 * estimate
            ? Math.Max(estimate, measuredWidth.Value) : estimate * 1.35;
        return ShelfForWidth(width);
    }

    public static double ShelfForWidth(double widthMm)
    {
        if (!double.IsFinite(widthMm) || widthMm <= 0) throw new ArgumentOutOfRangeException(nameof(widthMm));
        return ShelfSizingService.RoundUpToStep5Mm(Math.Round(widthMm + 1, 6));
    }

    private readonly ShelfSizingService _sizing = new();

    public double? TargetMm(string? text, double fontHeightMm = 2.5)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Contains('?') ||
            fontHeightMm <= 0 || !double.IsFinite(fontHeightMm)) return null;
        var width = _sizing.EstimateTextWidthSheetMm(text, fontHeightMm);
        return ShelfForWidth(width);
    }

    public static double? EncodedLength(string typeName) =>
        int.TryParse(typeName, out var length) && length > 0
            ? length : ShelfSizingService.ParseShelfLengthFromTypeName(typeName);

    public static string? TypeName(string original, double targetMm) =>
        int.TryParse(original, out _) ? targetMm.ToString(CultureInfo.InvariantCulture)
            : ShelfSizingService.BuildTypeNameWithShelfLength(original, targetMm);
}
