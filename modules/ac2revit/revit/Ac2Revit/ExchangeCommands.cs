using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System.Windows;
using BotPlus.Shared;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Ac2Revit;

public sealed class AlwaysAvailable : IExternalCommandAvailability
{
    public bool IsCommandAvailable(UIApplication app,CategorySet categories)=>true;
}
[Transaction(TransactionMode.Manual)]
public sealed class ExportArchicadCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data,ref string message,ElementSet elements)=>ExchangeCommands.Export(data.Application,false,ref message);
}
[Transaction(TransactionMode.Manual)]
public sealed class TransferCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data,ref string message,ElementSet elements)=>ExchangeCommands.Export(data.Application,true,ref message);
}
[Transaction(TransactionMode.Manual)]
public sealed class BuildFrameCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data,ref string message,ElementSet elements)
        =>Run(data.Application,ref message);
    internal static Result Run(UIApplication ui,ref string message)
    {
        try
        {
            var path=ExchangeServices.LastSession();
            if(!PipelineRunner.IsPipeline(path))throw new InvalidDataException("Для каркаса нужен готовый экспорт JSON + IFC.");
            ExchangeCommands.NewProject(ui,path,ExchangeServices.LastTemplate(ui.Application.DefaultProjectTemplate));
            return Command.RunPath(ui,path,ref message,mode:AssemblyMode.Frame);
        }
        catch(OperationCanceledException){return Result.Cancelled;}
        catch(Exception ex){message=ex.Message;return Result.Failed;}
    }
}
[Transaction(TransactionMode.Manual)]
public sealed class EnrichCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data,ref string message,ElementSet elements)
        =>Run(data.Application,ref message);
    internal static Result Run(UIApplication ui,ref string message)
    {
        try
        {
            var doc=ui.ActiveUIDocument?.Document;
            if(doc==null || doc.IsFamilyDocument || doc.IsReadOnly)throw new InvalidDataException("Откройте доступный для записи RVT каркаса.");
            return Command.RunPath(ui,FrameLink.Resolve(doc),ref message,mode:AssemblyMode.Enrich);
        }
        catch(Exception ex){message=ex.Message;return Result.Failed;}
    }
}
[Transaction(TransactionMode.Manual)]
public sealed class BuildLatestCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data,ref string message,ElementSet elements)
        =>Run(data.Application,ref message);
    internal static Result Run(UIApplication ui,ref string message)
    {
        try
        {
            string path=ExchangeServices.LastSession();
            var dialog=new TaskDialog("Сборка экспорта"){MainInstruction="Куда собрать последний завершённый экспорт?",MainContent=path,
                CommonButtons=TaskDialogCommonButtons.Cancel};
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1,"Создать новый проект Revit","Исходная модель Revit остаётся открытой.");
            if(ui.ActiveUIDocument?.Document is Document doc && !doc.IsFamilyDocument && !doc.IsReadOnly)
                dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2,"Использовать текущий проект","Повторный импорт использует сохранённые GUID элементов.");
            var selected=dialog.Show();
            if(selected==TaskDialogResult.Cancel)return Result.Cancelled;
            if(selected==TaskDialogResult.CommandLink1)ExchangeCommands.NewProject(ui,path,ExchangeServices.LastTemplate(ui.Application.DefaultProjectTemplate));
            return Command.RunPath(ui,path,ref message);
        }
        catch(OperationCanceledException){return Result.Cancelled;}
        catch(Exception ex){message=ex.Message;return Result.Failed;}
    }
}
[Transaction(TransactionMode.Manual)]
public sealed class ExchangeFolderCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data,ref string message,ElementSet elements)
    {try{ExchangeServices.OpenFolder(ExchangeServices.Sessions);return Result.Succeeded;}catch(OperationCanceledException){return Result.Cancelled;}
        catch(Exception ex){message=ex.Message;return Result.Failed;}}
}
[Transaction(TransactionMode.Manual)]
public sealed class ContinueSessionCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data,ref string message,ElementSet elements)
    {
        try
        {
            var dialog=new OpenFileDialog{Title="Выберите session.json сохранённого экспорта",Filter="Сеанс Archicad|session.json|JSON|*.json",InitialDirectory=ExchangeServices.Sessions};
            if(dialog.ShowDialog()!=true)return Result.Cancelled;
            var action=new TaskDialog("Продолжить сеанс"){MainInstruction="Что сделать после подготовки экспорта?",CommonButtons=TaskDialogCommonButtons.Cancel};
            action.AddCommandLink(TaskDialogCommandLinkId.CommandLink1,"Только экспорт","Сохранить выгрузку без создания модели Revit.");
            action.AddCommandLink(TaskDialogCommandLinkId.CommandLink2,"Экспортировать и собрать","Перейти к выбору режима сборки RVT.");
            var result=action.Show();
            if(result is not (TaskDialogResult.CommandLink1 or TaskDialogResult.CommandLink2))return Result.Cancelled;
            return ExchangeCommands.Export(data.Application,result==TaskDialogResult.CommandLink2,ref message,ExchangeServices.CheckedPath(dialog.FileName));
        }
        catch(OperationCanceledException){return Result.Cancelled;}
        catch(Exception ex){message=ex.Message;return Result.Failed;}
    }
}
internal static class ExchangeCommands
{
    public static Result Export(UIApplication ui,bool build,ref string message,string resumeSession="")
    {
        try
        {
            var window=new ExchangeWindow(ui.MainWindowHandle,build,ui.ActiveUIDocument?.Document is Document d && !d.IsFamilyDocument && !d.IsReadOnly,ui.Application.DefaultProjectTemplate,resumeSession);
            if(window.ShowDialog()!=true)return Result.Cancelled;
            if(window.RelationWarning.Length>0)TaskDialog.Show("Ac2Revit — неполные связи",window.RelationWarning);
            if(window.ExportOnly){TaskDialog.Show("Экспорт IFC","IFC сохранён: "+window.ExportFolder+"\nДля открытия IFC используйте Файл → Открыть → IFC в Revit.");ExchangeServices.OpenFolder(window.ExportFolder);return Result.Succeeded;}
            if(!build){TaskDialog.Show("Экспорт Archicad","Экспорт и подготовка завершены.\n\n"+window.PipelinePath+"\n\nНажмите «Собрать каркас» (JSON + IFC) или «Собрать полностью» для построения модели.");return Result.Succeeded;}
            if(window.CreateNewProject)NewProject(ui,window.PipelinePath,window.TemplatePath,window.OutputPath);
            return Command.RunPath(ui,window.PipelinePath,ref message,mode:window.BuildMode);
        }
        catch(OperationCanceledException){return Result.Cancelled;}
        catch(Exception ex){message=ex.Message;return Result.Failed;}
    }
    public static void NewProject(UIApplication ui,string pipeline,string template,string output="")
    {
        if(string.IsNullOrWhiteSpace(output))
        {
            var dialog=new SaveFileDialog{Title="Сохранить импортируемую модель Revit",Filter="Модель Revit|*.rvt",FileName=Path.GetFileName(ExchangeServices.DefaultModelPath(ExchangeServices.LastProjectName())),InitialDirectory=ExchangeServices.Outputs,OverwritePrompt=false};
            if(dialog.ShowDialog()!=true)throw new OperationCanceledException("Создание модели отменено.");output=dialog.FileName;
        }
        output=Path.GetFullPath(output);
        if(!output.EndsWith(".rvt",StringComparison.OrdinalIgnoreCase)||File.Exists(output))throw new IOException("Выберите новое имя RVT: существующий файл не перезаписывается.");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        // Save a new metric project before the pipeline, allowing stage checkpoints.
        var document=string.IsNullOrWhiteSpace(template)?ui.Application.NewProjectDocument(UnitSystem.Metric):ui.Application.NewProjectDocument(template);
        try{document.SaveAs(output,new SaveAsOptions{MaximumBackups=1});}
        finally{document.Close(false);}
        ui.OpenAndActivateDocument(output);
    }
}
internal sealed class ImportProgress : IDisposable
{
    readonly Window window;
    readonly TextBlock label=new(){Text="Подготовка импорта…",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(18)};
    readonly ProgressBar bar=new(){Height=6,Margin=new Thickness(18,0,18,18)};
    readonly TextBlock overallLabel=new(){Margin=new Thickness(18,16,18,7),FontWeight=FontWeights.SemiBold};
    readonly ProgressBar overallBar=new(){Height=12,Maximum=100,Margin=new Thickness(18,0,18,0)};
    readonly System.Diagnostics.Stopwatch elapsed=System.Diagnostics.Stopwatch.StartNew();
    internal ImportProgressState State {get;}=new();
    bool closing;
    public ImportProgress(IntPtr owner)
    {
        var content=new StackPanel();content.Children.Add(overallLabel);content.Children.Add(overallBar);content.Children.Add(label);content.Children.Add(bar);
        window=new Window{Title="BotPlus RT — Сборка модели Archicad",Width=580,Height=230,ResizeMode=ResizeMode.NoResize,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=content,ShowInTaskbar=false};BotPlusTheme.Apply(window);
        new WindowInteropHelper(window){Owner=owner};
        window.Closing+=(_,e)=>{if(!closing)e.Cancel=true;};window.Show();
    }
    public void Update(string phase,int done,int total)
    {
        State.Update(phase,done,total);
        string Title(string name)=>name.StartsWith("supplemental:",StringComparison.Ordinal)?"Дополнительная IFC-геометрия: "+name[13..]:name switch
        {
            "resources"=>"Ресурсы проекта", "site"=>"Расположение, север и единицы", "levels"=>"Уровни", "materials"=>"Материалы", "types"=>"Типы конструкций",
            "prepareHatchMapping"=>"Подбор штриховок шаблона", "hatchMapping"=>"Штриховки материалов", "elementHatches"=>"Штриховки элементов на видах", "grids"=>"Оси",
            "simpleColumns"=>"Простые колонны", "columnBodies"=>"Геометрия сложных колонн", "profileColumns"=>"Профили колонн",
            "columnBehavior"=>"Конструктивное поведение колонн", "wallsSlabsMorphs"=>"Стены и перекрытия", "wallCompletion" or "missingWalls" or "wallGeometry" or "wallGeometryPreparation"=>"Дополнение стен",
            "beamBodies"=>"Геометрия балок", "rectangularBeams"=>"Прямоугольные балки", "nativeCutBeams"=>"Подрезки балок",
            "openingsAndFillings" or "openingCuts"=>"Проёмы", "fillingDoor"=>"Двери", "fillingWindow"=>"Окна",
            "roomSeparators"=>"Границы помещений", "wallJoinsAndRooms"=>"Сопряжения и помещения", "wallTopology"=>"Сопряжения стен",
            "evaluatedWallPreparation"=>"Подготовка тел стен Archicad", "evaluatedWallGeometry"=>"Сверка стен с Archicad",
            "zoneAreas"=>"Площади помещений", "roomBoundaryAudit"=>"Проверка границ помещений", "views"=>"Планы и 3D-вид", "levelExtents"=>"Границы уровней по зданию", "surfacePaint"=>"Цвета поверхностей", "wallRoofAttach"=>"Верх стен по крыше",
            "serviceCuts"=>"Служебные вырезы", "nativeDimensions"=>"Нативные размеры", "openZoneRecovery"=>"Границы открытых помещений", "roomTags"=>"Марки помещений", "nativeTerrain"=>"Рельеф Mesh → Toposolid", "columnCompletion"=>"Дополнение колонн", "gridLabels"=>"Подписи осей",
            "roomSeparatorRecheck"=>"Проверка границ помещений", "separatorAudit"=>"Аудит разделителей", "hatchAudit"=>"Аудит штриховок", "sourceCoverage"=>"Проверка полноты переноса",
            "memoryCheckpoint"=>"Сохранение и повторное открытие RVT",
            "elements"=>"Построение элементов", "referencePlanes"=>"Привязки стен", _=>name
        };
        overallLabel.Text=State.Complete?"Сборка завершена · 100%":State.Stages>0?$"Общий прогресс: {Math.Floor(State.Percent):0}% · этап {State.Stage+1} из {State.Stages}":"Подготовка сборки…";
        overallBar.IsIndeterminate=State.Stages==0&&!State.Complete;overallBar.Value=State.Percent;
        string detail=phase.StartsWith("pipeline:end:",StringComparison.Ordinal)?"Этап завершён":State.Total>0?$"Обработано: {State.Done} / {State.Total}":"Выполняется…";
        label.Text=$"{Title(State.StageName)}\n{Title(State.Phase)} · {detail}\nПрошло: {elapsed.Elapsed:hh\\:mm\\:ss}. Общий процент рассчитан по этапам, не по времени.";
        bar.IsIndeterminate=State.Total==0&&!State.Complete;bar.Maximum=Math.Max(State.Total,1);bar.Value=Math.Min(State.Done,bar.Maximum);
        // Render messages only. Revit API stays on the original command thread.
        window.Dispatcher.Invoke(()=>{},DispatcherPriority.Render);
    }
    public void Dispose(){closing=true;window.Close();}
    internal void Capture(string path)
    {
        var content=(FrameworkElement)window.Content;content.UpdateLayout();var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth),(int)Math.Ceiling(content.ActualHeight),96,96,System.Windows.Media.PixelFormats.Pbgra32);bitmap.Render(content);
        var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));using var stream=File.Create(path);encoder.Save(stream);
    }
}
