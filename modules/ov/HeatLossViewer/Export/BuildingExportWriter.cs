using System.Text;
using System.IO;
using System.Text.Json;

namespace HeatLossViewer.Export;

public sealed class BuildingExportWriter
{
    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
        // Default encoder escapes HTML, including </script> in room names.
    };
    private static readonly JsonSerializerOptions CompactOptions = new(JsonOptions) { WriteIndented = false };

    public (string Json, string Html) Write(BuildingData building, string directory)
    {
        OvExportScope.ExcludeUnboundOpenings(building);
        Directory.CreateDirectory(directory);
        string jsonPath = Path.Combine(directory, "building.json");
        string htmlPath = Path.Combine(directory, "heat_loss_viewer.html");
        WriteAtomic(jsonPath, stream => JsonSerializer.Serialize(stream, building, CompactOptions));
        const long compressionThreshold = 8 * 1024 * 1024;
        string html;
        if (new FileInfo(jsonPath).Length >= compressionThreshold)
            html = HtmlTemplate.GetCompressedHtml(jsonPath, building.NativeRadiators);
        else
            html = HtmlTemplate.RenderJson(File.ReadAllText(jsonPath), building.NativeRadiators);
        WriteAtomic(htmlPath, stream =>
        {
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
            writer.Write(html);
        });
        return (jsonPath, htmlPath);
    }

    private static void WriteAtomic(string path, Action<Stream> write)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Create(temp)) write(stream);
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
