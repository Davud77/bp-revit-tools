using BotPlus.RT.Tags.Core.Geometry;
using Autodesk.Revit.DB;

namespace BotPlus.RT.Tags.RevitApi;

internal static class RevitConverters
{
    public static Vec3 ToVec3(XYZ xyz) => new(xyz.X, xyz.Y, xyz.Z);

    public static XYZ ToXyz(Vec3 v) => new(v.X, v.Y, v.Z);

    public static Rect2D? ProjectBoundingBox(BoundingBoxXYZ? bbox, ViewCoordinateFrame frame)
    {
        if (bbox == null || !bbox.Enabled)
        {
            return null;
        }

        var tf = bbox.Transform ?? Transform.Identity;
        var min = bbox.Min;
        var max = bbox.Max;

        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;

        for (var ix = 0; ix <= 1; ix++)
        {
            var x = ix == 0 ? min.X : max.X;
            for (var iy = 0; iy <= 1; iy++)
            {
                var y = iy == 0 ? min.Y : max.Y;
                for (var iz = 0; iz <= 1; iz++)
                {
                    var z = iz == 0 ? min.Z : max.Z;
                    var worldPt = tf.OfPoint(new XYZ(x, y, z));
                    var screenPt = frame.ProjectToScreen(ToVec3(worldPt));
                    if (screenPt.X < minX) minX = screenPt.X;
                    if (screenPt.Y < minY) minY = screenPt.Y;
                    if (screenPt.X > maxX) maxX = screenPt.X;
                    if (screenPt.Y > maxY) maxY = screenPt.Y;
                }
            }
        }

        if (double.IsInfinity(minX) || double.IsInfinity(minY))
        {
            return null;
        }

        return new Rect2D(minX, minY, maxX, maxY);
    }

    public static string? ReadParameterAsString(Parameter? param)
    {
        if (param == null || !param.HasValue)
        {
            return null;
        }

        return param.StorageType switch
        {
            StorageType.String => param.AsString(),
            StorageType.Integer => param.AsValueString() ?? param.AsInteger().ToString(),
            StorageType.Double => param.AsValueString() ?? param.AsDouble().ToString("G", System.Globalization.CultureInfo.InvariantCulture),
            StorageType.ElementId => param.AsValueString(),
            _ => param.AsValueString()
        };
    }

    public static bool TryParseBuiltInCategory(string categoryName, out BuiltInCategory bic)
    {
        return Enum.TryParse(categoryName, ignoreCase: true, out bic);
    }
}
