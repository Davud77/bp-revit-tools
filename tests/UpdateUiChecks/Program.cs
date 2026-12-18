global using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BotPlus.RT;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        var output = Path.GetFullPath(args.FirstOrDefault() ?? "Выходные данные/Проверки/Обновления"); Directory.CreateDirectory(output);
        UpdateSession.LogPath = Path.Combine(output, "ui-checks.log");
        if (UpdateSession.Display(new Version(1, 6, 1)) != "1.6.1") throw new Exception("Patch version hidden");
        if (UpdateSession.Normalize(new Version(1, 6, 0, 7)) != new Version(1, 6, 0)) throw new Exception("Revision comparison");
        using var http = new HttpClient(new Failure());
        UpdateSession.Latest = new(new Version(1, 7, 0), "BotPlus.RT-1.7-Setup.exe", new Uri("https://github.com"), 100, "", "");
        try { UpdateSession.Check(http, CancellationToken.None).GetAwaiter().GetResult(); throw new Exception("Failure swallowed"); }
        catch (HttpRequestException) { }
        if (UpdateSession.Error == null || UpdateSession.Latest.Version != new Version(1, 7, 0)) throw new Exception("Network failure lost previous successful result");
        UpdateSession.Error = null; UpdateSession.CheckedAt = DateTime.Now;
        Render("available", output, "Доступно обновление");
        CheckDownload();
        UpdateSession.Latest = UpdateSession.Latest with { Version = UpdateSession.Current };
        Render("current", output, "Установлена актуальная версия");
        UpdateSession.Latest = null; UpdateSession.Error = "Нет соединения с GitHub";
        Render("offline", output, "Не удалось проверить обновления");
        RenderSettings(output); CheckSettings(output);
        Console.WriteLine("PASS patch version, failed check preserves cached release, three window states rendered without clipped buttons");
    }
    static void CheckDownload()
    {
        string outputRoot = BotPlus.Shared.OutputPaths.Root;
        if (!Path.IsPathFullyQualified(outputRoot) || Path.GetFileName(outputRoot) != "BotPlus")
            throw new Exception("BotPlus output root was not resolved in Windows Downloads");
        if (BotPlus.Shared.OutputPaths.ProjectName(" . ") != "Проект" ||
            BotPlus.Shared.OutputPaths.ProjectName("Дом: секция/1") != "Дом_ секция_1")
            throw new Exception("Project titles must be safe as part of an output file name");
        byte[] bytes = "installer fixture"u8.ToArray();
        var release = UpdateSession.Latest! with { Size = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)) };
        UpdateSession.Latest = release;
        var folder = Directory.CreateTempSubdirectory("BotPlusDownloadsCheck-").FullName;
        string expected = Path.Combine(folder, release.Name);
        string? notified = null;
        var frame = new DispatcherFrame();
        using var http = new HttpClient(new DownloadFixture(bytes));
        var window = new UpdateWindow(http, () => folder, (_, path) =>
        {
            notified = path;
            frame.Continue = false;
        });
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        timer.Tick += (_, _) => frame.Continue = false;
        try
        {
            var content = (FrameworkElement)window.Content;
            content.Measure(new Size(700, 500)); content.Arrange(new Rect(0, 0, 700, 500)); content.UpdateLayout();
            var buttons = Descendants(content).OfType<Button>().ToArray();
            var show = buttons.Single(b => Equals(b.Content, "Показать установщик"));
            if (show.IsEnabled) throw new Exception("Installer is visible before download");
            var download = buttons.Single(b => Equals(b.Content, "Скачать обновление"));
            window.Dispatcher.BeginInvoke(new Action(() => download.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent))));
            timer.Start();
            Dispatcher.PushFrame(frame);
            if (notified != expected || !ReleaseClient.Verify(expected, release) || !show.IsEnabled)
                throw new Exception("Reminder was not shown after the verified download became available");
            if (!Descendants(content).OfType<TextBlock>().Any(text => text.Text.Contains("Установщик скачан. Сохраните модели и закройте Revit.")))
                throw new Exception("Download completion omitted the close-Revit reminder");
            Console.WriteLine("PASS Windows Downloads path, close-Revit reminder and Reveal button after verified download");
        }
        finally
        {
            timer.Stop();
            window.Close();
            File.Delete(expected);
            Directory.Delete(folder);
        }
    }
    static void CheckSettings(string output)
    {
        var file = Path.Combine(output, "settings-check.json"); if (File.Exists(file)) File.Delete(file);
        BotPlus.Shared.BotPlusSettings.Load(file);
        if (BotPlus.Shared.BotPlusSettings.ThemeMode != "follow" || BotPlus.Shared.BotPlusSettings.HiddenPanels.Count != 0) throw new Exception("Defaults must follow Revit with every panel visible");
        BotPlus.Shared.BotPlusSettings.Save("dark", ["ОВ", "Настройки", "Марки"], file);
        BotPlus.Shared.BotPlusSettings.Load(file);
        if (BotPlus.Shared.BotPlusSettings.ThemeMode != "dark" || !BotPlus.Shared.BotPlusSettings.HiddenPanels.SetEquals(["ОВ", "Марки"])) throw new Exception("Settings round trip lost data or hid the Settings panel");
        File.WriteAllText(file, "{broken"); BotPlus.Shared.BotPlusSettings.Load(file);
        if (BotPlus.Shared.BotPlusSettings.ThemeMode != "follow") throw new Exception("Broken settings file must fall back to defaults");
        File.Delete(file);
    }
    static void RenderSettings(string output)
    {
        foreach (var dark in new[] { false, true })
        {
            BotPlus.Shared.BotPlusTheme.Override = dark;
            var window = new SettingsWindow(); var content = (FrameworkElement)window.Content;
            content.Measure(new Size(520, 400)); content.Arrange(new Rect(0, 0, 520, 400)); content.UpdateLayout();
            var bitmap = new RenderTargetBitmap(520, 400, 96, 96, PixelFormats.Pbgra32);
            var back = new Border { Width = 520, Height = 400, Background = window.Background, Child = null }; back.Measure(new Size(520, 400)); back.Arrange(new Rect(0, 0, 520, 400)); bitmap.Render(back); bitmap.Render(content);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(output, "settings-" + (dark ? "dark" : "light") + ".png")); encoder.Save(stream);
            if (dark)
            {
                var tabs=((DockPanel)content).Children.OfType<TabControl>().Single();
                tabs.SelectedIndex=2;
                var page=(ViewTabSettings)((TabItem)tabs.Items[2]).Content;
                var inner=page.Children.OfType<TabControl>().Single();
                for(int i=0;i<2;i++)
                {
                    inner.SelectedIndex=i;
                    void Layout()
                    {
                        content.Measure(new Size(710,790));content.Arrange(new Rect(0,0,710,790));content.UpdateLayout();
                    }
                    Layout();
                    foreach(var checkbox in Descendants(inner).OfType<CheckBox>().ToList())
                    {
                        if (!checkbox.IsEnabled || checkbox.Content is "Сортировка по всплывающей подсказке" or "По названию документа" or "По типу вида" or "Заголовки документов")continue;
                        checkbox.IsChecked=true;
                        checkbox.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    }
                    Layout();
                    var shot=new RenderTargetBitmap(710,790,96,96,PixelFormats.Pbgra32);
                    var background=new Border{Width=710,Height=790,Background=window.Background};
                    background.Measure(new Size(710,790));background.Arrange(new Rect(0,0,710,790));
                    shot.Render(background);shot.Render(content);
                    var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(shot));
                    using var file=File.Create(Path.Combine(output,"tabs-settings-"+i+".png"));png.Save(file);
                }
            }
            window.Close();
        }
        BotPlus.Shared.BotPlusTheme.Override = null;
    }
    static void Render(string name, string output, string expected)
    {
        var window = new UpdateWindow(); var content = (FrameworkElement)window.Content;
        content.Measure(new Size(700, 500)); content.Arrange(new Rect(0, 0, 700, 500)); content.UpdateLayout();
        var elements = Descendants(content).ToArray();
        if (!elements.OfType<TextBlock>().Any(t => t.Text.Contains(expected))) throw new Exception("Missing status: " + expected);
        if (!elements.OfType<TextBlock>().Any(t => t.Text == "1.6.1")) throw new Exception("Missing installed version");
        foreach (var button in elements.OfType<Button>().Where(b => b.Content is string))
        {
            var bounds = button.TransformToAncestor(content).TransformBounds(new Rect(button.RenderSize));
            if (bounds.Right > 701 || bounds.Bottom > 501 || button.ActualWidth + button.Margin.Left + button.Margin.Right < button.DesiredSize.Width - 1) throw new Exception("Clipped action: " + button.Content);
        }
        var bitmap = new RenderTargetBitmap(700, 500, 96, 96, PixelFormats.Pbgra32); bitmap.Render(content);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(output, name + ".png")); encoder.Save(stream); window.Close();
    }
    static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); yield return child; foreach (var descendant in Descendants(child)) yield return descendant; }
    }
    sealed class Failure : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)); }
    sealed class DownloadFixture(byte[] bytes) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }); }
}
namespace BotPlus.RT { public sealed class Application { } }
