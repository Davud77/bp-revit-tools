using System.Windows;
using System.Windows.Threading;
using BotPlus.RT.Tags.RevitApi;

namespace BotPlus.RT.Tags.UI.Views;

public partial class ProgressWindow : Window, ITaggingProgressSink
{
    public bool IsCancellationRequested { get; private set; }

    public ProgressWindow()
    {
        InitializeComponent();
        BotPlus.Shared.BotPlusTheme.Apply(this);
    }

    public void ReportProgress(int current, int total, string statusText)
    {
        StatusLabel.Text = statusText;
        ProgressBarControl.Maximum = Math.Max(1, total);
        ProgressBarControl.Value = Math.Clamp(current, 0, Math.Max(1, total));
        PumpEvents();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (IsVisible)
        {
            e.Cancel = true;
            RequestCancellation();
        }
        base.OnClosing(e);
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => RequestCancellation();

    private void RequestCancellation()
    {
        IsCancellationRequested = true;
        CancelButton.IsEnabled = false;
        CancelButton.Content = "Отмена...";
        StatusLabel.Text = "Остановка после завершения текущего шага...";
    }

    private static void PumpEvents()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new DispatcherOperationCallback(_ =>
            {
                frame.Continue = false;
                return null;
            }),
            null);
        Dispatcher.PushFrame(frame);
    }
}
