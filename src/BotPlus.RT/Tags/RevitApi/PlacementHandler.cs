using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BotPlus.RT.Tags.Core.Models;
using BotPlus.RT.Tags.UI.ViewModels;
using BotPlus.RT.Tags.UI.Views;

namespace BotPlus.RT.Tags.RevitApi;

internal sealed class PlacementHandler(Document document, MainWindow window, MainViewModel model,
    string[] browserViews, Action save) : IExternalEventHandler
{
    private static PlacementHandler? _current;
    private readonly PlacementSession _session = new();
    private readonly Dictionary<string, string[]> _lastViews = new();
    private ExternalEvent? _request;
    private ExecutionScopeMode _scope;
    private bool _executing;

    public string GetName() => "BotPlus RT · Авторасстановка марок";

    internal static bool Activate(Document doc)
    {
        if (_current == null) return false;
        if (!_current.Owns(doc))
        {
            _current.Close();
            return false;
        }
        _current.Focus();
        return true;
    }

    private bool Owns(Document doc) => document.IsValidObject && document.Equals(doc);
    private void Close() => window.Close();
    private void Focus()
    {
        if (window.WindowState == System.Windows.WindowState.Minimized)
            window.WindowState = System.Windows.WindowState.Normal;
        window.Activate();
    }

    internal void Show()
    {
        _request = ExternalEvent.Create(this);
        model.Requested += Queue;
        window.Closing += (_, e) => e.Cancel = _executing;
        window.Closed += (_, _) => DisposeRequest();
        _current = this;
        try { window.Show(); }
        catch { DisposeRequest(); throw; }
    }

    private void DisposeRequest()
    {
        model.Requested -= Queue;
        _request?.Dispose();
        _request = null;
        if (_current == this) _current = null;
    }

    private void Queue(ExecutionScopeMode scope)
    {
        if (!window.IsEnabled || _request == null) return;
        if (scope != ExecutionScopeMode.ClearHighlight && !window.CommitEdits())
        {
            model.Status = "Проверьте длину локтя и значения в таблице правил.";
            return;
        }
        _scope = scope;
        window.IsEnabled = false;
        model.Status = "Ожидание Revit…";
        try
        {
            if (_request.Raise() == ExternalEventRequest.Accepted) return;
            model.Status = "Revit занят. Повторите запуск.";
        }
        catch (Exception ex) { model.Status = ex.Message; }
        window.IsEnabled = true;
    }

    private void SetTargets(string profileId, List<View> views)
    {
        if (views.Count == 0 || _scope == ExecutionScopeMode.Update) return;
        _lastViews[profileId] = views.Select(v => v.UniqueId).ToArray();
        model.RememberRun(views.Count == 1 ? views[0].Name : $"Выбрано видов: {views.Count}");
    }

    private int ClearHighlight(View view)
    {
        if (!FilteredElementCollector.IsViewValidForElementIteration(document, view.Id))
            throw new InvalidOperationException("Откройте вид с марками.");
        var ids = new FilteredElementCollector(document, view.Id).OfClass(typeof(IndependentTag))
            .OwnedByView(view.Id).ToElementIds();
        using var tx = new Transaction(document, "BotPlus RT · Снять красный цвет марок");
        tx.Start();
        var count = 0;
        foreach (var id in ids)
        {
            using var settings = view.GetElementOverrides(id);
            using var color = settings.ProjectionLineColor;
            if (color is not { IsValid: true, Red: 255, Green: 64, Blue: 64 }) continue;
            settings.SetProjectionLineColor(Color.InvalidColorValue);
            view.SetElementOverrides(id, settings);
            count++;
        }
        if (count == 0) tx.RollBack();
        else if (tx.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit не сохранил изменения цвета.");
        return count;
    }

    public void Execute(UIApplication app)
    {
        if (_request == null) return;
        _executing = true;
        try
        {
            if (app.ActiveUIDocument is not { } ui || !Owns(ui.Document))
            {
                model.Status = "Вернитесь в проект, в котором открыли авторасстановку.";
                return;
            }
            if (_scope == ExecutionScopeMode.ClearHighlight)
            {
                var count = ClearHighlight(ui.ActiveView);
                model.Status = $"{ui.ActiveView.Name} · Снят красный цвет с марок: {count}";
                ui.RefreshActiveView();
                return;
            }
            if (model.SelectedProfile is not { } profile) return;
            var ids = _scope switch
            {
                ExecutionScopeMode.Update => _lastViews.GetValueOrDefault(profile.Id) ?? [],
                ExecutionScopeMode.SelectedViewsInBrowser => browserViews,
                _ => new[] { ui.ActiveView.UniqueId }
            };
            var views = ids.Select(id => document.GetElement(id)).OfType<View>().Where(v => !v.IsTemplate).ToList();
            if (views.Count == 0 || views.Count != ids.Length)
            {
                model.Status = "Не удалось найти выбранные виды. Запустите расстановку заново.";
                return;
            }
            var plans = views.ToDictionary(v => v.Id.Value, v => _session.Prepare(profile, v));
            save();
            var changedViews = views.Where(v => plans[v.Id.Value].Changed.Count > 0).ToList();
            if (changedViews.Count == 0)
            {
                if (profile.Rules.Any(r => r.IsEnabled)) SetTargets(profile.Id, views);
                model.Status = profile.Rules.Any(r => r.IsEnabled)
                    ? "Параметры расстановки не изменились." : "В профиле нет активных правил.";
                return;
            }

            var progress = new ProgressWindow { Title = window.Title, Owner = window };
            progress.Show();
            TaggingRunReport report;
            try
            {
                report = new RevitTagExecutor().Execute(document, changedViews, profile, plans,
                    AutoTagCommand.PromptFor3DLock, progress);
            }
            finally
            {
                progress.Hide();
                progress.Close();
            }
            var committed = report.ViewResults.Where(v => !v.WasSkipped).Select(v => v.ViewId).ToHashSet();
            foreach (var view in changedViews.Where(v => committed.Contains(v.Id.Value)))
                _session.Remember(document, profile.Id, view, plans[view.Id.Value], report.CreatedTags);
            var completed = views.Where(v => committed.Contains(v.Id.Value) || plans[v.Id.Value].Changed.Count == 0).ToList();
            SetTargets(profile.Id, completed);
            var issue = report.ViewResults.FirstOrDefault(v => v.WasSkipped)?.SkipDetails ??
                report.SkippedElements.FirstOrDefault(e => e.Reason is SkipReason.TagSymbolNotFound or SkipReason.PlacementFailed)?.Details;
            model.Status = report.WasCancelled ? "Остановлено. Обработано видов: " + committed.Count :
                issue ?? $"Обработано видов: {committed.Count} · Расставлено марок: {report.CreatedTags.Count}";
            ui.RefreshActiveView();
        }
        catch (Exception ex) { model.Status = ex.GetBaseException().Message; }
        finally
        {
            _executing = false;
            window.IsEnabled = true;
        }
    }
}
