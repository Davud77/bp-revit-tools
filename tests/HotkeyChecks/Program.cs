using System.IO;
using System.Xml.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BotPlus.Hotkeys;
using BotPlus.Shared;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        Shortcut keys = Parse(" shift + Ctrl + ё ");
        Check(keys.ToString() == "Ctrl+Shift+`" && keys.RussianText == "Ctrl+Shift+Ё", "Modifier or letter normalization failed");
        Check(Parse("Alt+Я") == Parse("Alt+Z"), "Alt placement differs between layouts");
        Check(Parse("Ctrl+Щ") == Parse("Ctrl+O"), "Ctrl placement differs between layouts");
        Check(Parse("ЫД") == Parse("SL"), "Sequence differs between layouts");
        Check(Parse("Ctrl+Fn10") == Parse("Ctrl+F10"), "Revit function-key notation was not imported");
        Check(Shortcut.NativeRussian("MD") == "ЬВ" && Shortcut.NativeRussian("Ctrl+1") == "Ctrl+1", "Native display mapping failed");
        foreach (string input in new[] { "С", "Ctrl+Ctrl+С", "Ctrl+СТ", "Ctrl+С+", "Win+С", "ABCDEF" })
            Check(!Shortcut.TryParse(input, out _), "Invalid combination accepted: " + input);

        CommandChoice[] catalog =
        [
            new("ID_WALL", "Стена", "Архитектура>Строительство", ["WA"], Native: true),
            new("ID_SECTION", "Разрез", "Вид>Создание", [], Native: true),
            new("ID_PROPERTIES", "Свойства", "Вид>Окна", ["PP", "VP", "Ctrl+1"], Native: true),
            new("ID_EDIT_MOVE", "Перенести", "Изменить>Редактирование", ["MV"], Native: true),
            new("ID_RESERVED", "Выбор", "Изменить>Выбор", ["MD"], Native: true, Reserved: true),
            new("ID_AMBIGUOUS_A", "Команда А", "Вид", ["AA"], Native: true),
            new("ID_AMBIGUOUS_B", "Команда Б", "Вид", ["AA"], Native: true)
        ];
        ShortcutBinding[] bindings = [new("Ctrl+Shift+`", "ID_WALL", true), new("Alt+Z", "ID_SECTION", false), new("WA", "ID_WALL", true)];
        var rules = new AssignmentRules(catalog, ["Ctrl+1"]);
        Check(rules.Check("ID_WALL", Parse("ЦФ")) == null, "Matching native shortcut must be addable as a Russian alias");
        Check(rules.Check("ID_SECTION", Parse("WA")) != null, "Native key was stolen from a different command");
        Check(rules.Check("ID_SECTION", Parse("WZ")) != null, "Native sequence prefix was stolen");
        Check(Parse("ЬМ") == Parse("MV") && rules.Check("ID_EDIT_MOVE", Parse("ЬМ")) == null, "Wrong physical mapping for Move");
        Check(rules.Check("ID_SECTION", Parse("Ctrl+1")) != null, "Reserved key was assignable");
        Check(rules.Check("ID_RESERVED", Parse("Ctrl+Shift+Z")) != null, "Reserved command was assignable");

        Check(Parse("Ц ") == Parse("W␣") && Parse("W␣").RussianText == "Ц␣", "Trailing space lost");
        Check(Parse("Ctrl+ ") == Parse("Ctrl+Пробел"), "Modified space lost");
        Check(rules.Check("ID_SECTION", Parse("W␣")) == null && rules.Check("ID_SECTION", Parse("A␣")) != null,
            "Shared space prefix validation failed");
        var stockAliases = rules.RussianNativeSequences();
        ShortcutBinding[] spaced = [new("W␣", "ID_SECTION", true), new("Ctrl+␣", "ID_SECTION", true)];
        var combined = stockAliases.Concat(spaced).ToArray();
        var spaceMatcher = new ShortcutMatcher(combined, rules.EnglishSequencesAlreadyAssigned(combined));
        foreach (bool ru in new[] { true, false })
        {
            Check(!spaceMatcher.Match(Parse(" "), ru, 0, out _), "Unbound space intercepted");
            Check(spaceMatcher.Match(new(ShortcutModifiers.None, "W"), ru, 10, out _) &&
                  spaceMatcher.Match(Parse(" "), ru, 20, out var id) && id == "ID_SECTION", "Space sequence failed");
            Check(spaceMatcher.Match(new(ShortcutModifiers.None, "W"), ru, 30, out _) &&
                  spaceMatcher.Match(new(ShortcutModifiers.None, "A"), ru, 40, out id) && id == "ID_WALL", "Native continuation lost");
        }
        Check(stockAliases.Any(binding => binding is { Keys: "MV", CommandId: "ID_EDIT_MOVE" }), "An empty profile would miss Move");
        Check(!stockAliases.Any(binding => binding.Keys is "MD" or "AA"), "Reserved or ambiguous native key was activated");
        var effective = bindings.Concat(stockAliases.Where(alias => !bindings.Any(binding => alias.Keys == binding.Keys))).ToArray();
        var matcher = new ShortcutMatcher(effective, rules.EnglishSequencesAlreadyAssigned(effective));
        bool Match(string key, bool russian, long time, out string? command) =>
            matcher.Match(new(ShortcutModifiers.None, Shortcut.ToEnglish(key[0]).ToString()), russian, time, out command);
        Check(!Match("W", false, 0, out _), "English native sequence must pass through");
        Check(Match("Ц", true, 100, out var command) && command == null, "Russian prefix did not match");
        Check(Match("Ф", true, 200, out command) && command == "ID_WALL", "Russian sequence did not dispatch");
        Check(Match("Ц", true, 300, out _) && !Match("Ф", true, 3000, out _), "Sequence did not expire");
        Check(!Match("M", false, 3050, out _), "Native English prefix must remain available");
        Check(Match("Ь", true, 3060, out command) && command == null &&
              Match("М", true, 3070, out command) && command == "ID_EDIT_MOVE", "ЬМ did not dispatch Move");
        Check(!matcher.Match(Parse("Alt+Я"), true, 3100, out _), "Disabled shortcut dispatched");
        Check(matcher.Match(keys, false, 3200, out command) && command == "ID_WALL", "Chord did not dispatch");

        string root = Path.Combine(Path.GetTempPath(), $"botplus-hotkeys-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        string profile = Path.Combine(root, "hotkeys.json");
        string xml = Path.Combine(root, "KeyboardShortcuts.xml");
        try
        {
            Check(ShortcutStore.Load(profile).Length == 0, "Missing file must mean no bindings");
            File.WriteAllText(profile, """[{"Keys":"Ctrl+Shift+Ё","CommandId":"ID_WALL","Enabled":true}]""");
            Check(ShortcutStore.Load(profile).Single() == bindings[0], "Previous Cyrillic profile did not migrate");
            ShortcutStore.Save(profile, bindings);
            Check(ShortcutStore.Read(profile).SequenceEqual(bindings), "Shortcut profile round trip failed");
            Reject(() => ShortcutStore.Save(profile, [.. bindings, new("Shift+Ctrl+ё", "ID_SECTION", true)]));
            Reject(() => ShortcutStore.Validate([.. bindings, new("ЦФД", "ID_SECTION", true)]));
            Check(ShortcutStore.Read(profile).SequenceEqual(bindings), "Invalid save changed the existing settings");
            ShortcutExchange.WriteRevitXml(xml, bindings, catalog);
            var (exported, unsupported) = ShortcutExchange.ReadRevitXml(xml);
            Check(unsupported == 0 && exported.SequenceEqual(bindings.Where(binding => binding.Enabled)), "XML round trip failed");
            ShortcutStore.Save(profile, spaced);
            ShortcutExchange.WriteRevitXml(xml, spaced, catalog);
            Check(ShortcutStore.Read(profile).SequenceEqual(spaced) &&
                ShortcutExchange.ReadRevitXml(xml).Bindings.SequenceEqual(spaced), "Space exchange failed");
            ShortcutStore.Save(profile, []);
            Check(ShortcutStore.Load(profile).Length == 0, "Deleting all bindings was not saved");
        }
        finally
        {
            File.Delete(profile);
            File.Delete(xml);
            Directory.Delete(root);
        }

        if (args.Length > 1)
        {
            var (imported, unsupported) = ShortcutExchange.ReadRevitXml(args[1]);
            Check(imported.Length > 150 && imported.Any(item => item.CommandId == "ID_BUTTON_SELECT" && item.Keys == "MD"),
                "Native Revit XML did not import");
            var actualCatalog = XDocument.Load(args[1]).Root!.Elements("ShortcutItem").Select(item => new CommandChoice(
                (string)item.Attribute("CommandId")!, (string?)item.Attribute("CommandName") ?? "", "",
                ((string?)item.Attribute("Shortcuts") ?? "").Split('#', StringSplitOptions.RemoveEmptyEntries), Native: true)).ToArray();
            var actualRules = new AssignmentRules(actualCatalog, []);
            var actualAliases = actualRules.RussianNativeSequences();
            Check(actualRules.Check("ID_EDIT_MOVE", Parse("D␣")) == null, "Real D prefix was rejected");
            var withSpace = actualAliases.Append(new ShortcutBinding("D␣", "ID_EDIT_MOVE", true)).ToArray();
            var realMatcher = new ShortcutMatcher(withSpace, actualRules.EnglishSequencesAlreadyAssigned(withSpace));
            foreach (var binding in withSpace.Where(item => item.Keys.StartsWith('D')))
            {
                string? dispatched = null;
                foreach (char symbol in binding.Keys)
                    Check(realMatcher.Match(new(ShortcutModifiers.None, symbol.ToString()), false, 100, out dispatched), "D prefix lost");
                Check(dispatched == binding.CommandId, "Wrong command for " + binding.Keys);
            }
            var emptyProfile = new ShortcutMatcher(actualAliases, actualRules.EnglishSequencesAlreadyAssigned(actualAliases));
            Check(emptyProfile.Match(new(ShortcutModifiers.None, Shortcut.ToEnglish('Ь').ToString()), true, 100, out var move) &&
                  move == null &&
                  emptyProfile.Match(new(ShortcutModifiers.None, Shortcut.ToEnglish('М').ToString()), true, 200, out move) &&
                  move == "ID_EDIT_MOVE", "Move failed against the real Revit catalog with no custom bindings");
            Console.WriteLine($"PASS actual Revit XML: {imported.Length} assignments, {unsupported} unsupported");
        }

        BotPlusTheme.Override = false;
        ShortcutBinding[]? saved = null;
        var window = new ShortcutWindow(catalog, bindings, null, ["Ctrl+1"], draft => saved = draft.ToArray());
        window.Loaded += (_, _) => window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            var grid = Controls<DataGrid>(window).Single();
            Check(grid.Columns.Count == 4 && grid.Items.Count == catalog.Length, "Command grid was incomplete");
            var search = Controls<TextBox>(window).Single(field => System.Windows.Automation.AutomationProperties.GetName(field).StartsWith("Поиск"));
            var entry = Controls<TextBox>(window).Single(field => System.Windows.Automation.AutomationProperties.GetName(field) == "Новое сочетание");
            search.Text = "ЬВ";
            Check(grid.Items.Count == 1, "Search by Russian keyboard equivalent failed");
            search.Text = "Разрез";
            Check(grid.Items.Count == 1, "Search by Russian command name failed");
            Controls<Button>(window).Single(button => Equals(button.Content, "Записать")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            foreach (var key in new[] { System.Windows.Input.Key.D, System.Windows.Input.Key.Space, System.Windows.Input.Key.Enter })
                entry.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(entry), 0, key) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
            Check(Parse(entry.Text) == Parse("D␣"), "Recorder lost Space");
            Controls<Button>(window).Single(button => Equals(button.Content, "Назначить")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            entry.Text = "Ctrl+Shift+Х";
            Controls<Button>(window).Single(button => Equals(button.Content, "Назначить")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            search.Clear();
            window.UpdateLayout();
            if (args.Length > 0) Render(window, args[0]);
            search.Text = "Перенести";
            entry.Text = "ЬМ";
            Controls<Button>(window).Single(button => Equals(button.Content, "Сохранить")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        Check(window.ShowDialog() == true && saved?.Any(binding => binding.Keys == "Ctrl+Shift+[" && binding.CommandId == "ID_SECTION") == true &&
              saved.Any(binding => binding.Keys == "D␣" && binding.CommandId == "ID_SECTION") &&
              saved.Any(binding => binding.Keys == "MV" && binding.CommandId == "ID_EDIT_MOVE"),
            "Assign and save did not use the selected row");
        Console.WriteLine("PASS bilingual matching, conflicts, migration, exchange and editor");
    }

    static Shortcut Parse(string text) =>
        Shortcut.TryParse(text, out var shortcut) ? shortcut : throw new Exception("Failed to parse " + text);

    static void Check(bool passed, string message)
    {
        if (!passed) throw new Exception(message);
    }

    static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Conflicting assignment was accepted");
    }

    static IEnumerable<T> Controls<T>(DependencyObject element) where T : DependencyObject
    {
        if (element is T match) yield return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            foreach (var child in Controls<T>(VisualTreeHelper.GetChild(element, i)))
                yield return child;
    }

    static void Render(Window window, string directory)
    {
        Directory.CreateDirectory(directory);
        var content = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(directory, "editor.png"));
        encoder.Save(stream);
    }
}
