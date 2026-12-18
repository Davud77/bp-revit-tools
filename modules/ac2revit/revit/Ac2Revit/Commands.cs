using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.Win32;
using System.Reflection;

namespace Ac2Revit;

public sealed class App : IExternalApplication
{
    public Result OnStartup(UIControlledApplication app)
    {
        const string tab="BotPlus RT";
        try{app.CreateRibbonTab(tab);}catch(Autodesk.Revit.Exceptions.ArgumentException){ /* Tab already exists. */ }
        var panel = app.CreateRibbonPanel(tab,"Ac2Revit");
        var assembly = Assembly.GetExecutingAssembly().Location;
        BotPlus.Shared.BotPlusTheme.HostDark=()=>UIThemeManager.CurrentTheme==UITheme.Dark;
        PushButtonData Data(TransferAction item)
        {
            var command=item.Id switch
            {
                "AcTransfer" => typeof(TransferCommand),
                "AcExport" => typeof(ExportArchicadCommand),
                "AcExchangeFolder" => typeof(ExchangeFolderCommand),
                "AcContinueSession" => typeof(ContinueSessionCommand),
                "AcBuildFrame" => typeof(BuildFrameCommand),
                "AcEnrich" => typeof(EnrichCommand),
                "AcBuildLatest" => typeof(BuildLatestCommand),
                "AcPreview" => typeof(PreviewCommand),
                "AcImport" => typeof(ImportCommand),
                "AcStructureJoins" => typeof(StructureJoinCommand),
                _ => throw new InvalidOperationException(item.Id)
            };
            var button=new PushButtonData(item.Id,item.Label,assembly,command.FullName)
            {Image=RibbonIcons.Make(item.Icon,16),LargeImage=RibbonIcons.Make(item.Icon,32),ToolTip=item.Hint};
            if(!item.NeedsDocument)button.AvailabilityClassName=typeof(AlwaysAvailable).FullName;
            return button;
        }
        var buttons=TransferAction.All.Select(Data).ToArray();
        panel.AddItem(buttons[0]);
        panel.AddSeparator();
        panel.AddStackedItems(buttons[1],buttons[2],buttons[3]);
        panel.AddSeparator();
        panel.AddStackedItems(buttons[4],buttons[5],buttons[6]);
        panel.AddSeparator();
        panel.AddStackedItems(buttons[7],buttons[8],buttons[9]);
        LauncherBridge.Start();
        RuntimeJobs.Start(app, assembly);
        app.ControlledApplication.DocumentSaved+=ImportJournal.Saved;app.ControlledApplication.DocumentSavedAs+=ImportJournal.SavedAs;
        return Result.Succeeded;
    }
    public Result OnShutdown(UIControlledApplication app) { app.ControlledApplication.DocumentSaved-=ImportJournal.Saved;app.ControlledApplication.DocumentSavedAs-=ImportJournal.SavedAs;LauncherBridge.Stop();RuntimeJobs.Stop(app); return Result.Succeeded; }
}
[Transaction(TransactionMode.Manual)]
public sealed class PreviewCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) => Command.Execute(data.Application, ref message, true);
}
[Transaction(TransactionMode.Manual)]
public sealed class ImportCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) => Command.Execute(data.Application, ref message, false);
}
public static class Command
{
    public static Result Execute(UIApplication ui, ref string message, bool preview)
    {
        if (ui.ActiveUIDocument == null) { message = "Откройте проект Revit"; return Result.Failed; }
        var dialog = new OpenFileDialog { Filter = "Archicad manifest / pipeline JSON|*.json", Title = "Выберите manifest.json или pipeline.json" };
        if (dialog.ShowDialog() != true) return Result.Cancelled;
        return RunPath(ui,dialog.FileName,ref message,preview);
    }
    public static Result RunPath(UIApplication ui,string path,ref string message,bool preview=false,AssemblyMode mode=AssemblyMode.Full)
    {
        if(ui.ActiveUIDocument==null || ui.ActiveUIDocument.Document.IsFamilyDocument){message="Откройте проект Revit, не семейство.";return Result.Failed;}
        string folder = Path.GetDirectoryName(path)!;
        string reportPath = Path.Combine(folder, preview ? "revit-preview.json" : "revit-import-report.json");
        Importer? importer = null;
        try
        {
            ImportSelection? selection=null;
            if(mode!=AssemblyMode.Full)
            {
                if(!PipelineRunner.IsPipeline(path))throw new InvalidDataException("Для поэтапной сборки выберите JSON + IFC.");
                selection=ImportSelection.ForStage(mode,ImportSelection.KnownKinds);
            }
            else if(!preview)
            {
                var choice=new ImportSelectionWindow(ui.MainWindowHandle,path);
                if(choice.ShowDialog()!=true)return Result.Cancelled;
                selection=choice.Selection;
            }
            if(PipelineRunner.IsPipeline(path))
            {
                // Short stage folder: sessions of long project names stay within MAX_PATH (see ExchangeServices.SessionDepthReserve).
                string output=Path.Combine(folder,"run-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"));
                for(int attempt=2;Directory.Exists(output);attempt++)output=Path.Combine(folder,"run-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+attempt);
                using var display=preview?null:new ImportProgress(ui.MainWindowHandle);
                var pipelineReport=PipelineExecution.Run(ui,path,output,
                    progress:(phase,done,total)=>{display?.Update(phase,done,total);File.WriteAllText(Path.Combine(output,"progress.json"),System.Text.Json.JsonSerializer.Serialize(new{phase,done,total,overallPercent=display?.State.Percent,stage=display?.State.Stage,stages=display?.State.Stages,updatedUtc=DateTime.UtcNow},Json.Options));},preview:preview,selection:selection);
                if(preview)Directory.CreateDirectory(output);
                pipelineReport.Save(Path.Combine(output,"pipeline-report.json"));

                ImportDone.Show(ImportDone.LogBeside(ui.ActiveUIDocument.Document.PathName),Path.Combine(output,"pipeline-report.json"),
                    pipelineReport.Items.SingleOrDefault(i=>i.SourceKey=="evaluated-wall-coverage" && i.Kind=="EvaluatedWallGeometry"),
                    pipelineReport.Items.LastOrDefault(i=>i.Kind=="HatchMapping" && i.SourceKey is "hatch-result" or "hatch-prepare"),
                    pipelineReport.Items.FirstOrDefault(i=>i.SourceKey=="wallRoofAttach" && i.Status=="preserved"));
                return Result.Succeeded;
            }
            var manifest = Manifest.Load(path);
            if(selection!=null)manifest.Types=manifest.Types.Where(t=>selection.IncludesType(t.Kind)).ToList();
            var config = ImportConfig.Load(Path.Combine(folder, "mapping.json"));
            importer = new Importer(ui.ActiveUIDocument.Document, manifest, config);
            importer.AnnotationUi=ui;
            using var simpleProgress=preview?null:new ImportProgress(ui.MainWindowHandle);
            simpleProgress?.Update("pipeline:start",0,5);
            int current=-1;
            importer.Progress=(phase,done,total)=>
            {
                int next=phase switch{"levels"=>0,"materials"=>1,"types"=>2,"elements"=>3,_=>4};
                if(next>current){current=next;simpleProgress?.Update("pipeline:stage:"+phase,next,5);}
                simpleProgress?.Update(phase,done,total);
            };
            if(!preview)ImportJournal.Register(ui.ActiveUIDocument.Document,manifest,selection);
            var report = preview ? importer.Preview() : importer.Run(selection?.Included);
            if(!preview)report.Items.AddRange(SiteStage.Run(ui.ActiveUIDocument.Document,manifest).Items);
            simpleProgress?.Update("pipeline:complete",5,5);
            report.Save(reportPath);
            if(!preview && !string.IsNullOrEmpty(ui.ActiveUIDocument.Document.PathName)){ui.ActiveUIDocument.Document.Save();ImportJournal.Write(ui.ActiveUIDocument.Document,report);}
            ImportDone.Show(ImportDone.LogBeside(ui.ActiveUIDocument.Document.PathName), reportPath);
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            File.WriteAllText(Path.Combine(folder, "revit-fatal-error.txt"), ex.ToString());
            try { importer?.Report.Save(reportPath); } catch { /* Preserve original failure. */ }
            return Result.Failed;
        }
    }
}
