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
        void SyncScope() => RunActive.Visibility=viewModel.FromSheet || viewModel.HasSelectedBrowserViews ? Visibility.Collapsed : Visibility.Visible;
        SyncScope();
        viewModel.PropertyChanged+=(_,e)=>{ if(e.PropertyName==nameof(MainViewModel.FromSheet)) SyncScope(); };
        viewModel.RequestProfileDetails = (title, name, kind) =>
        {
            var dialog = new ProfileWindow(title, name, kind) { Owner = this };
            return dialog.ShowDialog() == true ? (dialog.ProfileName, dialog.ViewKind) : null;
        };
    }

    internal bool CommitEdits()
    {
        foreach (var panel in RuleGeometry.Children.OfType<StackPanel>())
        foreach (var field in panel.Children.OfType<TextBox>())
        {
            if (field.DataContext == null) continue;
            var binding = field.GetBindingExpression(TextBox.TextProperty);
            if (binding?.IsDirty == true) binding.UpdateSource();
            if (Validation.GetHasError(field)) return false;
        }
        return RuleGrid.CommitEdit(DataGridEditingUnit.Cell, true) &&
               RuleGrid.CommitEdit(DataGridEditingUnit.Row, true);
    }
}
