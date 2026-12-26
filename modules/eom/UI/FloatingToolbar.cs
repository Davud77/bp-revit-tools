using System.Runtime.InteropServices;
using System.Windows.Interop;
using BotPlus.Shared;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

using Host = (System.Windows.Window Window, System.Windows.Controls.StackPanel Row);

namespace BotPlus.Eom;

// Both DLLs compile this file. Share only WPF and framework types across assemblies.
internal sealed class FloatingToolbar : IDisposable
{
    const string Title = "Floating Toolbar";
    internal enum Context { View, Selection, Command }
    readonly Host host;
    readonly StackPanel controls;
    readonly HwndSourceHook? hook;
    bool disposed;

    internal FloatingToolbar(nint owner, Context context, StackPanel controls, Action dismiss,
        int x, int y, HwndSourceHook? hook = null)
    {
        this.controls = controls;
        this.hook = hook;
        string key = $"BotPlus.RT.FloatingToolbar.v1.{owner}";
        host = AppDomain.CurrentDomain.GetData(key) is Host existing ? existing : Create(owner, key);
        controls.Tag = ((int)context, dismiss);
        int index = host.Row.Children.Cast<StackPanel>().Count(p => Info(p).Order < (int)context);
        host.Row.Children.Insert(index, controls);
        try
        {
            if (hook != null) HwndSource.FromHwnd(Handle).AddHook(hook);
            Move(x, y);
            Refresh();
        }
        catch { Dispose(); throw; }
    }

    static (int Order, Action Dismiss) Info(StackPanel panel) => ((int, Action))panel.Tag;

    static Host Create(nint owner, string key)
    {
        var window = new Window
        {
            Title = Title, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.Manual, SizeToContent = SizeToContent.WidthAndHeight,
            ShowActivated = false, ShowInTaskbar = false
        };
        BotPlusTheme.Apply(window);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        window.Content = Layout(row, () =>
        {
            var actions = row.Children.Cast<StackPanel>().Where(p => p.Visibility == Visibility.Visible)
                .Select(p => Info(p).Dismiss).ToArray();
            foreach (var dismiss in actions) dismiss();
        });
        new WindowInteropHelper(window) { Owner = owner }.EnsureHandle();
        window.Closed += (_, _) => AppDomain.CurrentDomain.SetData(key, null);
        Host result = (window, row);
        AppDomain.CurrentDomain.SetData(key, result);
        return result;
    }

    nint Handle => new WindowInteropHelper(host.Window).Handle;
    internal void Move(int x, int y) => SetWindowPos(Handle, 0, x, y, 0, 0, 0x15);

    // Revit point picking owns input. Restore the other groups when it ends.
    void Refresh()
    {
        var groups = host.Row.Children.Cast<StackPanel>();
        var command = groups.LastOrDefault(p => Info(p).Order == (int)Context.Command);
        bool any = false;
        foreach (var group in groups)
        {
            bool visible = command == null || group == command;
            group.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            group.Margin = new Thickness(visible && any ? 4 : 0, 0, 0, 0);
            any |= visible;
        }
        if (command?.IsEnabled == false) host.Window.Hide();
        else if (!host.Window.IsVisible) host.Window.Show();
    }

    internal void Suspend(bool suspended)
    {
        controls.IsEnabled = !suspended;
        Refresh();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (hook != null) HwndSource.FromHwnd(Handle)?.RemoveHook(hook);
        host.Row.Children.Remove(controls);
        controls.Tag = null;
        if (host.Row.Children.Count == 0) host.Window.Close();
        else Refresh();
    }

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);

    static Border Layout(StackPanel controls, Action dismiss)
    {
        var title = new TextBlock
        {
            Text = Title, FontSize = 10, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(1, 0, 5, 0)
        }.Themed(TextBlock.ForegroundProperty, "BP.Muted");
        const string closeName = "Закрыть панель";
        var close = new Button
        {
            Content = FloatingToolbarIcons.Draw(FloatingToolbarIcons.Close, 10),
            Width = 16, Height = 16, MinHeight = 0, Padding = new Thickness(0), ToolTip = closeName
        };
        AutomationProperties.SetName(close, closeName);
        close.Click += (_, _) => dismiss();

        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 2) };
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(title);
        return new Border
        {
            Child = new StackPanel { Children = { header, controls } },
            Padding = new Thickness(3), BorderThickness = new Thickness(1)
        }.Themed(Border.BorderBrushProperty, "BP.Border");
    }
}
