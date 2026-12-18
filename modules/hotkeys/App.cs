using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Interop;
using System.Windows.Threading;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using BotPlus.Shared;

namespace BotPlus.Hotkeys;

public sealed class App : IExternalApplication
{
    UIControlledApplication? applicationForIdle;
    internal static ShortcutRunner? Runner { get; private set; }

    public Result OnStartup(UIControlledApplication application)
    {
        var panel = application.CreateRibbonPanel(CommandCatalog.Tab, CommandCatalog.Panel);
        panel.AddItem(new PushButtonData("BotPlusHotkeysSettings", "Настроить", typeof(App).Assembly.Location,
            typeof(ConfigureCommand).FullName!)
        {
            ToolTip = "Назначить сочетания в русской и английской раскладках командам Revit и BotPlus RT.",
            AvailabilityClassName = typeof(ConfigureAvailable).FullName!
        });
        Runner = new ShortcutRunner();
        applicationForIdle = application;
        application.Idling += OnFirstIdle;
        return Result.Succeeded;
    }

    void OnFirstIdle(object? sender, IdlingEventArgs args)
    {
        if (applicationForIdle is not { } application || application.MainWindowHandle == 0) return;
        Runner?.Initialize(application.MainWindowHandle);
        application.Idling -= OnFirstIdle;
        applicationForIdle = null;
    }

    public Result OnShutdown(UIControlledApplication application)
    {
        application.Idling -= OnFirstIdle;
        Runner?.Dispose();
        Runner = null;
        applicationForIdle = null;
        return Result.Succeeded;
    }
}

public sealed class ConfigureAvailable : IExternalCommandAvailability
{
    public bool IsCommandAvailable(UIApplication applicationData, CategorySet selectedCategories) => true;
}

internal sealed class ShortcutRunner : IExternalEventHandler, IDisposable
{
    readonly ExternalEvent runEvent;
    readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    readonly string file = Path.Combine(Path.GetDirectoryName(BotPlusSettings.FilePath)!, "hotkeys.json");
    ShortcutMatcher matcher = new([]);
    HashSet<string> nativeCommands = [];
    bool hasActiveBindings;
    KeyboardInput? keyboard;
    string? pending;

    internal ShortcutRunner() => runEvent = ExternalEvent.Create(this);

    internal void Initialize(nint mainWindow)
    {
        if (keyboard != null) return;
        keyboard = new KeyboardInput(mainWindow, Queue, () => matcher.Reset());
        try { Activate(Load(out _), CommandCatalog.ReadNative(out _)); }
        catch (Exception error) { Trace.WriteLine(error); }
    }

    internal ShortcutBinding[] Load(out string? warning)
    {
        warning = null;
        try { return ShortcutStore.Load(file); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            warning = $"Не удалось прочитать файл горячих клавиш. При сохранении будет записан новый список. {error.Message}";
            return [];
        }
    }

    internal void Save(IEnumerable<ShortcutBinding> bindings, CommandChoice[] commands)
    {
        var items = bindings.ToArray();
        if (items.Any(binding => binding.Enabled)) keyboard?.Attach();
        try { ShortcutStore.Save(file, items); }
        catch
        {
            if (!hasActiveBindings) keyboard?.Dispose();
            throw;
        }
        Activate(items, commands);
    }

    internal void Activate(ShortcutBinding[] bindings, CommandChoice[] catalog)
    {
        var rules = new AssignmentRules(catalog, CommandCatalog.ReservedKeys());
        var custom = bindings.Where(binding => binding.Enabled).ToArray();
        var takenKeys = custom.Select(binding => binding.Keys).ToHashSet(StringComparer.Ordinal);
        var builtIn = rules.RussianNativeSequences().Where(binding => !takenKeys.Contains(binding.Keys));
        var effective = custom.Concat(builtIn).ToArray();
        bool enabled = effective.Length > 0;
        matcher = new ShortcutMatcher(effective, rules.EnglishSequencesAlreadyAssigned(effective));
        nativeCommands = catalog.Where(item => item.Native && !item.Reserved)
            .Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        if (enabled) keyboard?.Attach();
        else keyboard?.Dispose();
        hasActiveBindings = enabled;
    }

    bool Queue(Shortcut shortcut, bool russian)
    {
        if (!matcher.Match(shortcut, russian, Environment.TickCount64, out string? id)) return false;
        if (id == null) return true;
        if (pending != null) return true;
        pending = id;
        bool accepted = false;
        try { return accepted = runEvent.Raise() == ExternalEventRequest.Accepted; }
        finally { if (!accepted) pending = null; }
    }

    public void Execute(UIApplication app)
    {
        string? command = pending;
        pending = null;
        if (command == null || keyboard?.CanReceive() != true) return;
        try
        {
            var id = RevitCommandId.LookupCommandId(command);
            if (id != null && app.CanPostCommand(id)) app.PostCommand(id);
            else if (nativeCommands.Contains(command))
                dispatcher.BeginInvoke(DispatcherPriority.Background, () => ExecuteNative(command));
        }
        catch (Exception error) { Trace.WriteLine(error); }
    }

    void ExecuteNative(string command)
    {
        // Ribbon commands outside PostableCommand must run after Revit leaves the API event.
        if (keyboard?.CanReceive() != true || !nativeCommands.Contains(command)) return;
        try
        {
            if (UIFrameworkServices.CommandHandlerService.canExecute(command))
                UIFrameworkServices.CommandHandlerService.invokeCommandHandler(command);
        }
        catch (Exception error) { Trace.WriteLine(error); }
    }

    public string GetName() => "BotPlus RT — горячие клавиши";

    public void Dispose()
    {
        keyboard?.Dispose();
        keyboard = null;
        pending = null;
        runEvent.Dispose();
    }
}

[Transaction(TransactionMode.Manual)]
public sealed class ConfigureCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        try
        {
            var app = data.Application;
            var runner = App.Runner ?? throw new InvalidOperationException("Модуль горячих клавиш не загружен.");
            runner.Initialize(app.MainWindowHandle);
            var bindings = runner.Load(out string? warning);
            var commands = CommandCatalog.Read(app, out string? catalogWarning);
            runner.Activate(bindings, commands);
            var dialog = new ShortcutWindow(commands, bindings, warning ?? catalogWarning, CommandCatalog.ReservedKeys(),
                draft => runner.Save(draft, commands));
            new WindowInteropHelper(dialog) { Owner = app.MainWindowHandle };
            return dialog.ShowDialog() == true ? Result.Succeeded : Result.Cancelled;
        }
        catch (Exception error)
        {
            message = error.GetBaseException().Message;
            return Result.Failed;
        }
    }
}
