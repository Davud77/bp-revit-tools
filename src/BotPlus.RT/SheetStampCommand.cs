using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System.Windows.Interop;

namespace BotPlus.RT;

[Transaction(TransactionMode.Manual)]
public sealed class SheetStampCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        try
        {
            var ui = data.Application.ActiveUIDocument;
            if (ui == null || ui.Document.IsFamilyDocument) return Result.Cancelled;
            var doc = ui.Document;
            var reader = new Reader(doc);
            var items = reader.Sheets();
            if (items.Count == 0)
            {
                TaskDialog.Show("Штамп", "В проекте нет листов.");
                return Result.Cancelled;
            }
            var window = new SheetStampWindow(doc.Title, items, ui.ActiveView.Id.Value, fields =>
            {
                using var tx = new Transaction(doc, "BotPlus • Заполнение штампов");
                tx.Start();
                foreach (var field in fields) field.Apply();
                if (tx.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не применил изменения штампов.");
            });
            new WindowInteropHelper(window) { Owner = data.Application.MainWindowHandle };
            return window.ShowDialog() == true ? Result.Succeeded : Result.Cancelled;
        }
        catch (Exception ex) { message = ex.GetBaseException().Message; return Result.Failed; }
    }

    sealed class Reader(Document doc)
    {
        readonly Dictionary<(long,long),StampField> fields = [];
        readonly ProjectInfo project = doc.ProjectInformation;

        static Parameter? Named(Element element, params string[] aliases)
        {
            foreach (var name in aliases)
            {
                var found = element.GetParameters(name);
                if (found.Count == 1) return found[0];
                if (found.Count > 1) return null;
            }
            return null;
        }

        public List<StampSheet> Sheets()
        {
            var sets = new FilteredElementCollector(doc).OfClass(typeof(ViewSheetSet)).Cast<ViewSheetSet>()
                .SelectMany(set => set.Views.Cast<View>().OfType<ViewSheet>().Select(sheet => (sheet.Id.Value, set.Name)))
                .ToLookup(pair => pair.Value, pair => pair.Name);
            var blocks = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks)
                .WhereElementIsNotElementType().OfType<FamilyInstance>().ToLookup(b => b.OwnerViewId.Value);
            var items = new List<StampSheet>();
            foreach (var sheet in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>()
                .Where(s => !s.IsPlaceholder))
            {
                var block = blocks[sheet.Id.Value].OrderByDescending(b => b.Symbol.FamilyName.Contains("ОсновнаяНадпись",
                    StringComparison.OrdinalIgnoreCase)).ThenByDescending(b =>
                        b.get_Parameter(BuiltInParameter.SHEET_WIDTH)?.AsDouble() * b.get_Parameter(BuiltInParameter.SHEET_HEIGHT)?.AsDouble()).FirstOrDefault();
                var section = SheetCommands.FindParameter(sheet, block, "Section");
                items.Add(new(sheet.Id.Value, sheet.SheetNumber, sheet.Name, section?.AsString() ?? "",
                    doc.GetElement(sheet.SheetCollectionId)?.Name ?? "Без коллекции",
                    block == null ? "" : $"{block.Symbol.FamilyName} · {block.Name}",
                    () => Read(sheet, block!, section)) { Sets = sets[sheet.Id.Value].Distinct().ToArray() });
            }
            items.Sort((a,b) =>
            {
                int group = SheetList.Compare(a.Collection,b.Collection);
                if (group != 0) return group;
                int section = SheetList.Compare(a.Section,b.Section);
                return section == 0 ? SheetList.Compare(a.Number,b.Number) : section;
            });
            return items;
        }

        StampData Read(ViewSheet sheet, FamilyInstance block, Parameter? section)
        {
            var result = new StampData();
            bool On(string name, bool fallback = false) =>
                Named(block, name) is { StorageType: StorageType.Integer } value ? value.AsInteger() == 1 : fallback;
            Parameter? Custom(params string[] names) => Named(sheet, names) ?? Named(project, names) ?? Named(block, names);

            void Add(string key, string label, Parameter? parameter, bool editable = true)
            {
                if (parameter == null) return;
                var identity = (parameter.Element.Id.Value, parameter.Id.Value);
                if (!fields.TryGetValue(identity, out var field))
                {
                    bool shared = parameter.Element.Id == project.Id;
                    string value = parameter.StorageType switch
                    {
                        StorageType.String => parameter.AsString() ?? "",
                        StorageType.Integer => parameter.HasValue ? parameter.AsInteger().ToString() : "",
                        _ => parameter.AsValueString() ?? ""
                    };
                    void Write(string text)
                    {
                        bool ok;
                        if (parameter.StorageType == StorageType.Integer)
                        {
                            if (!int.TryParse(text, out int n) || n < 0)
                                throw new InvalidOperationException($"Лист {sheet.SheetNumber} • {label} — введите целое неотрицательное число.");
                            ok = parameter.Set(n);
                        }
                        else ok = parameter.Set(text);
                        if (!ok) throw new InvalidOperationException($"Не удалось записать поле «{label}».");
                    }
                    bool canWrite = editable && !parameter.IsReadOnly && parameter.StorageType is StorageType.String or StorageType.Integer;
                    fields[identity] = field = new StampField(label, value, shared, canWrite ? Write : null);
                }
                result.Fields[key] = field;
            }

            Add("number","Номер проекта", project.get_Parameter(BuiltInParameter.PROJECT_NUMBER));
            Add("section","Раздел проекта", section);
            Add("project","Наименование проекта", project.get_Parameter(BuiltInParameter.PROJECT_NAME));
            Add("stage","Стадия • Статус проекта", project.get_Parameter(BuiltInParameter.PROJECT_STATUS));
            Add("sheet","Номер листа", sheet.get_Parameter(BuiltInParameter.SHEET_NUMBER), false);
            Add("total","Количество листов", Named(sheet,"ADSK_Штамп_Количество листов","ADSK_Штамп Количество листов"));
            Add("showTotal","Показывать количество листов", Named(block, "Количество листов"));
            Add("date","Дата утверждения листа",sheet.get_Parameter(BuiltInParameter.SHEET_ISSUE_DATE));
            Add("building","Наименование здания",project.get_Parameter(BuiltInParameter.PROJECT_BUILDING_NAME));
            Add("object","Наименование объекта",Custom("ADSK_Штамп_Наименование объекта","ADSK_Штамп Наименование объекта"));
            if (On("Имя листа Польз"))
                Add("name","Название листа пользователя", Custom("ADSK_Штамп_Имя листа пользовательское","ADSK_Штамп_Имя листа Польз"));
            else Add("name","Название листа",sheet.get_Parameter(BuiltInParameter.SHEET_NAME));
            if (On("Организация Заказчик")) Add("company","Заказчик",project.get_Parameter(BuiltInParameter.CLIENT_NAME));
            else Add("company","Организация",project.get_Parameter(BuiltInParameter.PROJECT_ORGANIZATION_NAME));
            for (int i = 1; i <= 6; i++)
            {
                Parameter? Person(string part) => Custom($"ADSK_Штамп_{i} {part}", $"ADSK_Штамп Строка {i} {part}",
                    $"АDSK_Штамп Строка {i} {part}");
                Add($"role{i}", $"Строка {i} • должность", Person("должность"));
                Add($"person{i}", $"Строка {i} • фамилия", Person("фамилия"));
                Add($"showDate{i}", $"Строка {i} • отображать дату", Named(block, $"Строка{i}_Дата"));
            }
            foreach (var id in sheet.GetAllRevisionIds().TakeLast(4))
                if (doc.GetElement(id) is Revision rev)
                    result.Revisions.Add((sheet.GetRevisionNumberOnSheet(id) ?? "",rev.RevisionDate,rev.Description));
            return result;
        }
    }
}
