using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using PipeDream.Services;

namespace PipeDream.Ui;

/// <summary>The project’s UberASM patches and their assignments by level, game mode and map.</summary>
public partial class UberAsmWindow : Window
{
    public sealed record AssignmentRow(int Number, string Where, string Summary);

    private static readonly string[] Kinds = ["level", "gamemode", "overworld"];

    private readonly EditorSession session = null!;
    private ListBox assignments = null!;
    private ComboBox kind = null!;
    private TextBlock hint = null!;

    public UberAsmWindow() => AvaloniaXamlLoader.Load(this);

    internal UberAsmWindow(EditorSession session) : this()
    {
        this.session = session;
        files = this.GetControl<TreeView>("FileList");
        files.AddHandler(TreeViewItem.CollapsedEvent, OnCollapse);
        assignments = this.GetControl<ListBox>("Assignments");
        kind = this.GetControl<ComboBox>("KindBox");
        hint = this.GetControl<TextBlock>("Hint");
        Refresh();
    }

    private string Kind => Kinds[Math.Max(0, kind.SelectedIndex)];
    private AssignmentRow? SelectedAssignment => assignments.SelectedItem as AssignmentRow;

    private void Refresh(string? addedPath = null, int? number = null, string? addedName = null)
    {
        RefreshPatches(addedPath, addedName);
        var names = session.UberResourceNames;
        var rows = session.UberNumbers(Kind).Select(n => new AssignmentRow(n, UberAssignmentWindow.Target(Kind, n),
            UberAssignmentWindow.Summary(names, session.UberCalls(Kind, n)))).ToList();
        assignments.ItemsSource = rows;
        assignments.SelectedItem = rows.FirstOrDefault(r => r.Number == number);
        UpdateButtons();
    }

    private void OnSelect(object? sender, SelectionChangedEventArgs e) => UpdateButtons();
    private void OnKind(object? sender, SelectionChangedEventArgs e) { if (assignments is not null) Refresh(); }

    private BundledUber? SelectedPackage => SelectedPatch?.Package ??
        (SelectedFile is { } path ? session.PackageForEntry(path) : null);

    private void UpdateButtons()
    {
        var edit = this.GetControl<Button>("EditButton");
        edit.Content = SelectedPatch?.Package is null ? "Edit…" : "Settings…";
        edit.IsEnabled = EditPath is { } f && f.EndsWith(".asm", StringComparison.OrdinalIgnoreCase);
        var delete = this.GetControl<Button>("DeleteButton");
        delete.IsEnabled = files.SelectedItem is not null;
        delete.Content = SelectedPackage is not null ? "Remove package…"
            : SelectedPatch is { Files.Count: > 1 } ? "Remove patch…" : "Delete";
        this.GetControl<Button>("RunInButton").IsEnabled = RunPath is not null;
        this.GetControl<Button>("EditAssignmentButton").IsEnabled = this.GetControl<Button>("RemoveAssignmentButton").IsEnabled = SelectedAssignment is not null;
    }

    private async void OnBrowse(object? sender, RoutedEventArgs e)
    {
        var browser = new BundledPatchesWindow(session.BundledUberPackages, "Included UberASM",
            "Each package adds editable files and sets up its game modes.");
        if (await browser.ShowDialog<string[]?>(this) is not { Length: > 0 } ids) return;
        foreach (string id in ids)
        {
            hint.Text = session.AddBundledUber(id, out var settings);
            if (settings is null) continue;
            kind.SelectedIndex = Array.IndexOf(Kinds, "gamemode");
            Refresh(settings, UberEntry.All);
        }
    }

    private async void OnNew(object? sender, RoutedEventArgs e)
    {
        var ask = new UberFileWindow("New UberASM file");
        await ask.ShowDialog(this);
        if (ask.Result is not { } path) return;
        hint.Text = session.NewUberFile(path, out var made);
        Refresh(made);
    }

    private async void OnImportFile(object? sender, RoutedEventArgs e)
    {
        var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Add a file to the project's UberASM" });
        if (picked.Count == 0 || picked[0].TryGetLocalPath() is not { } file) return;
        var ask = new UberFileWindow("Import UberASM file", Path.GetFileName(file));
        await ask.ShowDialog(this);
        if (ask.Result is not { } path) return;
        hint.Text = session.ImportUberFile(file, path.Split('/')[0], out var made, ask.PatchName);
        Refresh(made);
    }

    private async void OnImportFolder(object? sender, RoutedEventArgs e)
    {
        var dirs = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose an UberASM folder" });
        if (dirs.Count == 0 || dirs[0].TryGetLocalPath() is not { } dir) return;
        var ask = new TextPromptWindow("Patch name for all files in this folder", new DirectoryInfo(dir).Name)
            { Title = "Import UberASM folder" };
        await ask.ShowDialog(this);
        if (ask.Result is null) return;
        string name = ask.Result.Trim();
        if (name.Length == 0) { hint.Text = "Enter a patch name to import a folder."; return; }
        hint.Text = session.ImportUberFolder(dir, name);
        Refresh(addedName: name);
    }

    private async void OnEdit(object? sender, RoutedEventArgs e)
    {
        if (EditPath is not { } path || !path.EndsWith(".asm", StringComparison.OrdinalIgnoreCase)) return;
        await new BlockEditWindow(path, session.UberText(path) ?? "", text => session.SetUberText(path, text)).ShowDialog(this);
        Refresh();
    }

    /// <summary>A deleted file's source is gone from the project, and from every assignment, so it asks first.</summary>
    private async void OnDelete(object? sender, RoutedEventArgs e)
    {
        if (SelectedPackage is { } pack)
        {
            var remove = new ConfirmWindow("Remove UberASM package",
                $"Remove {pack.Title}? This deletes all {pack.Files.Count} package files, including your edits, and their assignments.", "Remove package");
            await remove.ShowDialog(this);
            if (remove.Confirmed)
            {
                hint.Text = session.RemoveBundledUber(pack);
                Refresh();
            }
            return;
        }
        if (SelectedPatch is { Files.Count: > 1 } patch)
        {
            var remove = new ConfirmWindow("Remove UberASM patch",
                $"Remove {patch.Name}? This deletes all {patch.Count}, including your edits, and their assignments.", "Remove patch");
            await remove.ShowDialog(this);
            if (remove.Confirmed)
            {
                hint.Text = session.RemoveUberPatch(patch.Name);
                Refresh();
            }
            return;
        }
        if (SelectedFile is not { } path) return;
        var ask = new ConfirmWindow("Delete file", $"Delete {path} from the project? This also removes its assignments.", "Delete");
        await ask.ShowDialog(this);
        if (!ask.Confirmed) return;
        hint.Text = session.DeleteUberFile(path);
        Refresh();
    }

    private string? RunPath => SelectedPatch?.Package?.Entry ??
        (SelectedFile is { } file && file.EndsWith(".asm", StringComparison.OrdinalIgnoreCase)
            && file.Split('/')[0] is "level" or "gamemode" or "overworld" ? file : null);

    private async void OnRunIn(object? sender, RoutedEventArgs e)
    {
        if (RunPath is not { } path) return;
        kind.SelectedIndex = Array.IndexOf(Kinds, path.Split('/')[0]);
        int first = session.UberNumbers(Kind).FirstOrDefault(n =>
            session.UberCalls(Kind, n).Any(c => !c.Skip && c.File == path), DefaultTarget);
        await Assign(first, path);
    }

    private int DefaultTarget => Kind == "level" && session.LevelNum is >= 0 and <= 0x1FF ? session.LevelNum : 0;

    private async void OnAssign(object? sender, RoutedEventArgs e) => await Assign(DefaultTarget);

    private async void OnEditAssignment(object? sender, RoutedEventArgs e)
    {
        if (SelectedAssignment is { } row) await Assign(row.Number);
    }

    private async Task Assign(int number, string? file = null)
    {
        var editor = new UberAssignmentWindow(session, Kind, number, file);
        await editor.ShowDialog(this);
        if (editor.Changes is not { Count: > 0 } changes) return;
        foreach (var (target, calls) in changes) hint.Text = session.SetUberCalls(Kind, target, calls);
        if (changes.Count > 1) hint.Text = $"Updated {changes.Count} targets.";
        Refresh(number: editor.Number);
    }

    private void OnRemoveAssignment(object? sender, RoutedEventArgs e)
    {
        if (SelectedAssignment is not { } row) return;
        hint.Text = session.SetUberCalls(Kind, row.Number, []);
        Refresh();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
