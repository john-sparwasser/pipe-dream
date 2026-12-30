using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using PipeDream.Services;

namespace PipeDream.Ui;

/// <summary>Stage each target separately. Level Properties keeps the result staged until its own Apply.</summary>
public partial class UberAssignmentWindow : Window
{
    public sealed class Row(UberCall call, string name)
    {
        public string File => call.File;
        public string Name => name;
        public string Extra { get; set; } = string.Join(" ", call.Bytes.Select(b => b.ToString("X2")));
    }

    private sealed class Draft
    {
        public ObservableCollection<Row> Rows { get; } = [];
        public List<UberCall> Skips { get; } = [];
    }

    private readonly Dictionary<int, Draft> drafts = [];
    private readonly EditorSession session = null!;
    private readonly string kind = "";
    private readonly IReadOnlyDictionary<string, string> names = null!;
    private readonly IReadOnlyList<UberCall>? initial;
    private readonly string[] paths = [];
    private ComboBox target = null!, patch = null!;
    private ListBox order = null!;
    private Draft Current => drafts[Number];
    public int Number => target.SelectedIndex - 1;
    public Dictionary<int, List<UberCall>>? Changes { get; private set; }

    public UberAssignmentWindow() => AvaloniaXamlLoader.Load(this);

    internal UberAssignmentWindow(EditorSession session, string kind, int number, string? file = null,
                                  IReadOnlyList<UberCall>? fixedCalls = null) : this()
    {
        initial = fixedCalls;
        this.session = session;
        this.kind = kind;
        names = session.UberResourceNames;
        paths = names.Keys.OrderBy(p => !p.StartsWith(kind + "/")).ThenBy(p => names[p], StringComparer.OrdinalIgnoreCase).ToArray();
        order = this.GetControl<ListBox>("Order");
        patch = this.GetControl<ComboBox>("PatchBox");
        patch.ItemsSource = paths.Select(path => path.StartsWith(kind + "/") ? names[path]
            : $"{names[path]} · {path.Split('/')[0]}").ToList();
        patch.IsTextSearchEnabled = true;
        patch.SelectionChanged += (_, _) => UpdateButtons();
        patch.SelectedIndex = file is null ? Array.FindIndex(paths, p => p.StartsWith(kind + "/")) : Array.IndexOf(paths, file);
        this.GetControl<TextBlock>("Empty").Text = paths.Length == 0 ? "Create or import UberASM code first" : "No patches assigned here";
        target = this.GetControl<ComboBox>("TargetBox");
        int count = kind switch { "level" => 512, "gamemode" => 256, _ => 7 };
        target.ItemsSource = Enumerable.Range(-1, count + 1).Select(n => Target(kind, n)).ToList();
        AssignmentPicker.EnableNumberSearch(target);
        target.IsVisible = fixedCalls is null;
        var label = this.GetControl<TextBlock>("FixedTarget");
        label.IsVisible = fixedCalls is not null;
        label.Text = Target(kind, number);
        if (fixedCalls is not null) drafts[number] = LoadDraft(fixedCalls);
        target.SelectionChanged += (_, _) => ShowTarget();
        target.SelectedIndex = number + 1;
    }

    internal static string Target(string kind, int n) => kind switch
    {
        "level" => n == UberEntry.All ? "All levels" : $"Level {n:X3}",
        "gamemode" => n == UberEntry.All ? "All game modes" : $"Game mode {n:X2}",
        _ => n == UberEntry.All ? "All maps" : $"Map {n:X}"
    };

    internal static string Summary(IReadOnlyDictionary<string, string> names, IEnumerable<UberCall> calls) =>
        string.Join("  →  ", calls.Select(c => (c.Skip ? "Skip " : "") + names.GetValueOrDefault(c.File, c.File)
            + (c.Bytes.Length == 0 ? "" : $" ({string.Join(" ", c.Bytes.Select(b => b.ToString("X2")))})")));

    private Draft LoadDraft(IEnumerable<UberCall> calls)
    {
        var draft = new Draft();
        foreach (var c in calls)
            if (c.Skip) draft.Skips.Add(c);
            else draft.Rows.Add(new Row(c, names.GetValueOrDefault(c.File, c.File)));
        return draft;
    }

    private void ShowTarget()
    {
        if (!drafts.ContainsKey(Number)) drafts[Number] = LoadDraft(session.UberCalls(kind, Number));
        order.ItemsSource = Current.Rows;
        var defaults = this.GetControl<StackPanel>("Defaults");
        defaults.Children.Clear();
        if (Number != UberEntry.All)
        {
            var inherited = drafts.TryGetValue(UberEntry.All, out var all)
                ? all.Rows.Select(r => r.File) : session.UberCalls(kind, UberEntry.All).Where(c => !c.Skip).Select(c => c.File);
            // One exclusion suppresses every inherited call to that file, even with different bytes.
            foreach (string path in inherited.Concat(Current.Skips.Select(c => c.File)).Distinct())
            {
                var box = new CheckBox { Content = names.GetValueOrDefault(path, path), IsChecked = !Current.Skips.Any(c => c.File == path) };
                box.IsCheckedChanged += (_, _) =>
                {
                    Current.Skips.RemoveAll(c => c.File == path);
                    if (box.IsChecked != true) Current.Skips.Add(new UberCall { File = path, Skip = true });
                    UpdateButtons();
                };
                defaults.Children.Add(box);
            }
        }
        this.GetControl<StackPanel>("Inherited").IsVisible = defaults.Children.Count > 0;
        this.GetControl<TextBlock>("InheritedHeading").Text = Target(kind, UberEntry.All) + " · Uncheck a patch to skip it here.";
        UpdateButtons();
    }

    private void OnAdd(object? sender, RoutedEventArgs e)
    {
        if (patch.SelectedIndex < 0) return;
        string path = paths[patch.SelectedIndex];
        Current.Rows.Add(new Row(new UberCall { File = path }, names[path]));
        order.SelectedIndex = Current.Rows.Count - 1;
        order.ScrollIntoView(order.SelectedIndex);
        UpdateButtons();
    }

    private void OnUp(object? sender, RoutedEventArgs e) => Move(-1);
    private void OnDown(object? sender, RoutedEventArgs e) => Move(1);

    private void Move(int delta)
    {
        int from = order.SelectedIndex;
        Current.Rows.Move(from, from + delta);
        order.SelectedIndex = from + delta;
        UpdateButtons();
    }

    private void OnRemove(object? sender, RoutedEventArgs e)
    {
        if (order.SelectedIndex >= 0) Current.Rows.RemoveAt(order.SelectedIndex);
        UpdateButtons();
    }

    private void OnSelection(object? sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void UpdateButtons()
    {
        if (target is null || !drafts.ContainsKey(Number)) return;
        int i = order.SelectedIndex;
        this.GetControl<Button>("UpButton").IsEnabled = i > 0;
        this.GetControl<Button>("DownButton").IsEnabled = i >= 0 && i < Current.Rows.Count - 1;
        this.GetControl<Button>("RemoveButton").IsEnabled = i >= 0;
        this.GetControl<Button>("AddButton").IsEnabled = patch.SelectedIndex >= 0;
        this.GetControl<TextBlock>("Pending").Text = drafts.Count > 1 ? "Apply saves all edited targets" : "";
    }

    private void OnApply(object? sender, RoutedEventArgs e)
    {
        var changes = new Dictionary<int, List<UberCall>>();
        foreach (var (number, draft) in drafts)
        {
            var calls = new List<UberCall>(draft.Skips);
            foreach (var row in draft.Rows)
            {
                var bytes = new List<byte>();
                foreach (var token in row.Extra.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!byte.TryParse(token, NumberStyles.HexNumber, null, out byte b))
                    {
                        Error(number, row, "Use hex bytes separated by spaces, such as 02 FF.");
                        return;
                    }
                    bytes.Add(b);
                }
                calls.Add(new UberCall { File = row.File, Bytes = [.. bytes] });
            }
            var original = (initial ?? session.UberCalls(kind, number)).OrderByDescending(c => c.Skip);
            if (calls.SequenceEqual(original, EqualityComparer<UberCall>.Create((x, y) =>
                x!.File == y!.File && x.Skip == y.Skip && x.Bytes.SequenceEqual(y.Bytes)))) continue;
            if (calls.Find(c => !session.HasUberFile(c.File)) is { } missing)
            {
                Error(number, draft.Rows.FirstOrDefault(r => r.File == missing.File), $"Remove or import the missing file {missing.File}.");
                return;
            }
            changes[number] = calls;
        }
        Changes = changes;
        Close();
    }

    private void Error(int number, Row? row, string text)
    {
        target.SelectedIndex = number + 1;
        order.SelectedItem = row;
        var problem = this.GetControl<TextBlock>("Problem");
        problem.Text = text;
        problem.IsVisible = true;
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
