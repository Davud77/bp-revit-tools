using Autodesk.Revit.DB;

namespace BotPlus.RT;

internal static class SystemSectionBox
{
    internal static XYZ[] Corners(BoundingBoxXYZ box)
    {
        var a=box.Min;
        var b=box.Max;
        using var transform=box.Transform;
        var corners=new XYZ[8];
        for (int i=0;i<8;i++)
            corners[i]=transform.OfPoint(new XYZ((i&1)==0?a.X:b.X,(i&2)==0?a.Y:b.Y,(i&4)==0?a.Z:b.Z));
        return corners;
    }

    internal static BoundingBoxXYZ? Calculate(View3D view,SystemFilterModel model)
    {
        using var existing=view.IsSectionBoxActive ? view.GetSectionBox() : null;
        using var frame=existing?.Transform ?? Transform.Identity;
        using var local=frame.Inverse;
        var extent=new FilterExtents();
        var doc=view.Document;
        foreach (var member in model.Members)
        {
            if (!model.Visible(member)) continue;
            var element=doc.GetElement(new ElementId(member.Id));
            if (element==null || (!member.Hidden && element.IsHidden(view))) continue;
            // Model bounds work during temporary isolation and for pending restorations.
            using var box=element.get_BoundingBox(null);
            if (box==null || !box.Enabled) continue;
            foreach (var world in Corners(box))
            {
                var point=local.OfPoint(world);
                extent.Include(point.X,point.Y,point.Z);
            }
        }

        double margin=UnitUtils.ConvertToInternalUnits(100,UnitTypeId.Millimeters);
        var low=existing?.Min;
        var high=existing?.Max;
        (double Min,double Max)? Fit(int i) => existing==null ? extent.Axis(i,margin) :
            extent.Axis(i,margin,low![i],high![i]);
        if (Fit(0) is not {} x || Fit(1) is not {} y || Fit(2) is not {} z) return null;
        return new BoundingBoxXYZ {
            Transform=frame, Min=new XYZ(x.Min,y.Min,z.Min), Max=new XYZ(x.Max,y.Max,z.Max), Enabled=true
        };
    }
}
