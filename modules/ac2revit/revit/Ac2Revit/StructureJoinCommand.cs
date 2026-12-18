using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Ac2Revit;

[Transaction(TransactionMode.Manual)]
public sealed class StructureJoinCommand:IExternalCommand
{
    public Result Execute(ExternalCommandData data,ref string message,ElementSet elements)=>Run(data.Application,ref message);

    internal static Result Run(UIApplication app,ref string message)
    {
        const string title="Ac2Revit — Сопряжения каркаса";
        try
        {
            var ui=app.ActiveUIDocument;
            if(ui==null || ui.Document.IsFamilyDocument || ui.Document.IsReadOnly)
                throw new InvalidOperationException("Откройте доступную для редактирования модель Revit.");
            var doc=ui.Document;
            var chosen=ui.Selection.GetElementIds().ToHashSet();
            var categories=new[]{BuiltInCategory.OST_StructuralColumns,BuiltInCategory.OST_Columns,
                BuiltInCategory.OST_StructuralFraming,BuiltInCategory.OST_Walls,BuiltInCategory.OST_Floors};
            var groups=new Dictionary<string,Dictionary<string,Element>>();
            int meshes=0;
            foreach(var element in new FilteredElementCollector(doc).WhereElementIsNotElementType()
                .WherePasses(new ElementMulticategoryFilter(categories)))
            {
                if(chosen.Count>1 && !chosen.Contains(element.Id))continue;
                if(Storage.Read(element) is not { } tag || !Guid.TryParse(tag.Key,out _))continue;
                if(element is DirectShape && (chosen.Count==0 || chosen.Contains(element.Id)))meshes++;
                if(element is not (FamilyInstance or Floor or Wall))continue;
                if(!groups.TryGetValue(tag.Project,out var group))groups[tag.Project]=group=new(StringComparer.OrdinalIgnoreCase);
                if(!group.TryAdd(tag.Key,element))throw new InvalidDataException("Дубликат исходного GUID "+tag.Key);
            }
            var matches=groups.Where(g=>chosen.Count==0 || g.Value.Values.Any(el=>chosen.Contains(el.Id))).ToList();
            if(matches.Count==0 || chosen.Count>1 && !matches.Any(g=>g.Value.Count>=2))
                throw new InvalidOperationException($"Нет нативных элементов одной модели Ac2Revit для сопряжения. Геометрия DirectShape ({meshes}) требует пересборки.");
            string scope=chosen.Count switch {0=>"Все нативные элементы каркаса Ac2Revit",1=>"Выбранный элемент и его соседи Ac2Revit",_=>"Только пары внутри выделения"};
            var ask=new TaskDialog(title){MainInstruction=scope,MainContent="Проверить сопряжения колонн и ригелей и исправить порядок подрезки? Изменения можно отменить одной командой. Пропущено DirectShape: "+meshes,
                CommonButtons=TaskDialogCommonButtons.Yes|TaskDialogCommonButtons.Cancel,DefaultButton=TaskDialogResult.Cancel};
            if(ask.Show()!=TaskDialogResult.Yes)return Result.Cancelled;
            using var batch=new TransactionGroup(doc,title);
            batch.Start();
            var report=new Report{Mode="structureJoins"};
            foreach(var group in matches)
                SlabWallJoin.JoinStructure(doc,group.Value,report,selected:chosen.Count==1?chosen:null);
            var folder=ExchangeServices.Sessions;
            Directory.CreateDirectory(folder);
            string path=Path.Combine(folder,"structure-joins-"+DateTime.Now.ToString("yyyyMMdd-HHmmssfff")+".json");
            if(batch.Assimilate()!=TransactionStatus.Committed)throw new InvalidOperationException("Сопряжения не сохранены.");
            try{report.Save(path);}
            catch(IOException ex){path="Не удалось записать отчёт. "+ex.Message;}
            TaskDialog.Show(title,string.Join("\n",report.Items.Where(i=>i.Status=="joined").Select(i=>i.Message))+"\n\nОтчёт: "+path);
            return Result.Succeeded;
        }
        catch(Exception ex){message=ex.Message;return Result.Failed;}
    }
}
