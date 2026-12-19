using System.IO;

namespace BotPlus.RT;

internal sealed record SheetJob(string Format, string Name, long[] Ids, string Color)
{
    internal bool Pdf => Format is "PDF" or SheetExportSettings.Combined;
    internal string DirectoryName => Pdf ? "PDF" : Format;
    internal string Target(string root) => Path.Combine(root, DirectoryName, Name + "." + DirectoryName.ToLowerInvariant());

    internal static IEnumerable<SheetJob> Plan(List<SheetRow> rows, string[] formats, SheetExportSettings settings)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var combined = settings.CombinedName.Trim();
        if (combined.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) combined = combined[..^4];
        if (formats.Contains(SheetExportSettings.Combined)) combined = SheetList.FileStem(combined, used);
        var names = rows.ToDictionary(r => r.Id, r => SheetList.FileStem($"{r.Number} - {r.Name}", used));
        foreach (var format in formats)
        {
            foreach (var row in rows)
            {
                bool singleFile = format == SheetExportSettings.Combined;
                yield return new(format, singleFile ? combined : names[row.Id],
                    singleFile ? rows.Select(r => r.Id).ToArray() : [row.Id],
                    row.Color == "Из настроек" ? settings.Color : row.Color);
                if (singleFile) break;
            }
        }
    }
}

// Revit can emit extra files (e.g. references) whose names aren't known until export.
internal sealed class SheetOutput
{
    internal string Destination { get; }
    internal string Staging { get; }
    internal SheetOutput(string root, SheetJob job)
    {
        Destination = Directory.CreateDirectory(Path.Combine(root, job.DirectoryName)).FullName;
        Staging = Directory.CreateDirectory(Path.Combine(Destination, ".bp-" + Path.GetRandomFileName())).FullName;
    }

    internal bool HasClosedPdf()
    {
        try
        {
            var file = Directory.EnumerateFiles(Staging, "*.pdf").FirstOrDefault();
            if (file == null) return false;
            using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
            if (stream.Length < 10) return false;
            stream.Position = Math.Max(0, stream.Length - 1024);
            using var reader = new StreamReader(stream, System.Text.Encoding.ASCII);
            return reader.ReadToEnd().TrimEnd().EndsWith("%%EOF", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    internal bool Publish(Func<string[],bool> confirm)
    {
        var files = Directory.GetFiles(Staging, "*", SearchOption.AllDirectories)
            .Select(f => (File: f, Target: Path.Combine(Destination, Path.GetRelativePath(Staging, f)))).ToList();
        if (files.Count == 0) throw new IOException("Revit не создал файлов.");
        var existing = files.Where(f => File.Exists(f.Target)).Select(f => f.Target).ToArray();
        if (existing.Length > 0 && !confirm(existing)) return false;
        foreach (var pair in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(pair.Target)!);
            File.Move(pair.File, pair.Target, existing.Contains(pair.Target, StringComparer.OrdinalIgnoreCase));
        }
        return true;
    }

    internal void Cleanup()
    {
        if (Directory.Exists(Staging)) Directory.Delete(Staging, true);
    }
}
