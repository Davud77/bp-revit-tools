namespace BotPlus.RT.Tags.RevitApi;

public enum ExecutionScopeMode
{
    ActiveView,
    SelectedViewsInBrowser,
    Update,
    ClearHighlight
}

public interface ITaggingProgressSink
{
    bool IsCancellationRequested { get; }
    void ReportProgress(int current, int total, string statusText);
}
