using System.Security.Cryptography;
using System.Text.Json;

namespace Ac2Revit;

/// <summary>Partition by source material identity. A shared material belongs to the frame once.</summary>
internal sealed class HatchScope
{
    public HashSet<string> Materials {get;}=new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string,string> SingleMaterial {get;}=new(StringComparer.OrdinalIgnoreCase);
    static string Id(JsonElement data,string key)
    {
        if(data.ValueKind!=JsonValueKind.Object || !data.TryGetProperty(key,out var id) || id.ValueKind!=JsonValueKind.Object)return "";
        if(id.TryGetProperty("attributeId",out var nested))id=nested;
        return id.ValueKind==JsonValueKind.Object?id.S("guid").ToUpperInvariant():"";
    }

    // Old sessions predate profileMaterials. Trust only the sealed snapshot of this project.
    static Dictionary<string,string[]> Profiles(Manifest manifest,string source)
    {
        var profiles=new Dictionary<string,string[]>(manifest.ProfileMaterials,StringComparer.OrdinalIgnoreCase);
        if(profiles.Count>0 || string.IsNullOrEmpty(source))return profiles;
        var dir=Path.GetDirectoryName(source)!;
        var snapshot=Path.Combine(dir,"snapshot.json");
        var seal=Path.GetFullPath(Path.Combine(dir,"..","capture.json"));
        if(!File.Exists(snapshot)||!File.Exists(seal))return profiles;
        using var capture=JsonDocument.Parse(File.ReadAllText(seal));
        var root=capture.RootElement;
        if(root.S("projectId")!=manifest.Source.ProjectId || !root.TryGetProperty("files",out var files))return profiles;
        using var stream=File.OpenRead(snapshot);
        if(!Convert.ToHexString(SHA256.HashData(stream)).Equals(files.S("source/snapshot.json"),StringComparison.OrdinalIgnoreCase))
            return profiles;
        stream.Position=0;
        using var doc=JsonDocument.Parse(stream);
        if(doc.RootElement.TryGetProperty("attributes",out var attrs) && attrs.TryGetProperty("Profile",out var profile)
            && profile.TryGetProperty("details",out var details) && details.ValueKind==JsonValueKind.Array)
            foreach(var row in details.EnumerateArray())
                if(Id(row,"attributeId") is {Length:>0} key && row.TryGetProperty("skins",out var skins) && skins.ValueKind==JsonValueKind.Array)
                    profiles[key]=skins.EnumerateArray().Select(s=>Id(s,"buildingMaterialId")).Distinct().ToArray();
        return profiles;
    }

    public static HatchScope Build(Manifest manifest,ImportSelection? selection,string source="")
    {
        var result=new HatchScope();
        var profiles=Profiles(manifest,source);
        var types=manifest.Types.ToDictionary(t=>t.Key);
        var frame=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var known=manifest.Materials.Select(m=>Id(m,"attributeId")).Where(k=>k.Length>0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var element in manifest.Elements)
        {
            var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if(element.Payload.ValueKind==JsonValueKind.Object)
            {
                if(types.TryGetValue(element.Payload.S("typeKey"),out var type))
                    foreach(var layer in type.Layers) keys.Add(layer.MaterialKey);
                if(element.Payload.S("materialKey") is {Length:>0} key)keys.Add(key);
            }
            void Add(JsonElement details)
            {
                if(Id(details,"buildingMaterialId") is {Length:>0} material)keys.Add(material);
                if(Id(details,"profileId") is {Length:>0} profile)
                    keys.UnionWith(profiles.GetValueOrDefault(profile)??[""]);
            }
            if(element.Raw.ValueKind==JsonValueKind.Object && element.Raw.TryGetProperty("details",out var details) && details.ValueKind==JsonValueKind.Object)
            {
                Add(details);
                if(details.TryGetProperty("segments",out var segments) && segments.ValueKind==JsonValueKind.Array)
                    foreach(var seg in segments.EnumerateArray())Add(seg);
            }
            bool single=keys.Count==1 && known.Contains(keys.First());
            keys.IntersectWith(known);
            if(ImportSelection.FrameKinds.Contains(element.Kind))frame.UnionWith(keys);
            if(selection!=null && !selection.Includes(element.Kind))continue;
            result.Materials.UnionWith(keys);
            if(single)result.SingleMaterial[element.SourceGuid]=keys.Single();
        }
        if(selection?.Mode==AssemblyMode.Enrich)result.Materials.ExceptWith(frame);
        return result;
    }
}
