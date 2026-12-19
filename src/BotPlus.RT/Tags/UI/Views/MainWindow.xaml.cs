using System.Windows;
using System.Windows.Controls;
using BotPlus.RT.Tags.UI.ViewModels;

namespace BotPlus.RT.Tags.UI.Views;

public partial class MainWindow : Window
{
    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        BotPlus.Shared.BotPlusTheme.Apply(this);
        DataContext = viewModel;
        viewModel.RequestProfileDetails = (title, name, kind) =>
        {
            var dialog = new ProfileWindow(title, name, kind) { Owner = this };
            return dialog.ShowDialog() == true ? (dialog.ProfileName, dialog.ViewKind) : null;
        };
    }

    internal bool CommitEdits()
    {
        foreach (var field in new[] { ProfileElbow, RuleElbow })
        {
            if (field == RuleElbow && field.DataContext == null) continue;
            field.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            if (Validation.GetHasError(field)) return false;
        }
        return RuleGrid.CommitEdit(DataGridEditingUnit.Cell, true) &&
               RuleGrid.CommitEdit(DataGridEditingUnit.Row, true);
    }

    private void CloseClick(object sender, RoutedEventArgs e) => Close();
}
