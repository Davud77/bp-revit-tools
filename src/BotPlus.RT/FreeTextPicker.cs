using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using BotPlus.Shared;

namespace BotPlus.RT;

internal static class FreeTextPicker
{
    internal static int Choose(IntPtr owner, string[] options)
    {
        var list = new ListBox { ItemsSource = options, Height = 220, Margin = new(0, 10, 0, 10) };
        var place = new Button { Content = "Разместить", IsDefault = true, IsEnabled = false, MinWidth = 110 };
        var cancel = new Button { Content = "Отмена", IsCancel = true, MinWidth = 85, Margin = new(8,0,0,0) };
        var window = new Window {
            Title = "Свободный текст", Width = 520, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Content = new StackPanel { Margin = new(16), Children = {
                new TextBlock { Text = $"Не удалось однозначно определить «{FreeTextNames.Family}». Выберите марку из проекта.",
                    TextWrapping = TextWrapping.Wrap },
                list,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { place, cancel } }
            } }
        };
        BotPlusTheme.Apply(window);
        _ = new WindowInteropHelper(window) { Owner = owner };
        list.SelectionChanged += (_, _) => place.IsEnabled = list.SelectedIndex >= 0;
        place.Click += (_, _) => window.DialogResult = true;
        return window.ShowDialog() == true ? list.SelectedIndex : -1;
    }
}
