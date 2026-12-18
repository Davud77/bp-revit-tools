using Autodesk.Revit.DB;

namespace Ac2Revit;

internal static class StructureGeometry
{
    // New instance only, before the IFC proof. A floor can already have cut
    // the nominal solid. Never unjoin geometry in the repair command.
    internal static void DetachAutomaticJoins(Document doc,FamilyInstance created)
    {
        doc.Regenerate();
        var joined=JoinGeometryUtils.GetJoinedElements(doc,created).ToArray();
        foreach(var id in joined)
        {
            var other=doc.GetElement(id);
            if(other is Floor or Wall or FamilyInstance && Storage.Read(other)?.Project is string)
                JoinGeometryUtils.UnjoinGeometry(doc,created,other);
        }
        if(joined.Length>0)doc.Regenerate();
    }

    // Both adapters isolate symbols by material as well as section.
    internal static bool AssignMaterial(Document doc,FamilyInstance instance,Material material)
    {
        foreach(Element owner in new Element[]{instance,instance.Symbol})
        {
            var parameters=owner.Parameters.Cast<Parameter>().Where(p=>p.StorageType==StorageType.ElementId &&
                p.Definition.GetDataType()==SpecTypeId.Reference.Material).ToList();
            var candidates=new[]{owner.get_Parameter(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM),
                owner.get_Parameter(BuiltInParameter.MATERIAL_ID_PARAM),parameters.Count==1?parameters[0]:null};
            foreach(var p in candidates)
            {
                if(p==null || p.StorageType!=StorageType.ElementId)continue;
                if(p.AsElementId()==material.Id)return true;
                if(p.IsReadOnly)continue;
                try{p.Set(material.Id);doc.Regenerate();}
                catch(Autodesk.Revit.Exceptions.InvalidOperationException){continue;}
                catch(Autodesk.Revit.Exceptions.ArgumentException){continue;}
                if(p.AsElementId()==material.Id)return true;
            }
        }
        return instance.GetMaterialIds(false).Contains(material.Id);
    }
}
