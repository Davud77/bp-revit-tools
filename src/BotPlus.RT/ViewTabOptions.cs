using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;

namespace BotPlus.RT;

internal sealed class ViewTabOptions
{
    public bool Menu { get; set; } = true;
    public bool Sort { get; set; }
    public bool Wrap { get; set; } = true;
    public bool Group { get; set; } = true;
    public bool Headings { get; set; }
    public bool Colorize { get; set; }
    public TabPalette Projects { get; set; } = new();
    public TabPalette Families { get; set; } = new() { Index = 1 };
    internal bool Enabled => Menu || Sort || Wrap || Colorize;
    internal static string FileName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "BotPlus RT", "view-tabs.json");

    internal static ViewTabOptions Load(string? file = null)
    {
        try
        {
            var result = JsonSerializer.Deserialize<ViewTabOptions>(File.ReadAllText(file ?? FileName));
            if (result?.Projects?.Valid() == true && result.Families?.Valid() == true) return result;
        }
        catch (Exception e) { System.Diagnostics.Trace.WriteLine(e.Message); }
        return new();
    }

    internal void Save(string? file = null)
    {
        var path = file ?? FileName;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}

internal sealed class TabPaint
{
    public string Fill { get; set; } = "#245077";
    public string Text { get; set; } = "#FFFFFF";
    public string Match { get; set; } = "";
    public string Kind { get; set; } = "";
    internal static Brush Brush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}

internal sealed class TabScheme
{
    public string Name { get; set; } = "";
    public List<TabPaint> Colors { get; set; } = [];
    internal static TabScheme Create(string name, string text, params string[] fills) =>
        new() { Name = name, Colors = fills.Select(f => new TabPaint { Fill = f, Text = text }).ToList() };
}

internal sealed class TabPalette
{
    public List<TabScheme> Schemes { get; set; } =
    [
        TabScheme.Create("Глубокие тона", "#FFFFFF", "#183466","#755120","#663465","#22593B","#70323D","#235F6B","#514883","#664638"),
        TabScheme.Create("Пастель", "#132536", "#9FD6CF","#C4B4EB","#FFD394","#ABD2FF","#ECB6C4","#AADCAB","#E5DB99","#CAD4E0"),
        TabScheme.Create("Контраст", "#FFFFFF", "#005C99","#903B00","#007254","#79245B","#4C518A","#855800")
    ];
    public int Index { get; set; }
    public bool ByName { get; set; }
    public bool ByKind { get; set; }
    public int Zone { get; set; }
    public int Thickness { get; set; } = 4;
    public int ActiveBorder { get; set; }
    public int OtherBorder { get; set; }
    public string ActiveLine { get; set; } = "#009DE0";
    public string OtherLine { get; set; } = "#747F89";
    public bool Enlarge { get; set; } = true;
    public int Opacity { get; set; } = 60;
    internal TabScheme Scheme => Schemes[Index];

    internal bool Valid()
    {
        static bool Hex(string s) => s is { Length: 7 } && s[0] == '#' && s.Skip(1).All(Uri.IsHexDigit);
        return Index >= 0 && Index < Schemes.Count && Zone is >= 0 and <= 5 && Opacity is >= 0 and <= 100 &&
            Thickness is >= 1 and <= 12 && ActiveBorder is >= 0 and <= 12 && OtherBorder is >= 0 and <= 12 &&
            Hex(ActiveLine) && Hex(OtherLine) && Schemes.All(s => s.Colors.Count > 0 &&
                s.Colors.All(c => Hex(c.Fill) && Hex(c.Text) && c.Match != null && c.Kind != null));
    }

    internal TabPaint? Resolve(int slot, string doc, string kind)
    {
        if (!ByName && !ByKind) return Scheme.Colors.ElementAtOrDefault(slot);
        return Scheme.Colors.FirstOrDefault(c =>
            (!ByName || c.Match.Trim().Length > 0 && doc.Contains(c.Match.Trim(), StringComparison.OrdinalIgnoreCase)) &&
            (!ByKind || c.Kind.Length > 0 && c.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase)));
    }

    internal Thickness Edge(bool active) => Zone switch
    {
        1 => new(Thickness,0,0,0), 2 => new(0,0,0,Thickness), 3 => new(0,Thickness,0,0),
        4 => new(0,0,Thickness,0), 5 => new(Thickness), _ => new(active ? ActiveBorder : OtherBorder)
    };

    internal Brush Line(TabPaint color, bool active) => TabPaint.Brush(Zone == 0 ? active ? ActiveLine : OtherLine : color.Fill);
}
