using System.Windows;
using System.Windows.Controls;
using BotPlus.RT.Tags.Core.Models;

namespace BotPlus.RT.Tags.UI.Views;

internal partial class ProfileWindow : Window
{
    internal string ProfileName => NameField.Text.Trim();
    internal ViewCategoryKind ViewKind => (ViewCategoryKind)KindPicker.SelectedValue;

    internal ProfileWindow(string title, string name, ViewCategoryKind kind)
    {
        InitializeComponent();
        BotPlus.Shared.BotPlusTheme.Apply(this);
        Title = $"BotPlus RT · {title}";
        KindPicker.Items.Add(new ComboBoxItem { Content = "План", Tag = ViewCategoryKind.Plan });
        KindPicker.Items.Add(new ComboBoxItem { Content = "Аксонометрия (3D)", Tag = ViewCategoryKind.Axonometric3D });
        KindPicker.Items.Add(new ComboBoxItem { Content = "Разрез или узел", Tag = ViewCategoryKind.SectionOrDetail });
        KindPicker.SelectedValue = kind;
        NameField.Text = name;
        Accept.IsEnabled = ProfileName.Length > 0;
        NameField.TextChanged += (_, _) => Accept.IsEnabled = ProfileName.Length > 0;
        Loaded += (_, _) => { NameField.Focus(); NameField.SelectAll(); };
    }

    private void AcceptClick(object sender, RoutedEventArgs e)
    {
        if (ProfileName.Length > 0 && KindPicker.SelectedIndex >= 0) DialogResult = true;
    }
}
