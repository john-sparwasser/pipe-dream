using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;

namespace PipeDream.Ui;

/// <summary>Ask only for missing settings. Browsing changes nothing until Save.</summary>
public partial class FirstRunWindow : Window
{
    /// <summary>The chosen path, or null when skipped.</summary>
    public string? VanillaRom { get; private set; }
    public string? ProjectsFolder { get; private set; }

    private TextBlock chosenLabel = null!, verdict = null!;
    private Button save = null!;
    private string? picked, folder;

    public FirstRunWindow()
    {
        AvaloniaXamlLoader.Load(this);
        // Resolved explicitly, not through the XAML name generator: its fields are only assigned
        // by an InitializeComponent this window does not call, so they would all be null.
        chosenLabel = this.GetControl<TextBlock>("ChosenFile");
        verdict = this.GetControl<TextBlock>("Verdict");
        save = this.GetControl<Button>("SaveButton");
    }

    internal FirstRunWindow(bool needsFolder, bool needsRom) : this()
    {
        this.GetControl<StackPanel>("FolderSection").IsVisible = needsFolder;
        this.GetControl<StackPanel>("RomSection").IsVisible = needsRom;
    }

    internal static async Task<string?> PickProjectsFolder(Window owner)
    {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose where to save new Pipe Dream projects", AllowMultiple = false,
        });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private async void OnBrowseFolder(object? sender, RoutedEventArgs e)
    {
        if (await PickProjectsFolder(this) is not { } path) return;
        folder = path;
        this.GetControl<TextBlock>("ChosenFolder").Text = path;
        save.IsEnabled = true;
    }

    private async void OnBrowse(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Locate an unedited Super Mario World ROM",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("SNES ROM") { Patterns = ["*.smc", "*.sfc"] }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        picked = path;
        chosenLabel.Text = Path.GetFileName(path);
        verdict.Text = EditorSession.DescribeRom(path);
        save.IsEnabled = true;
    }

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        VanillaRom = picked;
        ProjectsFolder = folder;
        Close();
    }

    private void OnSkip(object? sender, RoutedEventArgs e) => Close();
}
