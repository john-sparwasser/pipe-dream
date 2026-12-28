using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace PipeDream.Ui;

/// <summary>
/// The startup chooser: nothing is editable until a project is open, so the first thing the
/// editor asks is which one. Closing it without choosing leaves the empty editor up — the File
/// menu can do everything this window can, so it is a shortcut, not a gate.
/// </summary>
public partial class StartWindow : Window
{
    /// <summary>Exactly one of these is set when a choice was made; all stay unset on dismiss.</summary>
    public bool CreateNew { get; private set; }
    public bool OpenExisting { get; private set; }
    public string? OpenRecent { get; private set; }

    public StartWindow() => AvaloniaXamlLoader.Load(this);

    /// <param name="problem">Why the last attempt did not open anything — shown here because the
    /// status line is not on screen yet, and a chooser that silently reappears reads as a bug.</param>
    public StartWindow(IReadOnlyList<string> recentProjects, string? problem = null) : this()
    {
        if (problem is not null) { var t = this.GetControl<TextBlock>("Problem"); t.Text = problem; t.IsVisible = true; }
        var list = this.GetControl<StackPanel>("RecentList");
        if (recentProjects.Count > 0) this.GetControl<TextBlock>("Heading").Text = "Recent projects";
        foreach (string path in recentProjects)
        {
            var b = new Button
            {
                Content = new RecentProject(path),
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                Padding = new Avalonia.Thickness(12, 8),
            };
            ToolTip.SetTip(b, path);
            b.Click += (_, _) => { OpenRecent = path; Close(); };
            list.Children.Add(b);
        }
    }

    private void OnNew(object? sender, RoutedEventArgs e) { CreateNew = true; Close(); }
    private void OnOpen(object? sender, RoutedEventArgs e) { OpenExisting = true; Close(); }
}

/// <summary>The chooser and File menu share a label. New projects all have the same
/// file name (project.pdp), so the containing folder identifies the project.</summary>
internal sealed record RecentProject(string FilePath)
{
    private string Folder => Path.GetDirectoryName(FilePath) ?? "";
    public string Name => Path.GetFileName(Folder) is { Length: > 0 } name
        ? name : Path.GetFileNameWithoutExtension(FilePath);
    public string Location => Path.GetFileName(FilePath).Equals("project.pdp", StringComparison.OrdinalIgnoreCase)
        ? Path.GetDirectoryName(Folder) ?? Folder : FilePath;
}
