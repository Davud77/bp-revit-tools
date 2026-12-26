using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BotPlus.RT.Tags.Core.Models;
using BotPlus.RT.Tags.UI.ViewModels;
using BotPlus.RT.Tags.UI.Views;

namespace BotPlus.RT.Tags.RevitApi;

internal sealed class PlacementHandler(Document document, MainWindow window, MainViewModel model,
    string[] browserViews, (string Port,long Sheet,long View)[] bindings, Action save) : IExternalEventHandler
{
    private static PlacementHandler? _current;
    private readonly PlacementSession _session = new();
    private readonly Dictionary<string, string[]> _lastViews = new();
    private ExternalEvent? _request;
    private ExecutionScopeMode _scope;
    private bool _executing;

    public string GetName() => "BotPlus RT · Авторасстановка марок";

    internal static void BrowserSelectionChanged(object? sender, Autodesk.Revit.UI.Events.SelectionChangedEventArgs args)
    {
        if (_current is not { } handler || handler._executing) return;
        var doc = args.GetDocument();
        if (!handler.Owns(doc)) return;
        var selected = args.GetSelectedElements();
        if (selected.Count > 0 && doc.GetElement(selected.First()) is not View)
        {
            handler.SyncBrowserSelection([]);
            return;
        }
        var views = AutoTagCommand.GetSelectedViewsFromBrowser(doc, selected);
        handler.SyncBrowserSelection(views);
    }

    private void SyncBrowserSelection(List<View> views)
    {
        if (model.FromSheet && views.Count == 0) return;
        var ids = views.Select(v => v.UniqueId).ToArray();
        if (ids.SequenceEqual(browserViews) && !model.FromSheet) return;
        Retarget(ids, views.Count == 1 ? views[0].Name : $"Выбрано видов: {ids.Length}", []);
    }

    internal static bool Activate(Document doc,string[] ids,string label,(string Port,long Sheet,long View)[] ports)
    {
        if (_current == null) return false;
        if (!_current.Owns(doc))
        {
            _current.Close();
            return false;
        }
        _current.Retarget(ids,label,ports);
        _current.Focus();
        return true;
    }

    private void Retarget(string[] ids,string label,(string Port,long Sheet,long View)[] ports)
    {
        if (_executing || !window.IsEnabled || (bindings.SequenceEqual(ports) && browserViews.SequenceEqual(ids))) return;
        bindings=ports;
        browserViews=ids;
        _lastViews.Clear();
        model.SetViewSelection(label,ids.Length,ports.Length>0);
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
        if (!window.CommitEdits())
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
            if (model.SelectedProfile is not { } profile) return;
            if (bindings.Any(b=>document.GetElement(b.Port) is not Viewport p ||
                    p.SheetId.Value!=b.Sheet || p.ViewId.Value!=b.View))
            {
                model.Status="Состав видовых экранов изменился. Выберите экраны и снова нажмите «Авторасстановка».";
                return;
            }
            var ids = _scope switch
            {
                ExecutionScopeMode.Update => _lastViews.GetValueOrDefault(profile.Id) ?? [],
                ExecutionScopeMode.SelectedViewsInBrowser => browserViews,
                _ when model.FromSheet => browserViews,
                _ => new[] { (ui.ActiveGraphicalView ?? ui.ActiveView).UniqueId }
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
            var waterStatus = string.Join(" · ", report.RuleSummaries
                .Where(r => r.RuleId is "vk-water-plan-risers" or "vk-water-plan-uvp")
                .Select(r => $"{(r.RuleId == "vk-water-plan-risers" ? "Стояки" : "УВП и шкафы")}: {r.TagsCreated}"));
            if (waterStatus.Length > 0) waterStatus = " · " + waterStatus;
            if (report.RuleSummaries.Any(r => r.GroupsBuilt == 0 && r.MatchedElements > 0 &&
                profile.Rules.Any(p => p.Id == r.RuleId && p.DeduplicationMode == DeduplicationMode.CollectorBranches)))
                issue ??= "Нет подходящих концов веток. Проверьте подключения коллектора и существующие марки.";
            var outside = report.SkippedElements.Count(e => e.Reason == SkipReason.OutsideCropBox);
            var boundsMessage = outside == 0 ? "" : $" · Не поместилось в границах: {outside}";
            model.Status = report.WasCancelled ? "Остановлено. Обработано видов: " + committed.Count :
                issue ?? $"Обработано видов: {committed.Count} · Расставлено марок: {report.CreatedTags.Count}{waterStatus}{boundsMessage}";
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
