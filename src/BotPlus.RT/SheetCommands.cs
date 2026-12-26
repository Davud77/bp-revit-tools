using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace BotPlus.RT;

[Transaction(TransactionMode.Manual)]
public sealed class SheetManagerCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) =>
        SheetCommands.Run(data.Application, false, ref message);
}

[Transaction(TransactionMode.Manual)]
public sealed class SheetExportCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) =>
        SheetCommands.Run(data.Application, true, ref message);
}

internal static class SheetCommands
{
    internal static Result Run(UIApplication app, bool export, ref string message)
    {
        try
        {
            var ui = app.ActiveUIDocument;
            if (ui == null || ui.Document.IsFamilyDocument) return Result.Cancelled;
            var doc = ui.Document;
            var blocks = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks)
                .WhereElementIsElementType().OfType<FamilySymbol>().OrderBy(s => s.FamilyName).ThenBy(s => s.Name)
                .ToDictionary(s => s.Id.Value, s => $"{s.FamilyName} · {s.Name}");
            var placed = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks)
                .WhereElementIsNotElementType().OfType<FamilyInstance>().GroupBy(b => b.OwnerViewId.Value)
                .ToDictionary(g => g.Key, g => g.Count() == 1 ? g.First() : g.MaxBy(b =>
                    (Size(b, BuiltInParameter.SHEET_WIDTH) ?? 0) * (Size(b, BuiltInParameter.SHEET_HEIGHT) ?? 0)));
            var collections = new Dictionary<long, string> { [ElementId.InvalidElementId.Value] = "Без коллекции" };
            var rows = new List<SheetRow>();
            foreach (var sheet in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>()
                .Where(s => !s.IsPlaceholder && (!export || s.CanBePrinted)))
            {
                var block = placed.GetValueOrDefault(sheet.Id.Value);
                var collection = sheet.SheetCollectionId;
                if (!collections.TryGetValue(collection.Value, out string? groupName))
                    collections[collection.Value] = groupName = doc.GetElement(collection)?.Name ?? "Без коллекции";
                var row = new SheetRow(sheet.Id.Value, sheet.SheetNumber, sheet.Name)
                {
                    CollectionId = collection.Value,
                    Group = groupName,
                    Block = block == null ? "—" : blocks.GetValueOrDefault(block.GetTypeId().Value) ?? block.Name,
                    Width = export ? Size(block, BuiltInParameter.SHEET_WIDTH) : null,
                    Height = export ? Size(block, BuiltInParameter.SHEET_HEIGHT) : null
                };
                row.Fields["Коллекция"] = row.Group;
                if (!export)
                {
                    row.InstanceId = block?.Id.Value;
                    foreach (var key in SheetList.Labels.Keys)
                    {
                        var parameter = FindParameter(sheet, block, key);
                        var value = parameter == null ? "—" : key switch
                        {
                            "Section" or "Stage" => parameter.AsString() ?? "",
                            "Portrait" => parameter.AsInteger() == 1 ? "Книжная" : "Альбомная",
                            "Custom" => parameter.AsInteger() == 1 ? "Да" : "Нет",
                            "Format" => "А" + parameter.AsInteger(),
                            _ => parameter.AsInteger().ToString()
                        };
                        row.Load(key, value, parameter is { IsReadOnly: false });
                    }
                }
                if (export)
                {
                    row.Fields[SheetExportSettings.Section] = FindParameter(sheet, block, "Section")?.AsString() ?? "";
                    foreach (Parameter p in sheet.Parameters)
                        if (p.StorageType == StorageType.String && !string.IsNullOrWhiteSpace(p.AsString()))
                            row.Fields.TryAdd(p.Definition.Name, p.AsString());
                }
                rows.Add(row);
            }
            if (export && rows.Count == 0)
            {
                TaskDialog.Show("Экспорт листов", "В проекте нет доступных для печати листов.");
                return Result.Cancelled;
            }
            string? directory = File.Exists(doc.PathName) ? Path.GetDirectoryName(doc.PathName) : null;
            var window = new SheetWindow(rows, export, doc.Title, directory, blocks, ui.ActiveView.Id.Value,
                export ? BaseExportOptions.GetPredefinedSetupNames(doc).Order().ToArray() : [], SheetExportSettings.SettingsFile)
                {
                    SaveChanges = deleted => Save(doc, rows, deleted),
                    PreviewSheet = (owner, row) =>
                    {
                        using var preview = new PreviewControl(doc, new ElementId(row.Id));
                        var dialog = new System.Windows.Window
                        {
                            Owner = owner, Title = $"Предпросмотр • {row.OriginalNumber} — {row.OriginalName} • В модели",
                            Width = owner.ActualWidth * .92, Height = owner.ActualHeight * .95,
                            WindowStartupLocation = System.Windows.WindowStartupLocation.CenterOwner,
                            Content = preview
                        };
                        dialog.ShowDialog();
                    }
                };
            new WindowInteropHelper(window) { Owner = app.MainWindowHandle };
            if (window.ShowDialog() != true) return Result.Cancelled;
            if (window.OpenId is long id) ui.RequestViewChange((ViewSheet)doc.GetElement(new ElementId(id)));
            if (export)
            {
                var settings = window.ProjectSettings;
                var jobs = SheetJob.Plan(window.Output, window.Formats, settings)
                    .OrderBy(j => j.Pdf && settings.Background);
                new ExportBatch(app, doc, window.Folder, settings, new Queue<SheetJob>(jobs)).Start();
            }
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            message = ex.GetBaseException().Message;
            return Result.Failed;
        }
    }

    static int? Size(Element? block, BuiltInParameter parameter) =>
        block?.get_Parameter(parameter) is { HasValue: true, StorageType: StorageType.Double } p
            ? (int)Math.Round(UnitUtils.ConvertFromInternalUnits(p.AsDouble(), UnitTypeId.Millimeters)) : null;

    static readonly SheetDuplicateOption[] Modes =
    [
        SheetDuplicateOption.DuplicateEmptySheet, SheetDuplicateOption.DuplicateSheetWithDetailing,
        SheetDuplicateOption.DuplicateSheetWithViewsOnly, SheetDuplicateOption.DuplicateSheetWithViewsAndDetailing,
        SheetDuplicateOption.DuplicateSheetWithViewsAsDependent
    ];

    static readonly Guid SectionParameter = new("7f0c8590-53a2-4ddf-aaed-c70eb9b687bc");

    internal static Parameter? FindParameter(ViewSheet sheet, FamilyInstance? instance, string key)
    {
        if (key == "Section" && sheet.get_Parameter(SectionParameter) is { StorageType: StorageType.String } section)
            return section;
        bool text = key is "Stage" or "Section";
        string label = SheetList.Labels[key];
        string[] names = key switch
        {
            "Format" => [label, "Формат A", "Формат"],
            "Stage" => ["ADSK_Штамп Стадия", label, "ADSK_Стадия", "Стадия проекта", "ADSK_Стадия проекта"],
            "Section" => ["ADSK_Штамп Раздел проекта", label, "ADSK_Раздел проекта", "Раздел Проекта", "ADSK_Раздел"],
            _ => [label]
        };
        Element?[] sources = text ? [sheet, instance] : [instance];
        foreach (var element in sources)
        {
            if (element == null) continue;
            foreach (var name in names)
            {
                var matches = element.GetParameters(name)
                    .Where(p => p.StorageType == (text ? StorageType.String : StorageType.Integer)).ToList();
                if (matches.Count > 1) return null;
                if (matches.Count == 1) return matches[0];
            }
        }
        return null;
    }

    static void WriteFields(Document doc, ViewSheet sheet, SheetRow row)
    {
        if (!row.Edits.Any()) return;
        FamilyInstance? block = null;
        if (row.InstanceId is long id) block = doc.GetElement(new ElementId(id)) as FamilyInstance;
        else if (row.Id == 0)
        {
            doc.Regenerate();
            block = new FilteredElementCollector(doc).OwnedByView(sheet.Id).OfCategory(BuiltInCategory.OST_TitleBlocks)
                .OfType<FamilyInstance>().OrderByDescending(b =>
                    (Size(b, BuiltInParameter.SHEET_WIDTH) ?? 0) * (Size(b, BuiltInParameter.SHEET_HEIGHT) ?? 0)).FirstOrDefault();
        }
        foreach (string key in row.Edits.OrderBy(k => k == "Custom" ? 0 : 1))
        {
            var p = FindParameter(sheet, block, key);
            string field = $"Лист {row.Number} • {SheetList.Labels[key]}";
            if (p == null || p.IsReadOnly) throw new InvalidOperationException($"{field} — параметр отсутствует или защищён.");
            if (p.StorageType == StorageType.String)
            {
                if ((p.AsString() ?? "") != row[key] && !p.Set(row[key])) throw new InvalidOperationException(field);
            }
            else
            {
                int n = SheetList.AsInteger(key, row[key]);
                if (p.AsInteger() != n && !p.Set(n)) throw new InvalidOperationException(field);
            }
        }
    }

    static void Save(Document doc, List<SheetRow> rows, IReadOnlyList<SheetRow> deleted)
    {
        if (deleted.Count == 0 && !rows.Any(r => r.Changed)) return;
        using var transaction = new Transaction(doc, "BotPlus • Менеджер листов");
        transaction.Start();
        try
        {
            ViewSheet Sheet(long id) => (ViewSheet)doc.GetElement(new ElementId(id));
            // Free all edited numbers before swaps and cyclic renumbering.
            // Keep originals alive until any pending copies have been made.
            foreach (var row in rows.Where(r => r.Id != 0 && r.Number != r.OriginalNumber).Concat(deleted))
                Sheet(row.Id).SheetNumber = Guid.NewGuid().ToString("N");
            foreach (var row in rows.Where(r => r.Changed))
            {
                var sheet = row.Id != 0 ? Sheet(row.Id) : row.SourceId is long source
                    ? (ViewSheet)doc.GetElement(Sheet(source).Duplicate(Modes[row.DuplicateMode]))
                    : ViewSheet.Create(doc, new ElementId(row.BlockId!.Value));
                if (row.Id == 0 && sheet.SheetCollectionId.Value != row.CollectionId)
                    sheet.SheetCollectionId = new ElementId(row.CollectionId);
                if (row.Id == 0 || row.Number != row.OriginalNumber) sheet.SheetNumber = row.Number.Trim();
                if (row.Id == 0 || row.Name != row.OriginalName) sheet.Name = row.Name.Trim();
                WriteFields(doc, sheet, row);
                if (row.Id == 0) row.CreatedId = sheet.Id.Value;
            }
            if (deleted.Count > 0)
            {
                var ids = deleted.Select(r => new ElementId(r.Id)).ToHashSet();
                var protectedViews = new FilteredElementCollector(doc).OfClass(typeof(View)).ToElementIds().ToHashSet();
                protectedViews.ExceptWith(ids);
                var removed = doc.Delete(ids.ToList());
                if (!ids.IsSubsetOf(removed) || protectedViews.Overlaps(removed))
                    throw new InvalidOperationException("Удаление отменено. Проверьте зависимости листов и видов.");
            }
            if (transaction.Commit() != TransactionStatus.Committed)
                throw new InvalidOperationException("Revit не применил изменения листов.");
        }
        catch
        {
            if (transaction.GetStatus() == TransactionStatus.Started) transaction.RollBack();
            throw;
        }
    }

    sealed class ExportBatch(UIApplication app, Document doc, string root, SheetExportSettings settings, Queue<SheetJob> jobs)
    {
        readonly List<string> errors = [];
        readonly HashSet<string> approved = new(StringComparer.OrdinalIgnoreCase);
        int done, skipped;
        SheetOutput? pending;
        SheetJob? current;
        bool? completed;
        DateTime started, nextCheck;

        static System.Windows.MessageBoxResult Confirm(string[] paths) => System.Windows.MessageBox.Show(
            $"Заменить существующие файлы ({paths.Length})?\n\n" +
            string.Join("\n", paths.Take(12).Select(p => Path.GetRelativePath(Path.GetDirectoryName(Path.GetDirectoryName(p)!)!, p))) +
            (paths.Length > 12 ? $"\n… и ещё {paths.Length - 12}" : "") +
            "\n\n«Нет» — пропустить совпадения. «Отмена» — остановить оставшийся экспорт.",
            "Экспорт листов", System.Windows.MessageBoxButton.YesNoCancel,
            System.Windows.MessageBoxImage.Warning, System.Windows.MessageBoxResult.No);

        public void Start()
        {
            var existing = jobs.Select(j => j.Target(root)).Where(File.Exists).ToArray();
            if (existing.Length > 0)
            {
                var response = Confirm(existing);
                if (response == System.Windows.MessageBoxResult.Cancel) return;
                if (response == System.Windows.MessageBoxResult.Yes) approved.UnionWith(existing);
                else
                {
                    var keep = jobs.Where(j => !existing.Contains(j.Target(root), StringComparer.OrdinalIgnoreCase)).ToList();
                    skipped = jobs.Count - keep.Count;
                    jobs.Clear();
                    foreach (var job in keep) jobs.Enqueue(job);
                }
            }
            Continue();
        }

        bool Allow(string[] paths)
        {
            var unknown = paths.Where(p => !approved.Remove(p)).ToArray();
            if (unknown.Length == 0) return true;
            var answer = Confirm(unknown);
            if (answer == System.Windows.MessageBoxResult.Cancel) { skipped += jobs.Count; jobs.Clear(); }
            return answer == System.Windows.MessageBoxResult.Yes;
        }

        void Publish(bool success)
        {
            if (!success) throw new IOException("Revit не завершил экспорт.");
            if (pending!.Publish(Allow)) done++;
            else skipped++;
        }

        void Cleanup()
        {
            try { pending?.Cleanup(); }
            catch (Exception ex) { errors.Add(ex.Message); }
            pending = null;
        }

        void Continue()
        {
            while (jobs.TryDequeue(out current))
            {
                bool background = current.Pdf && settings.Background;
                try
                {
                    if (!doc.IsValidObject)
                    {
                        skipped += jobs.Count + 1;
                        jobs.Clear();
                        errors.Add("Документ закрыт.");
                        break;
                    }
                    pending = new SheetOutput(root, current);
                    if (background)
                    {
                        started = DateTime.UtcNow;
                        nextCheck = started.AddSeconds(3);
                        app.Application.FileExported += Finished;
                        app.Idling += OnIdle;
                    }
                    bool ok = Write(doc, pending.Staging, current, settings);
                    if (background && ok) return;
                    Publish(ok);
                }
                catch (Exception ex) { errors.Add($"{current.Format} • {current.Name} — {ex.GetBaseException().Message}"); }
                if (background) Detach();
                Cleanup();
            }

            var result = new TaskDialog("Экспорт листов")
            {
                MainInstruction = $"Выполнено — {done}. Пропущено — {skipped}. Ошибок — {errors.Count}.",
                MainContent = root, ExpandedContent = string.Join(Environment.NewLine, errors)
            };
            if (Directory.Exists(root)) result.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Открыть папку");
            if (result.Show() == TaskDialogResult.CommandLink1)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(root) { UseShellExecute = true });
        }

        // Revit permits only one background PDF export per document. Resume in the next API context.
        void Finished(object? sender, Autodesk.Revit.DB.Events.FileExportedEventArgs e)
        {
            if (pending == null || string.IsNullOrEmpty(e.Path)) return;
            if (e.Path.Contains(Path.GetFileName(pending.Staging), StringComparison.OrdinalIgnoreCase))
                completed = e.Status == Autodesk.Revit.DB.Events.RevitAPIEventStatus.Succeeded;
        }

        void Detach()
        {
            app.Application.FileExported -= Finished;
            app.Idling -= OnIdle;
            completed = null;
        }

        void OnIdle(object? sender, Autodesk.Revit.UI.Events.IdlingEventArgs e)
        {
            if (completed == null)
            {
                // Some hosts only report a template path in FileExported. Wait for a closed, complete PDF.
                var now = DateTime.UtcNow;
                if (now < nextCheck) return;
                nextCheck = now.AddSeconds(2);
                if (pending!.HasClosedPdf()) completed = true;
                else if (doc.IsValidObject && now - started < TimeSpan.FromHours(2)) return;
                else
                {
                    Detach();
                    errors.Add($"Не удалось подтвердить завершение PDF. Проверьте папку {pending.Staging}");
                    skipped += jobs.Count;
                    jobs.Clear();
                    Continue();
                    return;
                }
            }
            bool ok = completed == true;
            Detach();
            try { Publish(ok); }
            catch (Exception ex) { errors.Add($"PDF • {current?.Name} — {ex.GetBaseException().Message}"); }
            Cleanup();
            Continue();
        }
    }

    static PDFExportOptions PdfOptions(SheetJob job, SheetExportSettings s)
    {
        var pdf = new PDFExportOptions
        {
            Combine = true, FileName = job.Name,
            ColorDepth = job.Color switch { "Полутона" => ColorDepthType.GrayScale, "Чёрные линии" => ColorDepthType.BlackLine, _ => ColorDepthType.Color },
            RasterQuality = s.Quality switch
            {
                "Низкое" => RasterQualityType.Low, "Среднее" => RasterQualityType.Medium,
                "Презентационное" => RasterQualityType.Presentation, _ => RasterQualityType.High
            },
            AlwaysUseRaster = s.Raster, ViewLinksInBlue = s.Blue && job.Color == "Цвет",
            HideReferencePlane = s.HidePlanes, HideUnreferencedViewTags = s.HideTags,
            MaskCoincidentLines = s.Mask, HideScopeBoxes = s.HideScopes, HideCropBoundaries = s.HideCrop,
            ReplaceHalftoneWithThinLines = s.Thin, PaperFormat = ExportPaperFormat.Default
        };
        if (s.Paper != SheetExportSettings.SheetSize)
        {
            pdf.PaperFormat = Enum.Parse<ExportPaperFormat>(s.Paper);
            pdf.PaperOrientation = s.Orientation switch
            {
                "Книжная" => PageOrientationType.Portrait, "Альбомная" => PageOrientationType.Landscape, _ => PageOrientationType.Auto
            };
            pdf.ZoomType = s.Fit ? ZoomType.FitToPage : ZoomType.Zoom;
            if (!s.Fit) pdf.ZoomPercentage = s.Zoom;
            pdf.PaperPlacement = s.Center ? PaperPlacementType.Center : PaperPlacementType.LowerLeft;
            if (!s.Center)
            {
                pdf.OriginOffsetX = UnitUtils.ConvertToInternalUnits(s.X, UnitTypeId.Millimeters);
                pdf.OriginOffsetY = UnitUtils.ConvertToInternalUnits(s.Y, UnitTypeId.Millimeters);
            }
        }
        pdf.SetExportInBackground(s.Background);
        return pdf;
    }

    static DWGExportOptions DwgOptions(Document doc, SheetExportSettings s)
    {
        var dwg = s.Setup == SheetExportSettings.Standard ? new DWGExportOptions { MergedViews = true } :
            DWGExportOptions.GetPredefinedOptions(doc, s.Setup) ?? throw new InvalidOperationException("Набор DWG не найден.");
        const string inherit = SheetExportSettings.Inherit;
        if (s.Version != inherit) dwg.FileVersion = Enum.Parse<ACADVersion>("R" + s.Version);
        if (s.Units != inherit) dwg.TargetUnit = s.Units switch
        {
            "мм" => ExportUnit.Millimeter, "см" => ExportUnit.Centimeter, "м" => ExportUnit.Meter,
            "дюймы" => ExportUnit.Inch, _ => ExportUnit.Foot
        };
        if (s.DwgColor != inherit) dwg.Colors = s.DwgColor switch
        {
            "Индексированные" => ExportColorMode.IndexColors, "Истинные" => ExportColorMode.TrueColor, _ => ExportColorMode.TrueColorPerView
        };
        if (s.Coordinates != inherit) dwg.SharedCoords = s.Coordinates == "Общие";
        if (s.Merge != inherit) dwg.MergedViews = s.Merge == "Объединить";
        if (s.Lines != inherit) dwg.LineScaling = s.Lines switch
        {
            "По виду" => LineScaling.ViewScale, "По модели" => LineScaling.ModelSpace, _ => LineScaling.PaperSpace
        };
        return dwg;
    }

    static bool Write(Document doc, string path, SheetJob job, SheetExportSettings settings)
    {
        var ids = job.Ids.Select(id => new ElementId(id)).ToList();
        string name = job.Name;
        switch (job.Format)
        {
            case "PDF":
            case SheetExportSettings.Combined:
                using (var pdf = PdfOptions(job, settings)) return doc.Export(path, ids, pdf);
            case "DWG":
                using (var dwg = DwgOptions(doc, settings)) return doc.Export(path, name, ids, dwg);
            case "DXF":
                using (var dxf = new DXFExportOptions()) return doc.Export(path, name, ids, dxf);
            default:
            {
                using var views = new ViewSet();
                views.Insert((ViewSheet)doc.GetElement(ids[0]));
                return job.Format == "DWF" ? doc.Export(path, name, views, new DWFExportOptions())
                    : doc.Export(path, name, views, new DWFXExportOptions());
            }
        }
    }
}
