using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using PipeDream.Services;

namespace PipeDream.Ui;

/// <summary>Pick a scope and one or more compatible slots for a sprite. Changes stay local until Apply.</summary>
public partial class SpriteSlotsWindow : Window
{
    public sealed record Assignment(string Key, string Label);
    private readonly ObservableCollection<Assignment> assigned = [];
    private readonly IReadOnlyDictionary<string, string> owners = null!;
    private readonly string kind = "", name = "";
    private readonly ComboBox scope = null!, slot = null!;
    private string[] keys = [];
    internal string[]? Result { get; private set; }

    public SpriteSlotsWindow() => AvaloniaXamlLoader.Load(this);

    internal SpriteSlotsWindow(EditorSession session, CustomSpritesWindow.Row sprite) : this()
    {
        kind = sprite.Kind;
        name = sprite.Name;
        owners = session.SpriteSlotOwners;
        this.GetControl<TextBlock>("SpriteName").Text = name;
        this.GetControl<ListBox>("Assigned").ItemsSource = assigned;
        foreach (var pair in owners.Where(p => p.Value == name).OrderBy(p => p.Key))
            assigned.Add(Describe(pair.Key));
        scope = this.GetControl<ComboBox>("Scope");
        slot = this.GetControl<ComboBox>("Slot");
        scope.ItemsSource = kind == "sprite"
            ? Enumerable.Range(0, 512).Select(n => $"Level {n:X3}").Prepend("All levels").ToArray()
            : [sprite.KindLabel];
        scope.IsEnabled = kind == "sprite";
        AssignmentPicker.EnableNumberSearch(scope);
        slot.IsTextSearchEnabled = true;
        scope.SelectionChanged += (_, _) => LoadSlots();
        slot.SelectionChanged += (_, _) => UpdateAdd();
        scope.SelectedIndex = 0;
    }

    private Assignment Describe(string key)
    {
        string label = key.Split(':') is [var level, var number] ? $"Level {level} · Slot {number}"
            : kind == "sprite" ? $"All levels · Slot {key}" : $"Slot {key.Split(' ')[^1]}";
        if (owners.TryGetValue(key, out var owner) && owner != name) label += $" · replaces {owner}";
        return new Assignment(key, label);
    }

    private void LoadSlots()
    {
        int level = scope.SelectedIndex - 1;
        var (start, count) = kind switch
        {
            "sprite" when level >= 0 => (0xB0, 16),
            "sprite" => (0, 0xC0),
            "shooter" => (0xC0, 16),
            "generator" => (0xD0, 16),
            PixiImport.Overworld => (1, 0x7E),
            _ => (0, PixiImport.ListLength(kind))
        };
        string prefix = level >= 0 ? $"{level:X3}:" : PixiImport.HasConfig(kind) ? "" : kind + " ";
        keys = Enumerable.Range(start, count).Select(n => prefix + n.ToString("X2")).ToArray();
        slot.ItemsSource = keys.Select(k => owners.TryGetValue(k, out var owner)
            ? $"{k[^2..]} · {owner}" : k[^2..]).ToList();
        int free = Array.FindIndex(keys, k => !owners.ContainsKey(k) && !assigned.Any(a => a.Key == k));
        slot.SelectedIndex = Math.Max(0, free);
        UpdateAdd();
    }

    private void UpdateAdd()
    {
        var button = this.GetControl<Button>("AddButton");
        button.IsEnabled = slot.SelectedIndex >= 0 && !assigned.Any(a => a.Key == keys[slot.SelectedIndex]);
    }

    private void OnAdd(object? sender, RoutedEventArgs e)
    {
        assigned.Add(Describe(keys[slot.SelectedIndex]));
        this.GetControl<ListBox>("Assigned").ScrollIntoView(assigned.Count - 1);
        UpdateAdd();
    }

    private void OnRemove(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Assignment item }) assigned.Remove(item);
        UpdateAdd();
    }

    private void OnApply(object? sender, RoutedEventArgs e)
    {
        Result = assigned.Select(a => a.Key).ToArray();
        Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
