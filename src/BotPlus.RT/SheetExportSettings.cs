using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using BotPlus.Shared;

namespace BotPlus.RT;

internal sealed record SheetExportSettings
{
    internal const string Section = "ADSK_Штамп Раздел проекта";
    internal const string Combined = "Объединённый PDF";
    internal const string Inherit = "Из набора";
    internal const string Standard = "По умолчанию";
    internal const string DefaultDwgSetup = "ADSK_Все категории_Цвет как в проекте_2013";
    internal const string SheetSize = "По размеру листа";
    internal static readonly string[] Papers = [SheetSize, "ISO_A0","ISO_A1","ISO_A2","ISO_A3","ISO_A4",
        "ISO_B1","ISO_B2","ISO_B3","ISO_B4","ANSI_A","ANSI_B","ANSI_C","ANSI_D","ANSI_E",
        "ARCH_A","ARCH_B","ARCH_C","ARCH_D","ARCH_E","ARCH_E1","ARCH_E2","ARCH_E3"];
    public string[] Groups { get; set; } = ["Коллекция", Section];
    public string[] Formats { get; set; } = [Combined];
    public string Color { get; set; } = "Цвет";
    public string Folder { get; set; } = "";
    public string CombinedName { get; set; } = "Комплект";
    public string Paper { get; set; } = SheetSize;
    public string Orientation { get; set; } = "Автоматически";
    public bool Fit { get; set; } = true;
    public int Zoom { get; set; } = 100;
    public bool Center { get; set; } = true;
    public double X { get; set; }
    public double Y { get; set; }
    public string Quality { get; set; } = "Высокое";
    public bool Raster { get; set; }
    public bool Blue { get; set; }
    public bool HidePlanes { get; set; } = true;
    public bool HideTags { get; set; }
    public bool Mask { get; set; }
    public bool HideScopes { get; set; } = true;
    public bool HideCrop { get; set; } = true;
    public bool Thin { get; set; }
    public bool Background { get; set; }
    public bool DwgDefaultsApplied { get; set; }
    public string Setup { get; set; } = DefaultDwgSetup;
    public string Version { get; set; } = "2018";
    public string Units { get; set; } = Inherit;
    public string DwgColor { get; set; } = Inherit;
    public string Coordinates { get; set; } = Inherit;
    public string Merge { get; set; } = "Объединить";
    public string Lines { get; set; } = Inherit;

    internal SheetExportSettings ForProject(IEnumerable<string> setups) =>
        Setup == DefaultDwgSetup && !setups.Contains(Setup) ? this with { Setup = Standard } : this;

    internal static string SettingsFile => Path.Combine(Path.GetDirectoryName(BotPlusSettings.FilePath)!, "sheet-export.json");
    internal static SheetExportSettings Read(string file)
    {
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<SheetExportSettings>(File.ReadAllText(file))
                is { Groups: not null, Formats: not null } result)
            {
                // Older versions saved the entire settings file even when only PDF was used.
                if (!result.DwgDefaultsApplied && result.Setup == Standard && result.Version == Inherit &&
                    result.Units == Inherit && result.DwgColor == Inherit && result.Coordinates == Inherit &&
                    result.Merge == Inherit && result.Lines == Inherit)
                {
                    var defaults = new SheetExportSettings();
                    return result with { Setup = defaults.Setup, Version = defaults.Version, Merge = defaults.Merge };
                }
                return result;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }

    internal void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this with { DwgDefaultsApplied = true },
                new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, file, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

internal sealed class ExportOptionsWindow : Window
{
    readonly StackPanel form = new();
    readonly List<Action> apply = [];
    internal SheetExportSettings Settings { get; }

    internal ExportOptionsWindow(SheetExportSettings source, bool pdf, IEnumerable<string> setups)
    {
        Settings = source with { };
        Title = pdf ? "Параметры PDF" : "Параметры DWG";
        Width = 580; Height = Math.Min(SystemParameters.WorkArea.Height, pdf ? 670 : 460);
        MinWidth = 490; MinHeight = 350;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        BotPlusTheme.Apply(this);
        var root = new DockPanel { Margin = new(18) };
        Content = root;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        root.Children.Add(new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        if (pdf) Pdf(); else Dwg(setups);
        var save = new Button { Content = "Сохранить", IsDefault = true, Margin = new(8,10,0,0) };
        save.Click += (_, _) =>
        {
            try
            {
                foreach (var action in apply) action();
                DialogResult = true;
            }
            catch (FormatException e) { MessageBox.Show(this, e.Message, Title); }
        };
        actions.Children.Add(save);
        actions.Children.Add(new Button { Content = "Отмена", IsCancel = true, Margin = save.Margin });
    }

    void Label(string text) => form.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold,
        Margin = new(0,6,0,7), TextWrapping = TextWrapping.Wrap });

    T Field<T>(string title, T control) where T : Control
    {
        var line = new DockPanel { Margin = new(0,2,12,2) };
        line.Children.Add(new TextBlock { Text = title, Width = 160, VerticalAlignment = VerticalAlignment.Center });
        line.Children.Add(control);
        form.Children.Add(line);
        return control;
    }

    ComboBox Choice(string title, string current, Action<string> setter, params string[] choices)
    {
        var box = Field(title, new ComboBox { ItemsSource = choices, SelectedIndex = Math.Max(0, Array.IndexOf(choices, current)) });
        apply.Add(() => setter((string)box.SelectedItem));
        return box;
    }

    CheckBox Check(string label, bool current, Action<bool> setter)
    {
        var box = new CheckBox { Content = label, IsChecked = current, Margin = new(0,4,0,4) };
        form.Children.Add(box);
        apply.Add(() => setter(box.IsChecked == true));
        return box;
    }

    void Pdf()
    {
        var s = Settings;
        Label("Бумага и размещение");
        var paper = Choice("Размер", s.Paper, v => s.Paper = v, SheetExportSettings.Papers);
        var orientation = Choice("Ориентация", s.Orientation, v => s.Orientation = v, "Автоматически", "Книжная", "Альбомная");
        var fit = Check("Вписать в лист", s.Fit, v => s.Fit = v);
        var zoom = Field("Масштаб, %", new TextBox { Text = s.Zoom.ToString() });
        var center = Check("Разместить по центру", s.Center, v => s.Center = v);
        var x = Field("Слева, мм", new TextBox { Text = s.X.ToString() });
        var y = Field("Снизу, мм", new TextBox { Text = s.Y.ToString() });
        void Update()
        {
            bool fixedSize = paper.SelectedIndex > 0;
            orientation.IsEnabled = center.IsEnabled = fit.IsEnabled = fixedSize;
            zoom.IsEnabled = fixedSize && fit.IsChecked != true;
            x.IsEnabled = y.IsEnabled = fixedSize && center.IsChecked != true;
        }
        paper.SelectionChanged += (_, _) => Update();
        fit.Click += (_, _) => Update();
        center.Click += (_, _) => Update();
        Update();
        apply.Add(() =>
        {
            if (zoom.IsEnabled)
            {
                if (!int.TryParse(zoom.Text, out int n) || n < 1 || n > 1000)
                    throw new FormatException("Введите масштаб от 1 до 1000 %.");
                s.Zoom = n;
            }
            static double Offset(string value) =>
                double.TryParse(value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) &&
                double.IsFinite(n) ? n : throw new FormatException("Проверьте смещения в миллиметрах.");
            if (x.IsEnabled) { s.X = Offset(x.Text); s.Y = Offset(y.Text); }
        });
        Label("Графика");
        Choice("Качество растра", s.Quality, v => s.Quality = v, "Низкое", "Среднее", "Высокое", "Презентационное");
        Check("Всегда использовать растровую обработку", s.Raster, v => s.Raster = v);
        Check("Выделять ссылки синим при цветной печати", s.Blue, v => s.Blue = v);
        Check("Скрыть опорные и рабочие плоскости", s.HidePlanes, v => s.HidePlanes = v);
        Check("Скрыть неиспользуемые марки видов", s.HideTags, v => s.HideTags = v);
        Check("Маскировать совпадающие линии границами областей", s.Mask, v => s.Mask = v);
        Check("Скрыть границы областей видимости", s.HideScopes, v => s.HideScopes = v);
        Check("Скрыть границы обрезки", s.HideCrop, v => s.HideCrop = v);
        Check("Заменить полутона тонкими линиями", s.Thin, v => s.Thin = v);
        Check("Экспорт в фоновом режиме", s.Background, v => s.Background = v);
    }

    void Dwg(IEnumerable<string> setups)
    {
        var s = Settings;
        const string inherit = SheetExportSettings.Inherit;
        Label("Настройки текущего проекта");
        Choice("Набор Revit", s.Setup, v => s.Setup = v, [SheetExportSettings.Standard, .. setups]);
        Label("Переопределения для этой выгрузки");
        Choice("Версия AutoCAD", s.Version, v => s.Version = v, inherit, "2018", "2013", "2010", "2007");
        Choice("Единицы", s.Units, v => s.Units = v, inherit, "мм", "см", "м", "дюймы", "футы");
        Choice("Цвета", s.DwgColor, v => s.DwgColor = v, inherit, "Индексированные", "Истинные", "Как на виде");
        Choice("Координаты", s.Coordinates, v => s.Coordinates = v, inherit, "Внутренние", "Общие");
        Choice("Виды и ссылки", s.Merge, v => s.Merge = v, inherit, "Объединить", "Внешние ссылки");
        Choice("Масштаб линий", s.Lines, v => s.Lines = v, inherit, "По виду", "По модели", "По листу");
        Label("Слои, шрифты и штриховки берутся из выбранного набора. Настройки проекта не изменяются.");
    }
}
