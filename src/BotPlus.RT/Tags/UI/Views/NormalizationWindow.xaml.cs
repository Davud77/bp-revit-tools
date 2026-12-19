using System.Windows;

namespace BotPlus.RT.Tags.UI.Views;

internal enum NormalizationScope { Selection, ActiveView, BrowserViews }

internal partial class NormalizationWindow : Window
{
    private sealed record Choice(NormalizationScope Scope, string Label);
    internal NormalizationScope SelectedScope => ((Choice)Scope.SelectedItem).Scope;

    internal bool ResizeShelves => FitShelf.IsChecked == true;
    internal bool CompactLayout => Compact.IsChecked == true;
    internal bool AlignElbows => FixElbows.IsChecked == true;

    internal NormalizationWindow(string view, int selectedTags, int selectedViews)
    {
        InitializeComponent();
        BotPlus.Shared.BotPlusTheme.Apply(this);
        if (selectedTags > 0)
            Scope.Items.Add(new Choice(NormalizationScope.Selection, $"Выделенные марки с выноской ({selectedTags})"));
        if (selectedViews > 0)
            Scope.Items.Add(new Choice(NormalizationScope.BrowserViews, $"Виды из диспетчера проекта ({selectedViews})"));
        Scope.Items.Add(new Choice(NormalizationScope.ActiveView, $"Весь активный вид · {view}"));
        Scope.SelectedIndex = 0;
        void Refresh(object sender, RoutedEventArgs args) => RunButton.IsEnabled = ResizeShelves || AlignElbows || CompactLayout;
        Compact.Checked += Refresh;
        Compact.Unchecked += Refresh;
        FitShelf.Checked += Refresh;
        FitShelf.Unchecked += Refresh;
        FixElbows.Checked += Refresh;
        FixElbows.Unchecked += Refresh;
    }

    private void RunClick(object sender, RoutedEventArgs e)
    {
        if (ResizeShelves || AlignElbows || CompactLayout) DialogResult = true;
    }
}
