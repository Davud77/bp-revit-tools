using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using System.Security.Cryptography;
using System.Text.Json;

namespace Ac2Revit;

internal static class FrameLink
{
    const string Key="pipeline-frame-v1";
    sealed record Link(string Pipeline,string Digest,Dictionary<string,string> Hosts);
    static string Digest(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    static Link Read(Element marker)=>JsonSerializer.Deserialize<Link>(Storage.RawJson(marker),Json.Options)
        ??throw new InvalidDataException("Повреждена запись о каркасе.");
    public static string Resolve(Document doc)
    {
        var markers=new FilteredElementCollector(doc).OfClass(typeof(DataStorage)).Where(e=>Storage.Read(e)?.Key==Key).ToArray();
        if(markers.Length!=1)throw new InvalidDataException("Откройте RVT с одним каркасом, созданным командой «Собрать каркас».");
        var marker=markers[0];
        string path=ExchangeServices.CheckedPath(Read(marker).Pipeline);
        Verify(doc,Storage.Read(marker)!.Value.Project,path);
        return path;
    }
    public static void Register(Document doc,string project,string path,Manifest manifest,Dictionary<string,Element> index)
    {
        var hosts=manifest.Elements.Where(e=>ImportSelection.FrameKinds.Contains(e.Kind) && index.ContainsKey(e.SourceGuid))
            .ToDictionary(e=>e.SourceGuid,e=>index[e.SourceGuid].UniqueId);
        foreach(var item in index.Where(p=>p.Value is Grid || p.Key.StartsWith("opening:",StringComparison.Ordinal)))
            hosts[item.Key]=item.Value.UniqueId;
        if(hosts.Count==0)throw new InvalidDataException("Нет созданных элементов каркаса. Проверьте отчёт сборки.");
        var link=new Link(Path.GetFullPath(path),Digest(path),hosts);
        using var t=new Transaction(doc,"Сохранить сеанс каркаса Archicad");t.Start();
        var marker=index.GetValueOrDefault(Key) as DataStorage??DataStorage.Create(doc);
        Storage.Tag(marker,project,Key,link.Digest,JsonSerializer.Serialize(link,Json.Options));
        if(t.Commit()!=TransactionStatus.Committed)throw new InvalidOperationException("Не удалось сохранить привязку каркаса.");
    }
    public static void Verify(Document doc,string project,string path)
    {
        var index=Storage.Index(doc,project);
        if(!index.TryGetValue(Key,out var marker))throw new InvalidDataException("Нет привязки к каркасу этого проекта.");
        var link=Read(marker);
        if(!File.Exists(path) || !Path.GetFullPath(path).Equals(link.Pipeline,StringComparison.OrdinalIgnoreCase) || Digest(path)!=link.Digest)
            throw new InvalidDataException("Исходный pipeline.json отсутствует или изменён. Восстановите папку сеанса каркаса.");
        var conflicts=link.Hosts.Where(p=>index.GetValueOrDefault(p.Key)?.UniqueId!=p.Value).Select(p=>p.Key).ToArray();
        if(conflicts.Length>0)throw new InvalidDataException($"Удалены или заменены элементы каркаса ({conflicts.Length}). Донасыщение остановлено. GUID: "+string.Join(", ",conflicts.Take(8)));
    }
}
