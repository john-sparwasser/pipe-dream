using Avalonia.Controls;
using PipeDream.Services;

namespace PipeDream.Ui;

// UberAsmWindow — the expandable patch list. The window and assignment commands live in UberAsmWindow.axaml.cs.
public partial class UberAsmWindow
{
    public sealed record FileRow(string Path, string RunsIn, string Size, string? Sa1, string? Sa1Tip);

    public sealed class PatchRow
    {
        internal PatchRow(EditorSession.UberPatchInfo patch)
        {
            Name = patch.Name;
            Package = patch.Package;
            Files = patch.Files.Select(f => new FileRow(f.Path, f.RunsIn, $"{f.Bytes:N0} bytes", f.Sa1, f.Sa1Tip)).ToList();
            RunsIn = string.Join(", ", Files.Select(f => f.RunsIn).Where(s => s.Length > 0).Distinct());
            Size = $"{patch.Files.Sum(f => (long)f.Bytes):N0} bytes";
        }

        public string Name { get; }
        public IReadOnlyList<FileRow> Files { get; }
        public string Count => Files.Count == 1 ? "1 file" : $"{Files.Count} files";
        public string RunsIn { get; }
        public string Size { get; }
        public string? Sa1 => SingleFile?.Sa1;
        public string? Sa1Tip => SingleFile?.Sa1Tip;
        public bool Expanded { get; set; }
        internal BundledUber? Package { get; }
        internal FileRow? SingleFile => Files.Count == 1 ? Files[0] : null;
    }

    private TreeView files = null!;
    private PatchRow? SelectedPatch => files.SelectedItem as PatchRow;
    private string? SelectedFile => (files.SelectedItem as FileRow ?? SelectedPatch?.SingleFile)?.Path;
    private string? EditPath => SelectedPatch?.Package?.Settings ?? SelectedFile;

    private void RefreshPatches(string? addedPath, string? addedName)
    {
        var previous = files.Items.OfType<PatchRow>().Where(p => p.Expanded).Select(p => p.Name).ToHashSet();
        var selected = files.SelectedItem;
        var rows = session.UberPatches.Select(p => new PatchRow(p) { Expanded = previous.Contains(p.Name) }).ToList();
        files.ItemsSource = rows;
        files.SelectedItem = (addedPath, addedName, selected) switch
        {
            ({ } path, _, _) => rows.Find(p => p.Files.Any(f => f.Path == path)),
            (_, { } name, _) => rows.Find(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)),
            (_, _, PatchRow patch) => rows.Find(p => p.Name == patch.Name),
            (_, _, FileRow file) => rows.SelectMany(p => p.Files).FirstOrDefault(f => f.Path == file.Path),
            _ => null
        };
    }

    private void OnCollapse(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        // Never leave Delete targeting a file that the user can no longer see.
        if (e.Source is TreeViewItem { DataContext: PatchRow patch }
            && files.SelectedItem is FileRow file && patch.Files.Contains(file))
            files.SelectedItem = patch;
    }
}
