using System.Text.Json;

namespace HeatLossViewer.Mep;

/// <summary>
/// Изоляция труб одной строки окна: система (пусто — все системы) и ADSK_Наименование трубы.
/// <see cref="InsulationType"/> = null — изоляция этой строкой не управляется.
/// </summary>
public sealed class InsulationRule
{
    public string System { get; set; } = "";
    public string Name { get; set; } = "";
    public string? InsulationType { get; set; }
    public double ThicknessMm { get; set; } = InsulationPolicy.DefaultThicknessMm;
    /// <summary>ADSK_Наименование элемента изоляции; «{Ø}» — диаметр изолируемой трубы. Пусто — не заполнять.</summary>
    public string NameTemplate { get; set; } = InsulationPolicy.DefaultNameTemplate;
}

[Flags]
public enum InsulationCategories
{
    None = 0,
    Pipes = 1,
    Fittings = 2,
    Accessories = 4
}

/// <summary>Настройки изоляции проекта.</summary>
public sealed class InsulationSettings
{
    public int Version { get; set; } = 2;
    /// <summary>Строить и обновлять изоляцию новых и изменённых труб автоматически.</summary>
    public bool Auto { get; set; } = true;
    public InsulationCategories Categories { get; set; } = InsulationCategories.Pipes | InsulationCategories.Fittings;
    public bool PreserveManualRemovals { get; set; }
    public List<InsulationRule> Rules { get; set; } = [];

    public bool IsEmpty => !Rules.Any(r => r.InsulationType != null);

    /// <summary>Правило системы, иначе правило «Все системы»; строка без типа изоляции ничего не задаёт.</summary>
    public InsulationRule? Resolve(string? system, string name)
    {
        InsulationRule? Find(string s) => Rules.FirstOrDefault(r => r.InsulationType != null && Same(r.System, s) && Same(r.Name, name));
        return Find(string.IsNullOrEmpty(system) ? InsulationPolicy.Unassigned : system) ?? Find("");
    }

    public InsulationRule? Get(string system, string name) => Rules.FirstOrDefault(r => Same(r.System, system) && Same(r.Name, name));

    /// <summary>Записать строку; без типа изоляции строка удаляется.</summary>
    public void Put(string system, string name, string? type, double thicknessMm, string nameTemplate = InsulationPolicy.DefaultNameTemplate)
    {
        Rules.RemoveAll(r => Same(r.System, system) && Same(r.Name, name));
        if (type is { Length: > 0 }) Rules.Add(new InsulationRule { System = system.Trim(), Name = name.Trim(), InsulationType = type, ThicknessMm = thicknessMm, NameTemplate = (nameTemplate ?? "").Trim() });
    }

    public void Validate()
    {
        foreach (var r in Rules.Where(r => r.InsulationType != null))
            if (InsulationPolicy.ThicknessError(r.ThicknessMm) is { } error)
                throw new InvalidOperationException($"{(r.System.Length == 0 ? InsulationPolicy.AllSystemsLabel : r.System)}, «{r.Name}»: {error}");
    }

    public InsulationSettings Clone() => FromJson(ToJson());

    public string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    public static InsulationSettings FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new InsulationSettings();
        try
        {
            var settings = JsonSerializer.Deserialize<InsulationSettings>(json) ?? new InsulationSettings();
            using var source = JsonDocument.Parse(json);
            if (source.RootElement.ValueKind == JsonValueKind.Object &&
                (!source.RootElement.TryGetProperty(nameof(Version), out _) || settings.Version == 1))
            {
                settings.Categories = InsulationCategories.Pipes;
                if (!source.RootElement.TryGetProperty("Fittings", out var fittings) || fittings.ValueKind != JsonValueKind.False)
                    settings.Categories |= InsulationCategories.Fittings | InsulationCategories.Accessories;
                settings.Version = 2;
            }
            return settings;
        }
        catch (JsonException) { throw new InvalidOperationException("Повреждены настройки изоляции проекта."); }
    }

    static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.CurrentCultureIgnoreCase);
}

public enum InsulationAction { None, Create, Update, Keep }

public static class InsulationPolicy
{
    internal static bool MatchesRecordedHost(string host, string? recordedHost) =>
        string.Equals(host, recordedHost, StringComparison.Ordinal);

    public const double DefaultThicknessMm = 13;
    public const string DiameterToken = "{Ø}";
    public const string DefaultNameTemplate = "Трубная изоляция для ø" + DiameterToken;

    /// <summary>Наименование изоляции по шаблону строки: «{Ø}» заменяется диаметром трубы. Пустой шаблон — null (не заполнять).</summary>
    public static string? InsulationName(string? template, double diameterMm)
    {
        if (string.IsNullOrWhiteSpace(template)) return null;
        string d = diameterMm > 0 ? Math.Round(diameterMm, 1).ToString("0.#", System.Globalization.CultureInfo.CurrentCulture) : "";
        return template.Replace(DiameterToken, d).Trim();
    }
    public const string Unassigned = "Без системы";
    public const string AllSystemsLabel = "Все системы";
    public const string NoInsulation = "— не задано";
    /// <summary>Отмечено несколько систем с разными правилами строки; без правки строка их не меняет.</summary>
    public const string Mixed = "— разные";

    public static string? ThicknessError(double mm) =>
        !double.IsFinite(mm) || mm <= 0 ? "толщина изоляции должна быть больше нуля"
        : mm > 300 ? "толщина изоляции больше 300 мм" : null;

    /// <summary>Что сделать с изоляцией элемента: построить, изменить тип или толщину, оставить.</summary>
    public static InsulationAction Decide(InsulationRule? rule, string? currentType, double? currentMm)
    {
        if (rule?.InsulationType is null) return InsulationAction.None;
        if (currentType is null) return InsulationAction.Create;
        bool sameType = string.Equals(currentType, rule.InsulationType, StringComparison.CurrentCultureIgnoreCase);
        return sameType && currentMm is { } mm && Math.Abs(mm - rule.ThicknessMm) < 0.05 ? InsulationAction.Keep : InsulationAction.Update;
    }

    /// <summary>Диапазон диаметров строки: «15», «15–50».</summary>
    public static string Sizes(IEnumerable<double> mm)
    {
        var list = mm.Where(d => d > 0).Select(d => Math.Round(d, 1)).Distinct().Order().ToList();
        string F(double d) => d.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture);
        return list.Count switch { 0 => "", 1 => F(list[0]), _ => F(list[0]) + "–" + F(list[^1]) };
    }

    public static bool TryParseThickness(string? text, out double mm) =>
        double.TryParse((text ?? "").Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out mm) && ThicknessError(mm) is null;
}

/// <summary>Трубы проекта одной строки окна: наименование, количество, диаметры, сколько уже изолировано.</summary>
public sealed record PipeGroup(string Name, int Count, string Sizes, int Insulated);

/// <summary>Данные проекта для окна изоляции (в проверках — подставные).</summary>
public interface IInsulationModel
{
    IReadOnlyList<string> Systems();
    /// <summary>Трубы отмеченных систем, сгруппированные по ADSK_Наименование; «» среди систем — все трубы проекта.</summary>
    IReadOnlyList<PipeGroup> Pipes(IReadOnlyCollection<string> systems);
    IReadOnlyList<string> InsulationTypes();
}

internal sealed class InsulationSelection(IEnumerable<(string System, string Name)> rows, InsulationCategories categories, IReadOnlyCollection<string>? wholeSystems = null)
{
    internal InsulationCategories Categories { get; } = categories;
    readonly Dictionary<string, HashSet<string>> selected = rows
        .GroupBy(r => r.System, StringComparer.CurrentCultureIgnoreCase)
        .ToDictionary(g => g.Key, g => g.Select(r => r.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase),
            StringComparer.CurrentCultureIgnoreCase);

    internal bool BySystem => wholeSystems != null;
    internal bool AllSystems => wholeSystems?.Contains("") == true;
    internal bool MatchesSystem(string? system) => AllSystems ||
        wholeSystems?.Contains(system ?? InsulationPolicy.Unassigned, StringComparer.CurrentCultureIgnoreCase) == true;

    internal bool Matches(string? system, string name) => BySystem ? MatchesSystem(system) :
        selected.TryGetValue(system ?? InsulationPolicy.Unassigned, out var names) && names.Contains(name);
}

internal sealed class InsulationDefaults
{
    // Only numeric branch suffixes share defaults. В11 and В1 are distinct.
    internal static string ProfileSystem(string system) =>
        System.Text.RegularExpressions.Regex.Replace(system, @"(?<=[0-9])(?:\.[0-9]+)+$", "");

    internal const string Cold = "ADSK_Водопровод_В1";
    internal const string ReturnWater = "ADSK_Водопровод_Т4";
    internal const string Hot = "ADSK_Водопровод_Т3";
    const string Prefix = "ADSK_Трубки теплоизоляционные";
    public string BulkType { get; set; } = "ADSK_Гофра защитная красная";
    public double Thickness { get; set; } = 13;
    public InsulationSettings Values { get; set; } = new() { Auto = false, PreserveManualRemovals = false };

    internal static string FileName => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BotPlus.RT", "InsulationDefaults.json");

    internal static InsulationDefaults Read(IReadOnlyList<string> types, string path)
    {
        if (!System.IO.File.Exists(path)) return Factory(types);
        var data = JsonSerializer.Deserialize<InsulationDefaults>(System.IO.File.ReadAllText(path));
        if (data?.Values?.Rules == null || InsulationPolicy.ThicknessError(data.Thickness) != null)
            throw new InvalidOperationException("Некорректные настройки изоляции.");
        // Upgrade profiles saved before per-system defaults without replacing user edits.
        var factory = Factory(types);
        foreach (var rule in factory.Values.Rules.Where(r => r.System.Length > 0))
            if (data.Find(rule.System, rule.Name) == null) data.Values.Rules.Add(rule);
        foreach (var rule in data.Values.Rules.Where(r => r.InsulationType == Prefix))
            rule.InsulationType = factory.Values.Rules[0].InsulationType;
        data.Values.Validate();
        return data;
    }

    internal void Save(string path)
    {
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            System.IO.File.WriteAllText(temp, JsonSerializer.Serialize(this));
            System.IO.File.Move(temp, path, true);
        }
        finally { System.IO.File.Delete(temp); }
    }

    internal static InsulationDefaults Factory(IReadOnlyList<string> types)
    {
        var data = new InsulationDefaults();
        const string prefix = Prefix;
        var matches = types.Where(t => t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
        string type = matches.FirstOrDefault(t => t.Equals(prefix, StringComparison.OrdinalIgnoreCase))
            ?? (matches.Count == 1 ? matches[0] : prefix);
        void Add(string pipe, int mm, string product) =>
            data.Values.Put("", "Труба " + pipe, type, mm, "Трубная изоляция Thermaflex " + product);
        Add("из сшитого полиэтилена ø16х2,2", 6, "ThermaCompact IS 16х6 мм");
        Add("из сшитого полиэтилена ø20х2,8", 6, "ThermaCompact IS 20х6 мм");
        Add("полиэтиленовая напорная ПЭ100 SDR17 ø110х6,6", 13, "ThermaEco (J-114)");
        foreach (int dn in new[] { 15, 25, 32, 40, 65 })
            data.Values.Rules.Add(new() { Name = $"Труба стальная водогазопроводная оцинкованная DN {dn}" });
        const string steel = "стальная электросварная прямошовная ø";
        Add(steel + "108х4", 13, "ThermaEco (J-108)");
        Add(steel + "57х3,5", 9, "ThermaEco (E-60)");
        Add(steel + "76х3,5", 9, "ThermaEco (E-76)");
        Add(steel + "89х3,5", 9, "ThermaEco (E-89)");

        const string galvanized = "стальная водогазопроводная оцинкованная DN ";
        void Group(string system, string family, params (string Size, int Mm, int Bore)[] sizes)
        {
            foreach (var (size, mm, bore) in sizes)
            {
                // The two galvanized 9 mm products use "9" rather than "09" in ADSK_Наименование.
                string code = system == Hot && family == galvanized ? mm.ToString() : mm.ToString("00");
                data.Values.Put(system, "Труба " + family + size, type, mm, $"Трубная изоляция Thermaflex ThermaEco ({code}-{bore})");
            }
        }
        const string pex = "из сшитого полиэтилена ø";
        Group(Cold, pex, ("16х2,2",6,18), ("20х2,8",6,22), ("25х3,5",6,28), ("32х4,4",6,35));
        Group(Cold, "полипропиленовая PN10 ø",
            ("110х10",13,114), ("20х1,9",6,22), ("25х2,3",6,28), ("32х3",6,35), ("40х3,7",9,42),
            ("50х4,6",9,54), ("63х5,8",9,63), ("75х6,9",9,76), ("90х8,2",13,89));
        Group(Cold, "полиэтиленовая напорная ПЭ100 SDR17 ø",
            ("110х6,6",13,114), ("63х3,8",9,63), ("75х4,5",9,76), ("90х5,4",13,89));
        Group(Cold, galvanized, ("100",13,108), ("125",13,133), ("15",6,22), ("150",13,159), ("20",6,28),
            ("25",6,35), ("32",9,42), ("40",9,48), ("50",9,60), ("65",9,76), ("80",13,89));
        Group(Cold, steel, ("108х4",13,108), ("133х4",13,133), ("159х4,5",13,159),
            ("57х3,5",9,60), ("76х3,5",9,76), ("89х3,5",13,89));
        Group(Hot, pex, ("16х2,2",9,18), ("20х2,8",9,22), ("25х3,5",9,28), ("32х4,4",9,35));
        Group(Hot, "полипропиленовая PN20 ø",
            ("110х18,4",20,114), ("20х3,4",9,22), ("25х4,2",9,28), ("32х5,4",13,35), ("40х6,7",20,42),
            ("50х8,4",20,54), ("63х10,5",20,63), ("75х12,5",20,76), ("90х15",20,89));
        Group(Hot, galvanized, ("100",20,108), ("125",20,133), ("15",9,22), ("150",20,159), ("20",9,28),
            ("25",13,35), ("32",20,42), ("40",20,48), ("50",20,60), ("65",20,76), ("80",20,89));
        Group(Hot, steel, ("108х4",20,108), ("133х4",20,133), ("159х4,5",20,159),
            ("57х3,5",20,60), ("76х3,5",20,76), ("89х3,5",20,89));
        return data;
    }

    // Inherit live defaults only. Project rules and explicit Т4 overrides remain independent.
    internal static IEnumerable<string> Profiles(string system)
    {
        string profile = ProfileSystem(system);
        yield return profile;
        if (profile.Equals(ReturnWater, StringComparison.OrdinalIgnoreCase)) yield return Hot;
    }

    internal InsulationRule? Find(string system, string name)
    {
        string key = Key(name);
        foreach (var profile in Profiles(system))
        {
            var match = Values.Rules.FirstOrDefault(r => string.Equals(r.System, profile, StringComparison.OrdinalIgnoreCase) && Key(r.Name) == key);
            if (match != null) return match;
        }
        return null;
    }

    internal static string Key(string name) => string.Concat(name.ToLowerInvariant().Where(c => !char.IsWhiteSpace(c)))
        .Replace('×', 'х').Replace('x', 'х').Replace('⌀', 'ø').Replace('∅', 'ø').Replace('.', ',');
}
