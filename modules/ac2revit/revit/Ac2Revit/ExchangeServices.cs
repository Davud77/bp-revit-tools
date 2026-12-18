using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BotPlus.Shared;

namespace Ac2Revit;

/// <summary>Local Python worker, called without a shell; no Revit API on worker threads.</summary>
internal static class ExchangeServices
{
    public static string Root => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(ExchangeServices).Assembly.Location)!, "..", ".."));
    static string LegacySessions => File.Exists(Path.Combine(Root,"runtime","python","python.exe"))
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"BotPlus.RT","Ac2Revit","sessions")
        : Path.Combine(Root,"artifacts","sessions");
    public static string Sessions => Environment.GetEnvironmentVariable("AC2R_SESSIONS") is { Length: > 0 } custom ? Path.GetFullPath(custom)
        : Path.Combine(OutputPaths.Root,"Ac2Revit");

    public static string NewSessionFolder(string projectName)=>SessionPaths.NewFolder(Sessions,projectName,DateTime.Now);
    public static string Outputs => OutputPaths.DirectoryFor("Ac2Revit");
    public static string DefaultModelPath(string projectName)
    {
        string folder=Outputs;
        return Path.Combine(folder,SessionPaths.OutputFileName(projectName,DateTime.Now,name=>File.Exists(Path.Combine(folder,name))));
    }
    public static string Assets => Path.Combine(Path.GetDirectoryName(typeof(ExchangeServices).Assembly.Location)!,"assets");
    public static string Python => File.Exists(Path.Combine(Root,"runtime","python","python.exe"))
        ? Path.Combine(Root,"runtime","python","python.exe")
        : Path.Combine(Root,".ifc-env","Scripts","python.exe");
    public static string ProjectTemplate(string fallback)
    {
        string userSettings=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"BotPlus.RT","Ac2Revit","settings.json");
        if(File.Exists(userSettings))
        {
            using var user=JsonDocument.Parse(File.ReadAllText(userSettings));string selected=user.RootElement.S("projectTemplate");
            if(selected.Length>0){if(!File.Exists(selected))throw new FileNotFoundException("Выбранный шаблон Revit не найден",selected);return selected;}
        }
        string config=Path.Combine(Root,"config","exchange-settings.json");
        if(File.Exists(config))
        {
            using var json=JsonDocument.Parse(File.ReadAllText(config));string value=json.RootElement.S("projectTemplate");
            if(value.Length>0){string path=Path.GetFullPath(value,Root);if(File.Exists(path))return path;}
        }
        return fallback;
    }
    public static string LastTemplate(string fallback)
    {
        using var state=ReadCompletedSession();
        string saved=state.RootElement.S("templatePath");
        return ProjectTemplate(File.Exists(saved)?saved:fallback);
    }
    public static string LastProjectName()
    {
        using var state=ReadCompletedSession();
        return state.RootElement.TryGetProperty("project",out var project)?project.S("projectName"):"";
    }
    static bool Inside(string path,string root)=>path.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    public static string SessionsFor(string session)
    {
        string full=Path.GetFullPath(session), current=Sessions, legacy=LegacySessions;
        return !Inside(full,current) && Inside(full,legacy)?legacy:current;
    }

    public static string CheckedPath(string path)
    {
        string full=Path.GetFullPath(path);
        if(!Inside(full,Root) && !Inside(full,Sessions) && !Inside(full,LegacySessions))throw new InvalidDataException("Путь обмена находится вне рабочей папки.");
        return full;
    }
    public static async Task RunAsync(string script,IEnumerable<string> arguments,Action<string>? log=null,CancellationToken cancellation=default,string? sessions=null)
    {
        if(!File.Exists(Python))throw new FileNotFoundException("Не найден локальный Python среды транслятора",Python);
        var start=new ProcessStartInfo(Python){WorkingDirectory=Root,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        start.Environment["PYTHONUTF8"]="1";start.Environment["PYTHONUNBUFFERED"]="1";start.Environment["AC2R_SESSIONS"]=sessions??Sessions;
        start.ArgumentList.Add(CheckedPath(Path.Combine(Root,"tools",script)));
        foreach(string value in arguments)start.ArgumentList.Add(value);
        using var process=new Process{StartInfo=start};
        process.Start();
        using var registration=cancellation.Register(()=>{try{if(!process.HasExited)process.Kill(entireProcessTree:true);}
            catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception){} });
        var errors=new StringBuilder();
        async Task Read(StreamReader reader,bool error)
        {
            while(await reader.ReadLineAsync().ConfigureAwait(false) is string line)
            {if(error)errors.AppendLine(line);log?.Invoke(line);}
        }
        await Task.WhenAll(Read(process.StandardOutput,false),Read(process.StandardError,true),process.WaitForExitAsync()).ConfigureAwait(false);
        if(process.ExitCode==0)return; // A completed publication wins a late cancellation click.
        cancellation.ThrowIfCancellationRequested();
        if(process.ExitCode!=0)throw new InvalidOperationException(errors.Length>0?errors.ToString():"Экспорт не завершён. Подробности в журнале.");
    }
    public static void Run(string script,IEnumerable<string> args,Action<string>? log=null)=>RunAsync(script,args,log).GetAwaiter().GetResult();
    static JsonDocument ReadCompletedSession(string? sessions=null)
    {
        string pointer=Path.Combine(sessions??Sessions,"last-completed.json");
        if(sessions==null && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AC2R_SESSIONS")))
        {
            string legacy=Path.Combine(LegacySessions,"last-completed.json");
            if(File.Exists(legacy) && File.GetLastWriteTimeUtc(legacy)>File.GetLastWriteTimeUtc(pointer))pointer=legacy;
        }
        if(!File.Exists(pointer))throw new InvalidOperationException("Сначала выполните «Экспорт Archicad».");
        using var json=JsonDocument.Parse(File.ReadAllText(pointer));
        return JsonDocument.Parse(File.ReadAllText(CheckedPath(json.RootElement.S("session"))));
    }
    public static string LastSession(string? sessions=null)
    {
        using var state=ReadCompletedSession(sessions);var s=state.RootElement;
        if(s.S("status")!="ready")throw new InvalidDataException("Последний экспорт не завершён.");
        string manifest=CheckedPath(s.S("exportMode")=="json"?s.S("pipeline"):s.S("manifest"));
        using var stream=File.OpenRead(manifest);
        if(!Convert.ToHexString(SHA256.HashData(stream)).Equals(s.S("manifestSha256"),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("JSON после экспорта изменён. Выполните новый экспорт.");
        return CheckedPath(s.S("pipeline"));
    }
    public static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo("explorer.exe"){UseShellExecute=false,ArgumentList={Path.GetFullPath(path)}});
    }
}
