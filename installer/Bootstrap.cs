// Compiled with the Windows .NET Framework compiler. No dotnet installation
// or single-file host cache is used to start this executable.
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

internal static class Bootstrap
{
    static string Quote(string value)
    {
        var result = new StringBuilder("\"");
        int slashes = 0;
        foreach (char c in value)
        {
            if (c == '\\') { slashes++; continue; }
            result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
            result.Append(c);
            slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    [STAThread]
    static int Main(string[] args)
    {
        string dir = null;
        try
        {
            string parent = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BotPlus.RT", "Setup");
            dir = Path.Combine(parent, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var assembly = Assembly.GetExecutingAssembly();
            using (var stream = assembly.GetManifestResourceStream("BotPlus.Wizard.zip"))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
                archive.ExtractToDirectory(dir);

            var start = new ProcessStartInfo(Path.Combine(dir, "BotPlus.RT.Setup.exe"));
            start.UseShellExecute = false;
            start.Arguments = string.Join(" ", Array.ConvertAll(args, Quote));
            start.EnvironmentVariables["BOTPLUS_SETUP_EXE"] = assembly.Location;
            start.EnvironmentVariables["BOTPLUS_SETUP_PID"] = Process.GetCurrentProcess().Id.ToString();
            using (var process = Process.Start(start))
            {
                process.WaitForExit();
                return process.ExitCode;
            }
        }
        catch (Exception error)
        {
            if (Array.IndexOf(args, "--silent") < 0)
                MessageBox.Show("Не удалось запустить мастер установки BotPlus RT.\r\n" + error.Message,
                    "BotPlus RT", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        finally
        {
            if (dir != null)
            {
                try { Directory.Delete(dir, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
