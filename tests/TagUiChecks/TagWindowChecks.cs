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
            var settingsPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid()+".json");
            var sheetScope=new NormalizationWindow("Лист",0,3,true,settingsPath);
            Check(sheetScope);
            if(sheetScope.Scope.Items.Count!=1 || sheetScope.SelectedScope!=NormalizationScope.BrowserViews ||
                !Children<TextBlock>(sheetScope.Scope).Any(t=>t.Text=="Выбранные видовые экраны (3)"))
                throw new Exception("Sheet normalization must use only selected viewports");
            sheetScope.Close();
            foreach (var (tags, views, expected) in new[] {
                (0, 0, NormalizationScope.ActiveView), (2, 0, NormalizationScope.Selection),
                (0, 3, NormalizationScope.BrowserViews) })
            {
                var window = new NormalizationWindow("План", tags, views, settingsPath:settingsPath);
                Check(window);
                if (window.SelectedScope != expected || !window.RunButton.IsEnabled)
                    throw new Exception("Incorrect default normalization scope or rule");
                CheckScopeLabel(window, expected);
                if (!window.ResizeShelves || !window.AlignElbows || !window.ClearHighlight ||
                    !window.ShortenLeaders || !window.ResolveCrossings || window.MinMm != 8 || window.MaxMm != 15)
                    throw new Exception("Incorrect first-run settings");
                window.Minimum.Text = "16";
                if (window.RunButton.IsEnabled) throw new Exception("Reversed range accepted");
                window.Minimum.Text = "8,5";
                window.Maximum.Text = "12.5";
                window.ClearRed.IsChecked = false;
                window.AvoidCrossings.IsChecked = false;
                window.FitShelf.IsChecked = false;
                window.SaveOptions();
                var restored = new NormalizationWindow("План", 2, 3, settingsPath: settingsPath);
                if (restored.MinMm != 8.5 || restored.MaxMm != 12.5 || restored.ClearHighlight ||
                    restored.ResolveCrossings || restored.ResizeShelves || !restored.AlignElbows ||
                    !restored.ShortenLeaders || restored.SelectedScope != NormalizationScope.BrowserViews)
                    throw new Exception("Settings or browser scope lost");
                restored.Close();
                System.IO.File.Delete(settingsPath);
                window.Shorten.IsChecked = false;
                if (!window.RunButton.IsEnabled || !window.AlignElbows) throw new Exception("Elbow-only mode unavailable");
                window.FixElbows.IsChecked = false;
                if (window.RunButton.IsEnabled) throw new Exception("Cannot run without rules");
                if (window.ClearHighlight) throw new Exception("Color reset stayed active");
                window.ClearRed.IsChecked = true;
                if (!window.RunButton.IsEnabled || !window.ClearHighlight || window.ShortenLeaders || window.ResolveCrossings || window.AlignElbows || window.ResizeShelves)
                    throw new Exception("Color-only normalization unavailable");
                window.ClearRed.IsChecked = false;
                if (window.RunButton.IsEnabled) throw new Exception("No normalization action selected");
                window.Shorten.IsChecked = true;
                if (!window.RunButton.IsEnabled || !window.ShortenLeaders || window.ResolveCrossings)
                    throw new Exception("Shortening alone unavailable");
                window.AvoidCrossings.IsChecked = true;
                if (!window.ShortenLeaders || !window.ResolveCrossings) throw new Exception("Combined layout unavailable");
                window.Shorten.IsChecked = false;
                if (!window.RunButton.IsEnabled || !window.ResolveCrossings || window.ShortenLeaders)
                    throw new Exception("Conflict resolution alone unavailable");
                window.AvoidCrossings.IsChecked = false;
                if (window.RunButton.IsEnabled) throw new Exception("Empty rule selection");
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
            NormalizationScope.Selection => "Выделенные марки (2)",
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
        var section = Children<CheckBox>(window).Single(x => x.Content?.ToString() == "Учитывать границы 3D");
        var originalSection = rule.RespectSectionBox;
        section.IsChecked = !originalSection;
        if (rule.Model.RespectSectionBox == originalSection) throw new Exception("Section option is not bound to the current rule");
        section.IsChecked = originalSection;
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
        window.RuleElbow.Text = "abc";
        if (window.CommitEdits()) throw new Exception("Invalid rule elbow length accepted");
        window.RuleElbow.Text = "4";
        if (!window.CommitEdits() || rule.Model.ElbowLengthSheetMm != 4)
            throw new Exception("Rule elbow length not saved");
        window.RuleCollisionBufferSheetMm.Text = "3";
        window.RuleMaxExtensionIterations.Text = "8";
        if (!window.CommitEdits() || rule.Model.CollisionBufferSheetMm != 3 || rule.Model.MaxExtensionIterations != 8)
            throw new Exception("Rule geometry not saved");
        var requests = new List<ExecutionScopeMode>();
        model.Requested += requests.Add;
        if (Children<Button>(window).Any(x => x.Content?.ToString()?.Contains("Снять красный") == true))
            throw new Exception("Highlight action still in placement window");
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
        model.SetViewSelection("Виды",3,false);
        window.UpdateLayout();
        if (window.RunActive.IsVisible || model.RunActiveViewCommand.CanExecute(null) ||
            !model.RunSelectedViewsCommand.CanExecute(null) || model.SelectedViewsButtonText != "На выбранных видах (3)")
            throw new Exception("Browser batch target missing");
        model.RunSelectedViewsCommand.Execute(null);
        if (requests.Last() != ExecutionScopeMode.SelectedViewsInBrowser) throw new Exception("Wrong browser execution scope");
        model.SetViewSelection("Экраны",3,true);
        window.UpdateLayout();
        if (window.RunActive.IsVisible || model.RunActiveViewCommand.CanExecute(null) ||
            !model.RunSelectedViewsCommand.CanExecute(null) || model.CanUpdate ||
            model.SelectedViewsButtonText!="На выбранных экранах (3)")
            throw new Exception("Incorrect scope for sheet placement");
        model.RunSelectedViewsCommand.Execute(null);
        if(requests.Last()!=ExecutionScopeMode.SelectedViewsInBrowser) throw new Exception("Not a batch");
        model.RememberRun("Прошлый набор");
        model.SetViewSelection("План 4",1,true);
        if(model.TargetLabel!="План 4" || model.CanUpdate) throw new Exception("Stale viewport batch");
        model.SetViewSelection("План 2",0,false);
        window.UpdateLayout();
        if(!window.RunActive.IsVisible || model.RunSelectedViewsCommand.CanExecute(null))
            throw new Exception("Active mode was not restored");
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
        if (!window.RuleGrid.Columns.Select(c => c.Header.ToString()).SequenceEqual(["Вкл", "Приоритет", "Название"]))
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
        var rule = model.SelectedRule;
        var savedCategory = rule.Model.Category;
        fields[0].SelectedItem = "Оборудование";
        if (rule.Model.Category != "OST_MechanicalEquipment" || fields[0].Text != "Оборудование")
            throw new Exception("Russian category did not map to the Revit key");
        rule.Category = savedCategory;
        var savedList = rule.MultiCategoriesText;
        rule.MultiCategoriesText = "Трубы, Стены, OST_Custom";
        if (!rule.Model.MultiCategories.SequenceEqual(["OST_PipeCurves", "OST_Walls", "OST_Custom"]) ||
            rule.MultiCategoriesText != "Трубы, Стены, OST_Custom")
            throw new Exception("Category list conversion failed");
        rule.MultiCategoriesText = savedList;
        var selectors = Children<ComboBox>(window.RuleInspector).Where(c => c.SelectedValuePath == "Key").ToArray();
        if (selectors.Length != 7 || selectors.Any(c => c.SelectedItem == null ||
            c.Items.Cast<object>().Any(item => !char.IsUpper(item.ToString()![0]) || item.ToString()![0] < 'А')))
            throw new Exception("Untranslated or unbound rule option");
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
