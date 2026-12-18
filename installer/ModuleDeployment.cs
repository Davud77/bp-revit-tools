using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;

namespace BotPlus.RT.Setup;

static partial class Deployment
{
    static readonly HashSet<string> LegacyClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "BP.Revit.AI.PluginApplication", "Ac2Revit.App", "HeatLossViewer.App"
    };

    static readonly Guid StandaloneMcpId = new("F0BB1CE2-6DA1-4F67-AB04-4C05F06397C4");

    static bool IsLegacyAddIn(XElement addIn) =>
        LegacyClasses.Contains(addIn.Element("FullClassName")?.Value ?? "") ||
        (Guid.TryParse(addIn.Element("AddInId")?.Value, out var id) && id == StandaloneMcpId);

    static IEnumerable<string> LegacyManifests(string baseDir)
    {
        if (!Directory.Exists(baseDir)) yield break;
        foreach (var file in Directory.EnumerateFiles(baseDir, "*.addin"))
        {
            XDocument xml;
            try { xml = XDocument.Load(file); }
            catch (System.Xml.XmlException) { continue; }
            if (xml.Descendants("AddIn").Any(IsLegacyAddIn))
                yield return file;
        }
    }

    static void CheckLegacyManifests()
    {
        var machine = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Autodesk", "Revit", "Addins", "2026");
        var conflicts = LegacyManifests(machine).ToList();
        var combined = Path.Combine(machine, "BotPlus.RT.addin");
        if (File.Exists(combined)) conflicts.Add(combined);
        if (conflicts.Count != 0)
            throw new InvalidOperationException("Удалите прежние установки для всех пользователей, затем повторите: " + string.Join(", ", conflicts));
        foreach (var file in LegacyManifests(Path.GetDirectoryName(Manifest)!))
        {
            if (XDocument.Load(file).Descendants("AddIn").Any(a => !IsLegacyAddIn(a)))
                throw new InvalidOperationException("Общая регистрация содержит сторонние плагины. Разделите её перед установкой: " + file);
        }
    }

    static string LegacyState => Path.Combine(Data, "legacy-manifests.json");

    static void DisableLegacyManifests()
    {
        var saved = File.Exists(LegacyState)
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(LegacyState))!
            : new Dictionary<string, string>();
        foreach (var file in LegacyManifests(Path.GetDirectoryName(Manifest)!).ToList())
        {
            var backup = file + ".botplus-disabled-" + Guid.NewGuid().ToString("N");
            File.Move(file, backup);
            saved[file] = backup;
            File.WriteAllText(LegacyState, JsonSerializer.Serialize(saved), Utf8);
        }
    }

    static void RestoreLegacyManifests()
    {
        if (!File.Exists(LegacyState)) return;
        var saved = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(LegacyState))!;
        foreach (var (file, backup) in saved)
            if (File.Exists(backup) && !File.Exists(file)) File.Move(backup, file);
        if (saved.Values.All(file => !File.Exists(file))) File.Delete(LegacyState);
    }

    static void PreserveSessions()
    {
        foreach (var version in Directory.GetDirectories(Path.Combine(App, "versions")))
        {
            var artifacts = Path.Combine(version, "modules", "ac2revit", "artifacts");
            if (!Directory.Exists(artifacts)) continue;
            var saved = Path.Combine(Data, "saved-sessions", Path.GetFileName(version) + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
            RequireChild(artifacts, App);
            RequireChild(saved, Data);
            Directory.Move(artifacts, saved);
        }
    }

    /// <summary>
    /// Keeps only the registered release on disk. Ac2Revit sessions of older releases are archived like on uninstall;
    /// a release still locked by a running MCP client is left in place and removed by the next installation.
    /// </summary>
    static void RemoveSupersededReleases()
    {
        var root = Path.Combine(App, "versions");
        if (!Directory.Exists(root)) return;
        foreach (var version in Directory.GetDirectories(root))
        {
            var name = Path.GetFileName(version);
            if (string.Equals(name, Version, StringComparison.OrdinalIgnoreCase)) continue;
            RequireChild(version, root);
            // A running MCP client keeps node.exe open; deleting would stop halfway and leave a broken folder.
            if (ProcessUses(version) is string running)
            {
                Log("Предыдущая версия " + name + " используется (" + running + ") и будет удалена при следующей установке.");
                continue;
            }
            try
            {
                var sessions = Path.Combine(version, "modules", "ac2revit", "artifacts", "sessions");
                if (Directory.Exists(sessions) && Directory.EnumerateFileSystemEntries(sessions).Any())
                {
                    var saved = Path.Combine(Data, "saved-sessions", name + "-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
                    Directory.Move(sessions, saved);
                    Log("Сеансы версии " + name + " сохранены в " + saved);
                }
                // .NET removes junctions inside the tree without following them.
                Directory.Delete(version, true);
                Log("Удалена предыдущая версия " + name);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Log("Предыдущая версия " + name + " занята и будет удалена при следующей установке: " + error.Message);
            }
        }
    }

    static string? ProcessUses(string folder)
    {
        string prefix = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var process in System.Diagnostics.Process.GetProcesses())
        {
            try
            {
                if (process.MainModule?.FileName is string file && file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return process.ProcessName + " " + process.Id;
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
            finally { process.Dispose(); }
        }
        return null;
    }

    public static void VerifyPayload(string destination)
    {
        Directory.CreateDirectory(destination);
        if (Directory.EnumerateFileSystemEntries(destination).Any())
            throw new InvalidOperationException("Для проверки нужна пустая папка.");
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("BP.Payload.zip")!;
        using var archive = new ZipArchive(stream);
        VerifyReleaseVersion(archive);
        foreach (var entry in archive.Entries)
        {
            var target = Path.GetFullPath(Path.Combine(destination, EntryPath(entry)));
            RequireChild(target, destination);
            if (IsDirectory(entry)) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target);
        }
        foreach (var file in new[] { "BotPlus.RT.dll", "modules/codex-mcp/plugin/BP.Revit.AI.dll",
            "modules/ac2revit/dist/Revit2026/Ac2Revit.dll", "modules/ac2revit/dist/Revit2026/BotPlus.Ac2Revit.Core.dll",
            "modules/ac2revit/dist/Revit2026/BotPlus.Launcher.exe", "modules/ac2revit/dist/Revit2026/BotPlus.Launcher.dll", "modules/ov/HeatLossViewer.dll", "modules/openings/BotPlus.Openings.dll", "modules/eom/BotPlus.Eom.dll",
            "modules/hotkeys/BotPlus.Hotkeys.dll", "node/node.exe", "server/src/index.js", "modules/ac2revit/runtime/python/python.exe" })
            if (!File.Exists(Path.Combine(destination, file))) throw new FileNotFoundException(file);
        ReadProjectTemplates(destination);
    }
}
