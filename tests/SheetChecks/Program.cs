using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Reflection;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;
using BotPlus.RT;
using BotPlus.Shared;

internal static class Program
{
    static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T result) yield return result;
            foreach (var nested in Find<T>(child)) yield return nested;
        }
    }

    static void Benchmark(int count)
    {
        var rows = Enumerable.Range(1, count).Select(i => new SheetRow(i, i.ToString(), $"План {i}")).ToList();
        foreach (var r in rows) r.Load("Section", "Раздел " + (r.Id * 13 % 19), true);
        var watch = Stopwatch.StartNew();
        var window = new SheetWindow(rows, false, "Тест", null, new(), 1) { ShowActivated = false };
        window.Show();
        window.UpdateLayout();
        long open = watch.ElapsedMilliseconds;
        var grid = Find<DataGrid>(window).Single();
        var header = Find<DataGridColumnHeader>(grid).Single(h => Equals(h.Content, "Раздел проекта"));
        var click = typeof(DataGridColumnHeader).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var times = new List<long>();
        for (int i = 0; i < 7; i++)
        {
            watch.Restart();
            click.Invoke(header, null);
            window.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            times.Add(watch.ElapsedMilliseconds);
            if (header.Column.SortDirection == null) throw new Exception("Sort not invoked");
            var displayed = grid.Items.Cast<SheetWindow.Slot>().Select(s => s.Row["Section"]).ToArray();
            if (displayed.Zip(displayed.Skip(1)).Any(pair => SheetList.Compare(pair.First, pair.Second) * (i % 2 == 0 ? 1 : -1) > 0))
                throw new Exception("Wrong order");
        }
        Console.WriteLine($"Rows {count}, open {open} ms, median sort {times.Order().ElementAt(3)} ms, samples {string.Join(",",times)}");
        window.Close();
    }

    static void CheckExportOrder()
    {
        var rows = new List<SheetRow>();
        void Add(long id, string collection, string code, string block, string number)
        {
            var row = new SheetRow(id,number,$"План {id}") { Block = block, Marked = true };
            row.Fields["Коллекция"] = collection;
            row.Fields[SheetExportSettings.Section] = code;
            rows.Add(row);
        }
        Add(1,"Том 10","В1","А1","1");
        Add(2,"Том 2","К10","А1","3");
        Add(3,"Том 2","К2","А2","10");
        Add(4,"Том 2","К2","А2","2");
        Add(5,"Том 2","К2","А3","1");
        Add(6,"Том 2","В1","А3","12");
        var window = new SheetWindow(rows,true,"Проверка",null,new(),1) { ShowActivated = false };
        window.Show();
        window.UpdateLayout();
        var grid = Find<DataGrid>(window).Single();
        var levels = Find<ComboBox>(window).Where(c => c.Items.Contains("Коллекция")).ToList();
        void Expect(params long[] ids)
        {
            if (!grid.Items.Cast<SheetRow>().Select(r => r.Id).SequenceEqual(ids) ||
                !window.SelectedForExport().Select(r => r.Id).SequenceEqual(ids)) throw new Exception("Export order");
        }
        Expect(6,5,4,3,2,1);
        levels[2].SelectedItem = "Основная надпись";
        Expect(6,4,3,5,2,1);
        var search = Find<TextBox>(window).First();
        search.Text = "План 3";
        if (grid.Items.Count != 1 || !SheetJob.Plan(window.SelectedForExport(),window.Formats,window.Settings)
            .Single().Ids.SequenceEqual(new long[]{6,4,3,5,2,1})) throw new Exception("Filtered PDF order");
        search.Clear();
        levels[0].SelectedItem = SheetExportSettings.Section;
        levels[1].SelectedItem = "Коллекция";
        Expect(6,1,4,3,5,2);
        foreach (var level in levels) level.SelectedIndex = 0;
        Expect(1,5,4,2,3,6);
        window.Close();
    }

    static void CheckFiles()
    {
        var root = Directory.CreateTempSubdirectory("bp-sheet-");
        try
        {
            string path = Path.Combine(root.FullName, "options.json");
            File.WriteAllText(path, """{"Setup":"По умолчанию","Version":"Из набора","Merge":"Из набора","Background":true}""");
            var migrated = SheetExportSettings.Read(path);
            if (!migrated.Background || migrated.Setup != SheetExportSettings.DefaultDwgSetup ||
                migrated.Version != "2018" || migrated.Merge != "Объединить" ||
                migrated.ForProject([]).Setup != SheetExportSettings.Standard ||
                migrated.ForProject([SheetExportSettings.DefaultDwgSetup]).Setup != SheetExportSettings.DefaultDwgSetup)
                throw new Exception("DWG defaults and project fallback");
            (migrated with { Setup = SheetExportSettings.Standard, Version = SheetExportSettings.Inherit,
                Merge = SheetExportSettings.Inherit }).Save(path);
            if (SheetExportSettings.Read(path).Setup != SheetExportSettings.Standard)
                throw new Exception("DWG user override");
            var settings = new SheetExportSettings { Background = true, Paper = "ISO_A3", Setup = "ADSK", Version = "2013",
                Groups = ["Коллекция", SheetExportSettings.Section, "Основная надпись"], CombinedName = "ИОС4.pdf" };
            settings.Save(path);
            var saved = SheetExportSettings.Read(path);
            if (!saved.Background || saved.Setup != "ADSK" || saved.Version != "2013" || saved.Paper != "ISO_A3"
                || !saved.Groups.SequenceEqual(settings.Groups)) throw new Exception("Saved settings");
            var jobs = SheetJob.Plan([new(1,"1","Лист"), new(2,"2","План")],
                [SheetExportSettings.Combined, "DWG", "PDF", "DXF", "DWF", "DWFx"], saved).ToArray();
            if (jobs.Length != 11 || jobs[0].Name != "ИОС4" || jobs[0].Ids.Length != 2 ||
                !jobs.Select(j => j.DirectoryName).Distinct().SequenceEqual(["PDF","DWG","DXF","DWF","DWFx"]))
                throw new Exception("Format directories");
            var output = new SheetOutput(root.FullName, jobs[1]);
            var target = jobs[1].Target(root.FullName);
            File.WriteAllText(target, "old");
            File.WriteAllText(Path.Combine(output.Staging, Path.GetFileName(target)), "new");
            File.WriteAllText(Path.Combine(output.Staging, "reference.dwg"), "ref");
            if (output.Publish(_ => false) || File.ReadAllText(target) != "old") throw new Exception("Decline replacement");
            if (!output.Publish(files => files.Single() == target) || File.ReadAllText(target) != "new" ||
                !File.Exists(Path.Combine(output.Destination, "reference.dwg"))) throw new Exception("Approve replacement");
            output.Cleanup();
            var pdf = new SheetOutput(root.FullName, jobs[0]);
            var pdfFile = Path.Combine(pdf.Staging, "ИОС4.pdf");
            File.WriteAllText(pdfFile, "%PDF-1.7 partial");
            if (pdf.HasClosedPdf()) throw new Exception("Incomplete output");
            File.AppendAllText(pdfFile, "\n%%EOF\n");
            if (!pdf.HasClosedPdf()) throw new Exception("Complete output");
            pdf.Cleanup();
        }
        finally { root.Delete(true); }
    }

    static void CheckStamp(string[] args, bool dark)
    {
        BotPlusTheme.Override = dark;
        var stage = new StampField("Статус проекта", "Р", true, _ => { });
        var items = Enumerable.Range(1, 21).Select(n =>
        {
            string title = n == 1 ? "Общие данные" : $"План отопления {n-1} этажа";
            string section = n <= 12 ? "ОВ" : "ВК";
            return new StampSheet(n, n.ToString(), title, section, "Корпус 1", n == 21 ? "" : "ADSK_ОсновнаяНадпись · Форма 3", () =>
            {
                var data = new StampData();
                void Field(string key, string value, bool shared = false) => data.Fields[key] = new(key,value,shared,_ => { });
                Field("number", "24-015", true);
                Field("section", section);
                Field("project", "Жилой комплекс с подземной автостоянкой", true);
                Field("building", "Жилой дом № 1", true);
                Field("object", "Корпус 1");
                Field("name", title);
                data.Fields["company"] = new("Организация", "Проектное бюро", true, _ => { });
                data.Fields["sheet"] = new("Номер листа", n.ToString());
                data.Fields["stage"] = stage;
                Field("total", "20");
                Field("showTotal", "0");
                Field("date", n == 13 ? "" : "12.26");
                data.Revisions.Add(("1","11.26","Изменение 1"));
                string[] roles = ["Разраб.", "Проверил", "Гл. спец.", "", "Н. контр.", "ГИП"];
                string[] names = ["Иванов", "Петров", "Орлова", "", "Зотов", "Волков"];
                for (int i = 0; i < roles.Length; i++)
                {
                    Field($"role{i+1}", roles[i]);
                    Field($"person{i+1}", names[i]);
                    Field($"showDate{i+1}", "0");
                }
                return data;
            }) { Sets = n < 4 ? ["Том 1", "Выпуск"] : ["Выпуск"] };
        }).ToList();
        var window = new SheetStampWindow("Демонстрационный проект", items, 4, _ => { }) { ShowActivated = false };
        window.Show();
        window.UpdateLayout();
        var list = Find<DataGrid>(window).Single();
        var stamp = Find<Canvas>(window).Single(c => c.Width == 1004);
        if (Find<TextBlock>(stamp).Any(t => t.Text is "Взам. инв. №" or "Подп. и дата" or "Инв. № подл.") ||
            stamp.Children.OfType<Border>().Any(b => Canvas.GetLeft(b) < 0 || Canvas.GetTop(b) < 0 ||
                Canvas.GetLeft(b) + b.Width > stamp.Width || Canvas.GetTop(b) + b.Height > stamp.Height))
            throw new Exception("Stamp boundaries");
        if (list.Columns[2].ActualWidth < 110) throw new Exception("Stamp list name width");
        if (list.SelectedItem != items[3] || items.Count(s => s.Loaded != null) != 1) throw new Exception("Stamp initial sheet");
        TextBox Input(string key) => Find<TextBox>(window).Single(b => Equals(b.Tag,key));
        foreach (var (key, hint) in new[] { ("role4", "Должность 4"), ("person4", "Фамилия 4") })
        {
            var input = Input(key);
            var prompt = Find<TextBlock>(window).Single(t => t.Text == hint);
            if (!prompt.IsVisible || input.Text != "") throw new Exception("Missing stamp hint");
            input.Text = "А";
            if (prompt.IsVisible) throw new Exception("Hint overlaps text");
            input.Clear();
            if (!prompt.IsVisible || window.Changes.Length != 0) throw new Exception("Hint reset");
        }
        void Click(string caption) => Find<Button>(window).Single(b => Equals(b.Content, caption))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var editor = Input("section");
        editor.Text = "ВК";
        list.SelectedItem = items[1];
        if (items[1].Loaded == null) throw new Exception($"Switch sheet {list.SelectedIndex}");
        if (window.Changes.Length != 1 || items[3].Loaded!["section"]!.Value != "ВК" ||
            items[1].Loaded!["section"]!.Value != "ОВ") throw new Exception("Sheet fields");
        stage.Update("П");
        if (window.Changes.Length != 2) throw new Exception("Shared fields");
        stage.Reset();
        items[3].Loaded!["section"]!.Reset();
        list.SelectedItem = items.Last();
        if (items.Last().Loaded != null || window.Changes.Length != 0) throw new Exception("Sheet without stamp");
        list.SelectedItem = items[3];
        var grouping = Find<ComboBox>(window).Single();
        grouping.SelectedItem = "Разделы проекта";
        window.UpdateLayout();
        var tree = Find<TreeView>(window).Single();
        var group = tree.Items.Cast<TreeViewItem>().Single(i => i.Header.ToString() == "ОВ   (12)");
        group.IsExpanded = true;
        group.IsSelected = true;
        window.UpdateLayout();
        if (Input("name").Text.Length > 0) throw new Exception("Mixed field");
        Input("person1").Text = "Сидоров";
        Click("Отображать даты");
        Click("Отображать количество листов");
        if (items.Take(12).Any(i => i.Load()["person1"]!.Value != "Сидоров" || i.Load()["name"]!.Value != i.Name ||
            i.Load()["total"]!.Value != "12" || i.Load()["showTotal"]!.Value != "1" ||
            !i.Load().DateVisible(1) || i.Load().DateVisible(4)) || items[13].Load()["person1"]!.Changed)
            throw new Exception("Stamp group edit");
        if (items[1].Load()["date"]!.Value != "12.26")
            throw new Exception("Issue date");
        Input("role4").Text = "ГАП";
        if (!items[0].Load().DateVisible(4)) throw new Exception("Automatic date");
        Input("role4").Text = "";
        if (items[0].Load().DateVisible(4)) throw new Exception("Empty role");
        if (args.Length > 0)
        {
            Directory.CreateDirectory(args[0]);
            window.UpdateLayout();
            var content = (FrameworkElement)window.Content;
            var bmp = new RenderTargetBitmap((int)content.ActualWidth + 32, (int)content.ActualHeight + 32, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(window);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var file = File.Create(Path.Combine(args[0], $"Stamp-{dark}.png"));
            png.Save(file);
        }
        grouping.SelectedIndex = 1;
        window.UpdateLayout();
        var set = tree.Items.Cast<TreeViewItem>().Single(i => i.Header.ToString() == "Том 1   (3)");
        set.IsSelected = true;
        window.UpdateLayout();
        Input("role2").Text = "ГИП";
        if (items.Take(3).Any(s => s.Load()["role2"]!.Value != "ГИП") || items[3].Load()["role2"]!.Value == "ГИП")
            throw new Exception("Saved print set");
        var search = Find<TextBox>(window).Single(b => Equals(b.ToolTip,"Номер, название, раздел или коллекция"));
        search.Text = "Общие данные";
        window.UpdateLayout();
        tree.Items.Cast<TreeViewItem>().Single(i => i.Header.ToString() == "Том 1   (3)").IsSelected = true;
        Click("Отображать количество листов");
        if (items.Take(3).Any(s => s.Load()["total"]!.Value != "3") || items[3].Load()["total"]!.Value != "12")
            throw new Exception("Filtered total");
        search.Clear();
        grouping.SelectedIndex = 0;
        list.SelectedItem = items[12];
        Click("Отображать даты");
        if (items[12].Load()["date"]!.Value != DateTime.Today.ToString("dd.MM.yy")) throw new Exception("Insert date");
        foreach (var field in window.Changes) field.Reset();
        if (list.Visibility != Visibility.Visible) throw new Exception("Flat list");
        window.Close();
    }

    [STAThread] static void Main(string[] args)
    {
        CheckFiles();
        var used = new HashSet<string>();
        if (SheetList.FileStem("a:b", used) != "a_b" || SheetList.FileStem("a/b", used) != "a_b (2)") throw new Exception("File names");
        try { SheetList.Validate([new(1,"A","A"), new(2,"a","B")]); throw new Exception("Duplicate number"); }
        catch (InvalidOperationException) { }
        SheetList.Validate([new(1,"A","A"), new(2,"A","B") { CollectionId = 3 }]);
        var order = new List<SheetRow> {
            new(1, "1", "А") { Group = "Б", ["Section"] = "01" },
            new(2, "10", "Б") { Group = "А", ["Section"] = "01" },
            new(3, "2", "В") { Group = "А", ["Section"] = "01" },
            new(4, "1", "Г") { Group = "А", ["Section"] = "02" }
        };
        order.Sort(SheetList.DefaultOrder);
        if (!order.Select(r => r.Id).SequenceEqual(new long[] {3,2,4,1})) throw new Exception("Initial order");
        var fill = new List<SheetRow> { new(1, "ОВ-009", "План 09 этажа"), new(2,"2","B"), new(3,"3","C") };
        fill[0]["Section"] = "ИОС2";
        fill[1].Load("Section", "—", false);
        foreach (var key in new[] { "Name", "Number", "Section" }) SheetWindow.Fill(fill, 0, 2, key, false);
        if (fill[1].Number != "ОВ-010" || fill[2].Name != "План 11 этажа" ||
            fill[1]["Section"] != "—" || fill[2]["Section"] != "ИОС2") throw new Exception("Fill");
        SheetWindow.Fill(fill, 0, 2, "Name", true);
        if (fill[2].Name != fill[0].Name || SheetList.AsInteger("Format", "А3") != 3 ||
            SheetList.AsInteger("Portrait", "Книжная") != 1 || SheetList.AsInteger("Custom", "Нет") != 0)
            throw new Exception("Sheet fields");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        CheckExportOrder();
        if (!args.Contains("--bench"))
        {
            CheckStamp(args, true);
            CheckStamp(args, false);
            if (args.Contains("--stamp")) { app.Shutdown(); Console.WriteLine("PASS Stamp"); return; }
        }
        if (args.Contains("--bench"))
        {
            Benchmark(29);
            Benchmark(1000);
            app.Shutdown();
            return;
        }
        foreach (bool dark in new[] { true, false })
        foreach (bool export in new[] { true, false })
        {
            BotPlusTheme.Override = dark;
            var rows = Enumerable.Range(1, 15).Select(i => new SheetRow(i,i.ToString(), $"План этажа {i}")
                { Block = "Основная надпись · Форма 3", Width = 594, Height = 420 }).ToList();
            foreach (var row in rows)
            {
                row.Fields["Коллекция"] = row.Id < 5 ? "Корпус 1" : "Корпус 2";
                row.Fields[SheetExportSettings.Section] = row.Id % 2 == 1 ? "ОВ" : "ВК";
            }
            foreach (var row in rows)
            {
                row.Load("Section", "ИОС2", true);
                row.Load("Stage", "Р", row.Id != 3);
                row.Load("Format", "А3", true);
                row.Load("Factor", "1", true);
                row.Load("Portrait", "Альбомная", true);
                row.Load("Custom", "Нет", true);
            }
            var window = new SheetWindow(rows, export, "Демонстрационный проект", null, new() { [1] = "Форма 3" }, 1)
                { ShowActivated = false };
            window.Show(); window.UpdateLayout();
            void Click(string caption) => Find<Button>(window).First(b => Equals(b.Content, caption))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (export)
            {
                if (!window.Formats.SequenceEqual([SheetExportSettings.Combined])) throw new Exception("Combined default");
                var levels = Find<ComboBox>(window).Where(c => c.Items.Contains("Коллекция")).ToList();
                if (levels.Count != 3 || !Equals(levels[0].SelectedItem,"Коллекция") ||
                    !Equals(levels[1].SelectedItem,SheetExportSettings.Section)) throw new Exception("Default grouping");
                levels[2].SelectedItem = "Основная надпись";
                window.UpdateLayout();
                var check = Find<CheckBox>(window).First(c => Equals(c.Tag, "group"));
                check.IsChecked = true;
                check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (rows.Count(r => r.Marked) != 4) throw new Exception("Group selection");
                levels[2].SelectedIndex = 0;
                window.UpdateLayout();
                window.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                check = Find<CheckBox>(window).First(c => Equals(c.Tag, "group"));
                var nested = Find<CheckBox>(window).First(c => Equals(c.Tag, "group") &&
                    c.DataContext is System.Windows.Data.CollectionViewGroup { Name: "ОВ" });
                nested.IsChecked = false;
                nested.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (rows.Count(r => r.Marked) != 2) throw new Exception("Nested selection");
                Click("Снять все");
                if (rows.Any(r => r.Marked) || check.IsChecked == true) throw new Exception("Clear selection");
                Click("Выбрать видимые");
                if (check.IsChecked != true) throw new Exception("Header selection");
                foreach (var pdf in new[] {true, false})
                {
                    var dialog = new ExportOptionsWindow(new(), pdf, ["ADSK",SheetExportSettings.DefaultDwgSetup]) { Owner = window, ShowActivated = false };
                    dialog.ContentRendered += (_, _) =>
                    {
                        if (pdf) Find<CheckBox>(dialog).Single(b => Equals(b.Content, "Экспорт в фоновом режиме")).IsChecked = true;
                        else if (!Find<ComboBox>(dialog).Select(c => c.SelectedItem).SequenceEqual(new object[] {
                            "ADSK_Все категории_Цвет как в проекте_2013", "2018", "Из набора", "Из набора",
                            "Из набора", "Объединить", "Из набора" })) throw new Exception("DWG dialog defaults");
                        dialog.UpdateLayout();
                        if (args.Length > 0)
                        {
                            Directory.CreateDirectory(args[0]);
                            var bmp = new RenderTargetBitmap((int)dialog.ActualWidth, (int)dialog.ActualHeight - 38, 96, 96, PixelFormats.Pbgra32);
                            bmp.Render(dialog);
                            var png = new PngBitmapEncoder();
                            png.Frames.Add(BitmapFrame.Create(bmp));
                            using var file = File.Create(Path.Combine(args[0], $"{(pdf ? "PDF" : "DWG")}-{dark}.png"));
                            png.Save(file);
                        }
                        Find<Button>(dialog).First(b => Equals(b.Content, "Сохранить")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    };
                    if (dialog.ShowDialog() != true || (pdf ? !dialog.Settings.Background : dialog.Settings.Setup != SheetExportSettings.DefaultDwgSetup))
                        throw new Exception("Options dialog");
                }
            }
            else
            {
                var grid = Find<DataGrid>(window).Single();
                Click("Действия  ▾");
                var menu = grid.ContextMenu;
                menu.UpdateLayout();
                if (!menu.IsOpen || menu.Items.Count != 6 || VisualTreeHelper.GetChild(menu,0) is not Border { Child: ItemsPresenter })
                    throw new Exception("Actions menu layout");
                if (args.Length > 0)
                {
                    var image = new RenderTargetBitmap((int)menu.ActualWidth, (int)menu.ActualHeight, 96,96,PixelFormats.Pbgra32);
                    image.Render(menu);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(image));
                    using var output = File.Create(Path.Combine(args[0], $"Actions-{dark}.png"));
                    png.Save(output);
                }
                menu.IsOpen = false;
                void ActionItem(string name)
                {
                    if (name != "Удалить")
                        window.Dispatcher.BeginInvoke(new Action(() => window.OwnedWindows.Cast<Window>().Single().DialogResult = true));
                    grid.ContextMenu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, name))
                        .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    window.UpdateLayout();
                }
                if (grid.SelectionMode != DataGridSelectionMode.Extended || grid.SelectionUnit != DataGridSelectionUnit.FullRow)
                    throw new Exception("Row selection mode");
                grid.SelectedItems.Add(grid.Items[2]);
                grid.SelectedItems.Add(grid.Items[3]);
                if (!rows[2].Marked || !rows[3].Marked) throw new Exception("Selection sync");
                grid.UnselectAll();
                ActionItem("Добавить снизу");
                if (rows.Count != 16 || rows.Last().Number != "16") throw new Exception("Add");
                ActionItem("Удалить");
                if (window.Deleted.Count != 0) throw new Exception("Draft delete");
                rows[0].Marked = true;
                ActionItem("Удалить");
                if (rows.Count != 14 || window.Deleted.Single().Id != 1) throw new Exception("Pending deletion");
                Click("Вернуть удалённые (1)");
                if (rows.Count != 15 || window.Deleted.Count != 0) throw new Exception("Restore");
                Click("Выбрать все");
                Click("Снять все");
                if (rows.Any(r => r.Marked)) throw new Exception("Toggle all");
                Click("Выбрать все");
                ActionItem("Перенумеровать");
                if (rows.Count != 15 || rows.First().Number != "01") throw new Exception("Numbering");
                if (window.ActualWidth >= 1280 && Find<ScrollViewer>(window).Any(s => s.Content is WrapPanel && s.ScrollableWidth > 0))
                    throw new Exception("Toolbar does not fit");
                if (grid.Columns.Any(c => c.Header.ToString()!.Contains("мм"))) throw new Exception("Old columns");
                if (!grid.Columns.Skip(1).Take(3).Select(c => c.Header).SequenceEqual(new[] {"Коллекция", "Раздел проекта", "Номер"}))
                    throw new Exception("Column order");
                grid.CurrentCell = new DataGridCellInfo(grid.Items[0], grid.Columns[3]);
                grid.SelectedItem = grid.Items[0];
                window.UpdateLayout();
                if (!Find<Border>(grid).Any(b => Equals(b.Tag,"FillHandle"))) throw new Exception("No handle");
                if (!Find<DataGridCell>(grid).Any(c => Equals(c.Tag, "Stage") && !c.IsEnabled)) throw new Exception("Locked field");
                var target = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(4);
                var point = target.TranslatePoint(new Point(135, 14), grid);
                if (grid.InputHitTest(point) is not DependencyObject hit || ItemsControl.ContainerFromElement(grid, hit) != target)
                    throw new Exception("Fill hit testing");
                grid.CurrentCell = new DataGridCellInfo(grid.Items[0], grid.Columns[2]);
                if (!grid.BeginEdit()) throw new Exception("Begin edit");
                window.UpdateLayout();
                var editor = Find<TextBox>(grid).Single(b => b.DataContext == grid.Items[0]);
                editor.Text = "ИОС3";
                if (!grid.CommitEdit(DataGridEditingUnit.Row, true) || rows.First()["Section"] != "ИОС3")
                    throw new Exception("Field editing");
                SheetWindow.Fill(rows, 0, 4, "Section", false);
                var header = Find<DataGridColumnHeader>(grid).Single(h => Equals(h.Content, "Раздел проекта"));
                typeof(DataGridColumnHeader).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(header, null);
                window.UpdateLayout();
                var sorted = grid.Items.Cast<SheetWindow.Slot>().Select(s => s.Row).ToList();
                if (sorted[0] != rows[5]) throw new Exception("Section sort");
                foreach (var (index, key, total, value) in new[] { (6,"Format",5,"А5"), (7,"Factor",10,"10") })
                {
                    grid.CurrentCell = new DataGridCellInfo(grid.Items[0], grid.Columns[index]);
                    if (!grid.BeginEdit()) throw new Exception("Choice edit");
                    grid.UpdateLayout();
                    window.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    var combo = Find<ComboBox>(grid).Single(b => b.DataContext == grid.Items[0]);
                    if (combo.Items.Count != total || !combo.IsDropDownOpen) throw new Exception($"Choice {key} {combo.Items.Count} open={combo.IsDropDownOpen}");
                    combo.SelectedIndex = total - 1;
                    combo.IsDropDownOpen = false;
                    if (!grid.CommitEdit(DataGridEditingUnit.Row, true) || rows[5][key] != value)
                        throw new Exception($"Choice {key} {rows[5][key]}");
                }
                sorted[0]["Section"] = "ОВ";
                SheetWindow.Fill(sorted, 0, 4, "Section", false);
                if (rows[9]["Section"] != "ОВ" || rows[0]["Section"] != "ИОС3") throw new Exception("Fill after sort");
                grid.CurrentCell = new DataGridCellInfo(grid.Items[0], grid.Columns[2]);
                grid.SelectedItem = grid.Items[0];
                grid.UnselectAll();
                grid.SelectedItem = grid.Items[0];
                long preview = 0;
                window.PreviewSheet = (_,r) => preview = r.Id;
                Click("Предпросмотр");
                if (preview != sorted[0].Id) throw new Exception("Preview");
                ActionItem("Копировать сверху");
                if (rows[0].SourceId != sorted[0].Id || rows[1] != sorted[0]) throw new Exception("Copy above");
                ActionItem("Добавить снизу");
                if (rows[1].Id != 0 || rows[2] != sorted[0]) throw new Exception("Add below");
                void Enter(int index, bool accept)
                {
                    grid.SelectedItem = grid.Items[index];
                    grid.CurrentCell = new DataGridCellInfo(grid.Items[index], grid.Columns[3]);
                    if (!grid.BeginEdit()) throw new Exception("Number edit");
                    grid.UpdateLayout();
                    window.ConfirmNumber = _ => accept;
                    Find<TextBox>(grid).Single(b => b.DataContext == grid.Items[index]).Text = rows[2].Number;
                    if (!grid.CommitEdit(DataGridEditingUnit.Row,true)) throw new Exception("Number commit");
                    window.UpdateLayout();
                }
                string old = rows[0].Number;
                Enter(0,false);
                if (rows[0].Number != old) throw new Exception("Duplicate cancel");
                Enter(0,true);
                Enter(1,true);
                if (rows.Take(3).Select(r=>r.Number).Distinct().Count()!=3 ||
                    rows.Take(3).Select(r=>SheetList.Visible(r.Number)).Distinct().Count()!=1)
                    throw new Exception("Distinct hidden numbers");
                grid.UnselectAll();
                grid.UpdateLayout();
                var colors = Find<DataGridRow>(grid).Where(r => r.Item is SheetWindow.Slot { Row.Id: 0 }).Select(r => r.Background).ToList();
                if (colors.Distinct().Count() != 2) throw new Exception("New and duplicate colors");
            }
            if (args.Length > 0)
            {
                Directory.CreateDirectory(args[0]);
                window.UpdateLayout();
                var content = (FrameworkElement)window.Content;
                var bmp = new RenderTargetBitmap((int)content.ActualWidth + 32, (int)content.ActualHeight + 32, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(window);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bmp));
                using var file = File.Create(Path.Combine(args[0], $"{(export ? "Export" : "Manager")}-{dark}.png"));
                encoder.Save(file);
            }
            window.Close();
        }
        var open = new SheetWindow([new(21,"1","План"),new(22,"2","Схема")], false, "Тест", null, new(), 21);
        open.ContentRendered += (_,_) =>
        {
            Find<DataGrid>(open).Single().SelectedIndex = 1;
            Find<Button>(open).Single(b => Equals(b.Content,"Открыть лист")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        if (open.ShowDialog()!=true || open.OpenId!=22) throw new Exception("Open selected sheet");
        app.Shutdown();
        Console.WriteLine("PASS Sheets");
    }
}
namespace Autodesk.Revit.UI
{
    public enum UITheme { Light, Dark }
    public static class UIThemeManager { public static UITheme CurrentTheme => UITheme.Light; }
}
