using System.Windows;
using System.IO;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BotPlus.RT;
using BotPlus.Shared;

internal static class Program
{
    [STAThread] static void Main(string[] args)
    {
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (bool dark in new[] { false, true })
        {
            BotPlusTheme.Override = dark;
            var window = new ScheduleNumberingWindow([new(1,"Комментарии"), new(2,"ADSK_Позиция")], !dark, [new(3,"ADSK_Единица измерения"), new(4,"ADSK_Наименование")])
                { ShowActivated = false, ShowInTaskbar = false };
            window.Show(); window.UpdateLayout();
            var root = (StackPanel)window.Content;
            var combo = root.Children.OfType<ComboBox>().First();
            if (((NumberingParameter)combo.SelectedItem).Id != 2) throw new Exception("Default parameter");
            if (root.Children.OfType<TextBox>().Single().Text != "1") throw new Exception("Initial number");
            if (root.Children.OfType<CheckBox>().Single().IsEnabled == dark) throw new Exception("Selection availability");
            var buttons = root.Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToArray();
            if (buttons.Length != 3 || buttons[0].IsEnabled == dark || !buttons[1].IsDefault || !buttons[2].IsCancel) throw new Exception("Dialog buttons");
            if (window.SortParameter?.Id != 3) throw new Exception("Default sorting parameter");
            if (root.DesiredSize.Width > window.ActualWidth || root.DesiredSize.Height > window.ActualHeight) throw new Exception("Clipped dialog");
            if (args.Length > 0)
            {
                Directory.CreateDirectory(args[0]);
                var image = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                image.Render(window);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
                using var stream = File.Create(Path.Combine(args[0], dark ? "numbering-dark.png" : "numbering-light.png")); encoder.Save(stream);
            }
            window.Close();
        }
        var preferences = new ScheduleNumberingPreferences(9, "Комментарии", null, null, true);
        var path = Path.Combine(Path.GetTempPath(), $"botplus-numbering-{Guid.NewGuid():N}.json");
        try
        {
            preferences.Save(path);
            var loaded = ScheduleNumberingPreferences.Load(path);
            if (loaded != preferences) throw new Exception("Preferences JSON round trip");
            var restored = new ScheduleNumberingWindow([new(1, "Комментарии"), new(2, "ADSK_Позиция")],
                true, [new(3, "ADSK_Единица измерения")], loaded);
            if (restored.Parameter?.Id != 1 || restored.SortParameter != null || !restored.SelectedOnly)
                throw new Exception("Stored parameter, explicit schedule order and selected-only flag");
            restored.Close();
            var unavailable = new ScheduleNumberingWindow([new(1, "Комментарии")], false, preferences: loaded);
            if (unavailable.SelectedOnly || !unavailable.PreferSelectedOnly)
                throw new Exception("Selected-only preference must survive a session without selected rows");
            unavailable.Close();
        }
        finally { File.Delete(path); }
        app.Shutdown(); Console.WriteLine("PASS numbering window and persisted preferences");
    }
}
namespace BotPlus.RT { internal sealed record NumberingSortParameter(long Id, string Name) { public string Label => Name; public override string ToString() => Label; } internal sealed record NumberingParameter(long Id, string Name) { public string Label => Name; public override string ToString() => Label; } }
namespace Autodesk.Revit.UI
{
    public enum UITheme { Light, Dark }
    public static class UIThemeManager { public static UITheme CurrentTheme => UITheme.Light; }
}
