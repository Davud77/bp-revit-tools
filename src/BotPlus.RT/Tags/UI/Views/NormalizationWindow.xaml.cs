using System.Windows;
using System.IO;
using System.Globalization;
using System.Text.Json;
using BotPlus.RT.Tags.Core.Services;

namespace BotPlus.RT.Tags.UI.Views;

internal enum NormalizationScope { Selection, ActiveView, BrowserViews }

internal sealed record NormalizationOptions
{
    public bool Shelves { get; init; } = true;
    public bool Elbows { get; init; } = true;
    public bool Shorten { get; init; } = true;
    public bool Crossings { get; init; } = true;
    public bool Clear { get; init; } = true;
    public double MinMm { get; init; } = 8;
    public double MaxMm { get; init; } = 15;

    internal static NormalizationOptions Load(string path)
    {
        try
        {
            var value = JsonSerializer.Deserialize<NormalizationOptions>(File.ReadAllText(path));
            if (value != null && value.MinMm > 0 && value.MaxMm >= value.MinMm &&
                double.IsFinite(value.MaxMm)) return value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    internal void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

internal partial class NormalizationWindow : Window
{
    private sealed record Choice(NormalizationScope Scope, string Label);
    internal NormalizationScope SelectedScope => ((Choice)Scope.SelectedItem).Scope;

    internal bool ClearHighlight => ClearRed.IsChecked == true;
    private bool HasAction => ResizeShelves || AlignElbows || ShortenLeaders || ResolveCrossings || ClearHighlight;
    internal bool ResizeShelves => FitShelf.IsChecked == true;
    internal bool ShortenLeaders => Shorten.IsChecked == true;
    internal bool ResolveCrossings => AvoidCrossings.IsChecked == true;
    internal bool AlignElbows => FixElbows.IsChecked == true;

    private readonly string _path;
    internal double MinMm { get; private set; }
    internal double MaxMm { get; private set; }

    internal NormalizationWindow(string view, int selectedTags, int selectedViews, bool fromSheet=false, string? settingsPath=null, bool allowActive=true)
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height * 0.94;
        _path = settingsPath ?? Path.ChangeExtension(ProfileSerializer.GetDefaultStorePath(), "normalization.json");
        var options = NormalizationOptions.Load(_path);
        FitShelf.IsChecked = options.Shelves;
        FixElbows.IsChecked = options.Elbows;
        Shorten.IsChecked = options.Shorten;
        AvoidCrossings.IsChecked = options.Crossings;
        ClearRed.IsChecked = options.Clear;
        MinMm = options.MinMm;
        MaxMm = options.MaxMm;
        Minimum.Text = MinMm.ToString(CultureInfo.CurrentCulture);
        Maximum.Text = MaxMm.ToString(CultureInfo.CurrentCulture);
        BotPlus.Shared.BotPlusTheme.Apply(this);
        if (selectedViews > 0)
            Scope.Items.Add(new Choice(NormalizationScope.BrowserViews, fromSheet ? $"Выбранные видовые экраны ({selectedViews})" : $"Виды из диспетчера проекта ({selectedViews})"));
        if (!fromSheet && allowActive && selectedTags > 0)
            Scope.Items.Add(new Choice(NormalizationScope.Selection, $"Выделенные марки ({selectedTags})"));
        if (!fromSheet && allowActive) Scope.Items.Add(new Choice(NormalizationScope.ActiveView, $"Весь активный вид · {view}"));
        Scope.SelectedIndex = 0;
        void Refresh(object sender, RoutedEventArgs args) => ValidateOptions();
        Minimum.TextChanged += Refresh;
        Maximum.TextChanged += Refresh;
        ValidateOptions();
        ClearRed.Checked += Refresh;
        ClearRed.Unchecked += Refresh;
        Shorten.Checked += Refresh;
        Shorten.Unchecked += Refresh;
        AvoidCrossings.Checked += Refresh;
        AvoidCrossings.Unchecked += Refresh;
        FitShelf.Checked += Refresh;
        FitShelf.Unchecked += Refresh;
        FixElbows.Checked += Refresh;
        FixElbows.Unchecked += Refresh;
    }

    private void ValidateOptions()
    {
        static bool Read(string text, out double value) =>
            double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out value) && double.IsFinite(value) && value > 0;
        var valid = false;
        if (Read(Minimum.Text, out var min) && Read(Maximum.Text, out var max) && min <= max)
        {
            MinMm = min;
            MaxMm = max;
            valid = true;
        }
        RangeError.Visibility = ShortenLeaders && !valid ? Visibility.Visible : Visibility.Collapsed;
        RunButton.IsEnabled = HasAction && (!ShortenLeaders || valid) && Scope.SelectedIndex >= 0;
    }

    internal void SaveOptions() => new NormalizationOptions
    {
        Shelves = ResizeShelves, Elbows = AlignElbows, Shorten = ShortenLeaders,
        Crossings = ResolveCrossings, Clear = ClearHighlight, MinMm = MinMm, MaxMm = MaxMm
    }.Save(_path);

    private void RunClick(object sender, RoutedEventArgs e)
    {
        if (!RunButton.IsEnabled) return;
        try { SaveOptions(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Не удалось запомнить настройки. " + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        DialogResult = true;
    }
}
