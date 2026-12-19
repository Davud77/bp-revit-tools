using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BotPlus.RT.Tags.Core.Models;
using BotPlus.RT.Tags.Core.Services;
using BotPlus.RT.Tags.UI.ViewModels;
using BotPlus.RT.Tags.RevitApi;
using BotPlus.RT.Tags.UI.Views;
using BotPlus.Shared;

internal static class TagWindowChecks
{
    internal static void Run()
    {
        foreach (bool dark in new[] { false, true })
        {
            BotPlusTheme.Override = dark;
            var model = new MainViewModel(DefaultProfilesFactory.CreateDefaultStore(), new ProfileSerializer(),
                "План", 0, new Dictionary<string, string[]>());
            var placement = new MainWindow(model);
            Check(placement);
            CheckPlacement(placement, model);
            CheckUpdate(placement, model);
            CheckProfiles(model);
            placement.Close();
            foreach (var (tags, views, expected) in new[] {
                (0, 0, NormalizationScope.ActiveView), (2, 0, NormalizationScope.Selection),
                (0, 3, NormalizationScope.BrowserViews) })
            {
                var window = new NormalizationWindow("План", tags, views);
                Check(window);
                if (window.SelectedScope != expected || !window.RunButton.IsEnabled)
                    throw new Exception("Incorrect default normalization scope or rule");
                CheckScopeLabel(window, expected);
                window.FitShelf.IsChecked = false;
                if (!window.RunButton.IsEnabled || !window.AlignElbows) throw new Exception("Elbow-only mode unavailable");
                window.FixElbows.IsChecked = false;
                if (window.RunButton.IsEnabled) throw new Exception("Cannot run without rules");
                window.Compact.IsChecked = true;
                if (!window.RunButton.IsEnabled || !window.CompactLayout || window.AlignElbows || window.ResizeShelves)
                    throw new Exception("Compact-only mode unavailable");
                window.Compact.IsChecked = false;
                window.FitShelf.IsChecked = true;
                if (!window.RunButton.IsEnabled || window.AlignElbows) throw new Exception("Shelf-only mode unavailable");
                window.Scope.SelectedIndex = window.Scope.Items.Count - 1;
                if (window.SelectedScope != NormalizationScope.ActiveView) throw new Exception("Missing active view");
                CheckScopeLabel(window, NormalizationScope.ActiveView);
                window.Close();
            }
            var progress = new ProgressWindow();
            Check(progress);
            progress.ReportProgress(1, 2, "План");
            progress.Close();
            if (!progress.IsCancellationRequested || !progress.IsVisible) throw new Exception("Progress closed during operation");
            progress.Hide();
            progress.Close();

        }
        BotPlusTheme.Override = null;
        Console.WriteLine("PASS tag modes, updates and progress in both themes");
    }

    private static IEnumerable<T> Children<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); ++i)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var nested in Children<T>(child)) yield return nested;
        }
    }

    private static void CheckScopeLabel(NormalizationWindow window, NormalizationScope scope)
    {
        window.UpdateLayout();
        var label = scope switch
        {
            NormalizationScope.Selection => "Выделенные марки с выноской (2)",
            NormalizationScope.BrowserViews => "Виды из диспетчера проекта (3)",
            _ => "Весь активный вид · План"
        };
        if (!Children<TextBlock>(window.Scope).Any(t => t.IsVisible && t.Text == label))
            throw new Exception("Incorrect scope label " + label);
    }

    private static void CheckUpdate(MainWindow window, MainViewModel model)
    {
        if (!window.CommitEdits()) throw new Exception("Idle grid blocked placement");
        if (model.UpdateCommand.CanExecute(null)) throw new Exception("Update before placement");
        var rule = model.SelectedRule!;
        var combine = Children<CheckBox>(window).Single(x => x.Content?.ToString()?.StartsWith("Объединять несколько") == true);
        combine.IsChecked = false;
        combine.IsChecked = true;
        if (!rule.HasLeader || rule.Model.DeduplicationMode != DeduplicationMode.MultiLeaderGroup)
            throw new Exception("Multi-leader toggle did not enable leaders");
        combine.IsChecked = false;
        if (rule.Model.DeduplicationMode != DeduplicationMode.EveryElement)
            throw new Exception("Multi-leader toggle did not restore individual tags");
        var elbow = Children<TextBox>(window).Single(x => x.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.Path == "ElbowLengthSheetMm");
        elbow.Text = "3";
        elbow.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
        if (rule.Model.ElbowLengthSheetMm != 3) throw new Exception("Rule elbow length not saved");
        elbow.Text = "";
        elbow.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
        if (rule.Model.ElbowLengthSheetMm != null) throw new Exception("Rule elbow override could not be cleared");
        window.ProfileElbow.Text = "abc";
        if (window.CommitEdits()) throw new Exception("Invalid profile elbow length accepted");
        window.ProfileElbow.Text = "4";
        if (!window.CommitEdits() || model.SelectedProfile!.Geometry.ElbowLengthSheetMm != 4)
            throw new Exception("Profile elbow length not saved");
        var requests = new List<ExecutionScopeMode>();
        model.Requested += requests.Add;
        var clear = Children<Button>(window).Single(x => x.Command == model.ClearHighlightCommand);
        if (!clear.IsVisible || !clear.IsEnabled) throw new Exception("Cannot clear highlights before placement");
        clear.Command.Execute(null);
        if (requests.Single() != ExecutionScopeMode.ClearHighlight || !window.IsVisible)
            throw new Exception("Wrong highlight action");
        requests.Clear();
        model.RunActiveViewCommand.Execute(null);
        model.RememberRun("План 2");
        if (!window.IsVisible || !model.UpdateCommand.CanExecute(null) || model.TargetLabel != "План 2")
            throw new Exception("Placement did not leave an editable session");
        model.SelectedRule!.Priority++;
        model.UpdateCommand.Execute(null);
        if (!window.IsVisible || !requests.SequenceEqual([ExecutionScopeMode.ActiveView, ExecutionScopeMode.Update]))
            throw new Exception("Update closed the editor or ran initial placement");
        var original = model.SelectedProfile;
        model.SelectedProfile = model.Profiles.First(p => p != original);
        if (model.CanUpdate) throw new Exception("Update scope leaked to another profile");
        model.SelectedProfile = original;
        if (!model.CanUpdate || model.TargetLabel != "План 2") throw new Exception("Update target lost");
        model.Requested -= requests.Add;
    }

    private static void CheckProfiles(MainViewModel model)
    {
        foreach (var kind in Enum.GetValues<ViewCategoryKind>())
        {
            var editor = new ProfileWindow("Редактирование профиля", "Проверка", kind);
            Check(editor);
            if (editor.ViewKind != kind || editor.ProfileName != "Проверка") throw new Exception("Profile defaults");
            editor.NameField.Text = "  ";
            if (editor.Accept.IsEnabled) throw new Exception("Empty profile name accepted");
            editor.Close();
        }
        var original = model.SelectedProfile!;
        var count = model.Profiles.Count;
        model.RequestProfileDetails = (_, _, _) => null;
        model.AddProfileCommand.Execute(null);
        model.DuplicateProfileCommand.Execute(null);
        model.EditProfileCommand.Execute(null);
        if (model.Profiles.Count != count || model.SelectedProfile != original) throw new Exception("Cancel changed profiles");
        model.RequestProfileDetails = (_, _, _) => ("Копия", ViewCategoryKind.Axonometric3D);
        model.DuplicateProfileCommand.Execute(null);
        var copy = model.SelectedProfile!;
        if (copy.Id == original.Id || copy.Name != "Копия" || copy.TargetViewKind != ViewCategoryKind.Axonometric3D ||
            copy.Rules.Count != original.Rules.Count || copy.Rules[0] == original.Rules[0]) throw new Exception("Profile copy");
        model.RequestProfileDetails = (_, _, _) => ("Разрез", ViewCategoryKind.SectionOrDetail);
        model.EditProfileCommand.Execute(null);
        if (model.SelectedProfile != copy || copy.Name != "Разрез" || copy.TargetViewKind != ViewCategoryKind.SectionOrDetail)
            throw new Exception("Profile edit");
        model.RequestProfileDetails = (_, _, _) => ("План", ViewCategoryKind.Plan);
        model.AddProfileCommand.Execute(null);
        if (model.Profiles.Count != count + 2 || model.ProfileName != "План" || model.Rules.Count != 0)
            throw new Exception("Profile creation");
    }

    private static void CheckPlacement(MainWindow window, MainViewModel model)
    {
        void CheckName()
        {
            window.UpdateLayout();
            if (window.ProfilePicker.SelectedItem != model.SelectedProfile ||
                !Children<TextBlock>(window.ProfilePicker).Any(t => t.IsVisible && t.Text == model.ProfileName))
                throw new Exception("Selected profile name is not displayed: " + model.ProfileName);
        }
        CheckName();
        window.ProfilePicker.SelectedIndex = window.ProfilePicker.SelectedIndex == 0 ? 1 : 0;
        CheckName();
        model.ProfileName = "Профиль для проверки";
        CheckName();
        if (!window.RuleGrid.Columns.Select(c => c.Header.ToString()).SequenceEqual(["Вкл", "Приор.", "Название"]))
            throw new Exception("Unexpected rule columns");
        window.RuleGrid.SelectedIndex = window.RuleGrid.Items.Count - 1;
        window.UpdateLayout();
        if (model.SelectedRule == null || window.RuleInspector.DataContext != window.RuleGrid.SelectedItem)
            throw new Exception("Rule inspector did not follow row selection");
        var fields = Children<ComboBox>(window.RuleInspector).Where(c => c.IsEditable).ToArray();
        if (fields.Length != 5 || fields.Any(c => c.Template.FindName("PART_EditableTextBox", c) is not TextBox { IsVisible: true }))
            throw new Exception("Missing editable rule fields");
        if (fields[0].Text != model.SelectedRule.Category || fields[1].Text != model.SelectedRule.TagFamilyName)
            throw new Exception("Category or family not displayed");
    }

    private static void Check(Window window)
    {
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.Opacity = 0;
        window.Show();
        window.UpdateLayout();
        if (window.Background != window.Resources["BP.Bg"] || window.Foreground != window.Resources["BP.Text"])
            throw new Exception("Missing BotPlus theme");
    }
}
