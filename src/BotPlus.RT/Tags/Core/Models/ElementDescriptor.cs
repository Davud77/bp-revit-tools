using BotPlus.RT.Tags.Core.Geometry;
using BotPlus.RT.Tags.Core.Models;

namespace BotPlus.RT.Tags.Core.Models;

/// <summary>
/// Snapshot of a Revit element (local or linked) in model and view screen coordinates.
/// Decouples core filtering, grouping, shelf sizing, and placement from Revit API types.
/// </summary>
public sealed class ElementDescriptor
{
    public long ElementId { get; init; }
    public long? LinkInstanceId { get; init; }
    public string CategoryName { get; init; } = string.Empty;
    public string FamilyName { get; init; } = string.Empty;
    public string TypeName { get; init; } = string.Empty;
    public string SystemName { get; init; } = string.Empty;
    public string ElementDisplayName { get; init; } = string.Empty;

    public bool IsNested { get; init; }
    public bool IsCurtainWall { get; init; }
    public bool? IsStructuralFloor { get; init; }
    public string? RoomKey { get; init; }

    public bool IsLinear { get; init; }
    public bool IsVertical { get; init; }
    public Vec3 ModelAnchorPoint { get; init; }
    public Vec3? ModelLineStart { get; init; }
    public Vec3? ModelLineEnd { get; init; }
    public bool HasUnconnectedLowerEnd { get; init; }
    public Vec3? ModelTerminalEndPoint { get; init; }

    /// <summary>Clamp to the visible span, then interpolate on the original (unclipped) model axis.</summary>
    public Vec3 LeaderTarget(Vec2 requested, ViewCoordinateFrame frame)
    {
        if (!IsLinear || ModelLineStart is not Vec3 a || ModelLineEnd is not Vec3 b)
            return ModelAnchorPoint;

        static double Fraction(Vec2 point, Vec2 start, Vec2 end)
        {
            var axis = end - start;
            return Math.Clamp((point - start).Dot(axis) / axis.Dot(axis), 0, 1);
        }

        var first = frame.ProjectToScreen(a);
        var last = frame.ProjectToScreen(b);
        if (first.DistanceTo(last) < 1e-5) return ModelAnchorPoint;
        if (ScreenLineStart is Vec2 left && ScreenLineEnd is Vec2 right)
        {
            if (left.DistanceTo(right) < 1e-5) return ModelAnchorPoint;
            requested = left + (right - left) * Fraction(requested, left, right);
        }
        return a + (b - a) * Fraction(requested, first, last);
    }

    public Vec2 BranchAnchor(Vec2 requested, ViewCoordinateFrame frame, bool terminal) =>
        terminal && ScreenTerminalEndPoint.HasValue ? ScreenTerminalEndPoint.Value :
        IsLinear && !IsVertical ? frame.ProjectToScreen(LeaderTarget(requested, frame)) : ScreenAnchorPoint;

    public Vec2 ScreenAnchorPoint { get; init; }
    public Vec2? ScreenTerminalEndPoint { get; init; }
    public List<Vec2> AlternativeScreenAnchors { get; init; } = new();
    public Vec2? ScreenLineStart { get; init; }
    public Vec2? ScreenLineEnd { get; init; }
    public double VisibleLengthMm { get; init; }

    public Rect2D ScreenBoundingBox { get; init; }

    /// <summary>
    /// Parameter values lookup: key is parameter name, value is (InstanceValue, TypeValue).
    /// Populated by Revit adapter or test fixtures.
    /// </summary>
    public Dictionary<string, (string? InstanceValue, string? TypeValue)> Parameters { get; init; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Existing tag family names already tagging this element in the target view.
    /// </summary>
    public HashSet<string> ExistingTagFamiliesOnView { get; init; } =
        new(StringComparer.OrdinalIgnoreCase);

    public bool TryGetParameterValue(string parameterName, ParameterScope scope, out bool exists, out string? value)
    {
        if (!Parameters.TryGetValue(parameterName, out var pair))
        {
            exists = false;
            value = null;
            return false;
        }

        switch (scope)
        {
            case ParameterScope.InstanceOnly:
                exists = pair.InstanceValue != null;
                value = pair.InstanceValue;
                return exists;

            case ParameterScope.TypeOnly:
                exists = pair.TypeValue != null;
                value = pair.TypeValue;
                return exists;

            case ParameterScope.InstanceOrType:
            default:
                if (!string.IsNullOrWhiteSpace(pair.InstanceValue))
                {
                    exists = true;
                    value = pair.InstanceValue;
                    return true;
                }
                if (pair.TypeValue != null)
                {
                    exists = true;
                    value = pair.TypeValue;
                    return true;
                }
                exists = pair.InstanceValue != null;
                value = pair.InstanceValue;
                return exists;
        }
    }
}

/// <summary>
/// Describes an available tag family symbol (type) in the Revit document.
/// </summary>
public sealed class TagSymbolDescriptor
{
    public long SymbolId { get; init; }
    public string FamilyName { get; init; } = string.Empty;
    public string TypeName { get; init; } = string.Empty;
    public double? ParsedShelfLengthMm { get; init; }
}
