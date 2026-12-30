using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace PipeDream.Ui;

/// <summary>Choose new copies without changing the project until the user confirms.</summary>
public partial class BundledPatchesWindow : Window
{
    private readonly IReadOnlyList<EditorSession.BundledPatchInfo> patches = [];
    private readonly HashSet<string> selected = [];
    private int matches, hiddenSelections;

    public BundledPatchesWindow() => AvaloniaXamlLoader.Load(this);

    internal BundledPatchesWindow(IReadOnlyList<EditorSession.BundledPatchInfo> patches,
        string? heading = null, string? instructions = null) : this()
    {
        if (heading is not null) this.GetControl<TextBlock>("Heading").Text = heading;
        if (instructions is not null) this.GetControl<TextBlock>("Instructions").Text = instructions;
        this.patches = patches;
        matches = patches.Count;
        this.GetControl<ItemsControl>("Patches").ItemsSource = patches;
        bool searchable = patches.Count > 5;
        this.GetControl<TextBox>("Search").IsVisible = searchable;
        // Keep the window steady when filtering a long list.
        var catalogue = this.GetControl<ScrollViewer>("Catalogue");
        if (searchable) catalogue.Height = catalogue.MaxHeight;
        UpdateSelection();
    }

    private void OnSearch(object? sender, TextChangedEventArgs e)
    {
        string query = this.GetControl<TextBox>("Search").Text?.Trim() ?? "";
        var list = this.GetControl<ItemsControl>("Patches");
        matches = 0;
        hiddenSelections = 0;
        // Hide rows in place so clearing the search restores every check.
        for (int i = 0; i < patches.Count; i++)
        {
            var patch = patches[i];
            bool visible = patch.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || patch.Description.Contains(query, StringComparison.OrdinalIgnoreCase)
                || patch.Name.Contains(query, StringComparison.OrdinalIgnoreCase);
            if (list.ContainerFromIndex(i) is { } row) row.IsVisible = visible;
            if (visible) matches++;
            else if (selected.Contains(patch.Name)) hiddenSelections++;
        }
        this.GetControl<StackPanel>("Empty").IsVisible = matches == 0;
        this.GetControl<ScrollViewer>("Catalogue").ScrollToHome();
        UpdateSelection();
    }

    private void OnClear(object? sender, RoutedEventArgs e)
    {
        var search = this.GetControl<TextBox>("Search");
        search.Clear();
        search.Focus();
    }

    private void OnCheck(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: EditorSession.BundledPatchInfo { InProject: false } patch } box) return;
        if (box.IsChecked == true) selected.Add(patch.Name);
        else selected.Remove(patch.Name);
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        this.GetControl<TextBlock>("Summary").Text = selected.Count switch
        {
            0 when patches.Count <= 1 => "",
            0 when matches < patches.Count => $"{matches} of {patches.Count} shown",
            0 => $"{patches.Count(p => !p.InProject)} available to add",
            _ when hiddenSelections > 0 => $"{selected.Count} selected · {hiddenSelections} hidden by search",
            _ => $"{selected.Count} selected"
        };
        this.GetControl<Button>("AddButton").IsEnabled = selected.Count > 0;
    }

    // Build order follows the list, regardless of the order in which boxes were checked.
    private void OnAdd(object? sender, RoutedEventArgs e) =>
        Close(patches.Where(p => selected.Contains(p.Name)).Select(p => p.Name).ToArray());

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
