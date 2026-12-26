using Autodesk.Revit.DB;

namespace BotPlus.RT;

// Cache only detached model-space coordinates, never a live Revit mesh or solid.
internal sealed class SystemGhostGeometry
{
    internal readonly record struct Triangle(XYZ A,XYZ B,XYZ C);
    readonly Dictionary<long,Triangle[]> cache=[];
    int budget=120000;

    internal Triangle[] Read(Document doc,long id)
    {
        if (cache.TryGetValue(id,out var saved)) return saved;
        if (budget<=0 || doc.GetElement(new ElementId(id)) is not {} element) return [];
        var triangles=new List<Triangle>();
        void MeshPoints(Mesh mesh)
        {
            if (mesh.NumTriangles>Math.Min(3000,budget)-triangles.Count)
                throw new OverflowException();
            for(int i=0;i<mesh.NumTriangles;i++)
            {
                var t=mesh.get_Triangle(i);
                triangles.Add(new(t.get_Vertex(0),t.get_Vertex(1),t.get_Vertex(2)));
            }
        }
        void ReadParts(GeometryElement parts)
        {
            foreach (var item in parts)
            {
                if (item is GeometryInstance instance) ReadParts(instance.GetInstanceGeometry());
                else if (item is Mesh mesh) MeshPoints(mesh);
                else if (item is Solid solid)
                    foreach (Face face in solid.Faces) MeshPoints(face.Triangulate(0.1));
            }
        }
        try
        {
            using var options=new Options { DetailLevel=ViewDetailLevel.Coarse };
            if (element.get_Geometry(options) is {} geometry) ReadParts(geometry);
        }
        catch (OverflowException) { triangles.Clear(); }
        catch (Autodesk.Revit.Exceptions.ApplicationException) { triangles.Clear(); }
        budget-=triangles.Count;
        return cache[id]=triangles.ToArray();
    }
}
