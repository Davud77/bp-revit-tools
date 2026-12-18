using System.Windows.Input;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using Autodesk.Windows;
using RibbonButton = Autodesk.Windows.RibbonButton;
using TaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace BotPlus.Eom;

internal static class RoomLightingContext
{
    const string PanelId = "BotPlusEom.RoomLighting";
    static ExternalEvent? run;
    static long nextSync;

    internal static void Attach(UIControlledApplication app)
    {
        run = ExternalEvent.Create(new Handler());
        nextSync = 0;
        app.Idling += OnIdling;
    }

    internal static void Detach(UIControlledApplication app)
    {
        app.Idling -= OnIdling;
        try { Sync(false); }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine(error); }
        run?.Dispose();
        run = null;
    }

    static Room? SelectedRoom(UIDocument? ui)
    {
        if (ui == null) return null;
        var ids = ui.Selection.GetElementIds();
        return ids.Count == 1 && ui.Document.GetElement(ids.First()) is Room { Area: > 0 } room ? room : null;
    }

    static void OnIdling(object? sender, IdlingEventArgs args)
    {
        var now = Environment.TickCount64;
        if (now < nextSync) return;
        nextSync = now + 250;
        try { Sync(SelectedRoom((sender as UIApplication)?.ActiveUIDocument) != null); }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine(error); }
    }

    static bool IsRoomTab(RibbonTab tab) => tab.IsVisible &&
        (tab.Id?.Contains("Room", StringComparison.OrdinalIgnoreCase) == true ||
         tab.Title?.Contains("Помещени", StringComparison.OrdinalIgnoreCase) == true ||
         tab.Title?.Contains("Rooms", StringComparison.OrdinalIgnoreCase) == true);

    static void Sync(bool show)
    {
        var ribbon = ComponentManager.Ribbon;
        if (ribbon == null) return;
        var target = show ? ribbon.Tabs.FirstOrDefault(IsRoomTab) : null;
        if (show && target == null && ribbon.ActiveTab is { IsContextualTab: true, IsVisible: true } active)
            target = active;
        foreach (var tab in ribbon.Tabs)
        {
            var panel = tab.Panels.FirstOrDefault(item => item.Source?.Id == PanelId);
            if (tab == target && panel == null) tab.Panels.Add(CreatePanel());
            if (tab != target && panel != null) tab.Panels.Remove(panel);
        }
    }

    static Autodesk.Windows.RibbonPanel CreatePanel()
    {
        var source = new RibbonPanelSource { Id = PanelId, Title = "BotPlus RT" };
        source.Items.Add(new RibbonButton
        {
            Id = PanelId + ".Open",
            Text = "Расчёт Ки",
            ShowText = true,
            Size = RibbonItemSize.Large,
            ToolTip = "Открыть расчёт по Ки для выбранного помещения.",
            CommandHandler = new Raise()
        });
        return new Autodesk.Windows.RibbonPanel { Source = source };
    }

    sealed class Raise : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => run != null;
        public void Execute(object? parameter) => run?.Raise();
    }

    sealed class Handler : IExternalEventHandler
    {
        public void Execute(UIApplication app)
        {
            try
            {
                if (app.ActiveUIDocument is { } ui && SelectedRoom(ui) != null)
                    LightingCommand.Open(ui);
            }
            catch (Exception error) { TaskDialog.Show("Расчёт по Ки", error.Message); }
        }

        public string GetName() => "BotPlus ЭОМ — расчёт по Ки для помещения";
    }
}
