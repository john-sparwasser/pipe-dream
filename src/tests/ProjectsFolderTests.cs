using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PipeDream.Ui;
using Xunit;

namespace PipeDream.Tests;

// The session reads its per-user config path from the process environment.
[CollectionDefinition("Projects folder", DisableParallelization = true)]
public class ProjectsFolderCollection { }

[Collection("Projects folder")]
public class ProjectsFolderTests : IDisposable
{
    private readonly string? previous = Environment.GetEnvironmentVariable("PIPEDREAM_CONFIG_DIR");
    private readonly string root = Directory.CreateTempSubdirectory("pd-projects-").FullName;

    public ProjectsFolderTests()
        => Environment.SetEnvironmentVariable("PIPEDREAM_CONFIG_DIR", Path.Combine(root, "config"));

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PIPEDREAM_CONFIG_DIR", previous);
        Directory.Delete(root, true);
    }

    [AvaloniaFact]
    public void first_run_asks_for_both_settings_and_cancel_keeps_them_unset()
    {
        var welcome = new FirstRunWindow(needsFolder: true, needsRom: true);
        welcome.Show();
        Assert.True(welcome.GetControl<StackPanel>("FolderSection").IsVisible);
        Assert.True(welcome.GetControl<StackPanel>("RomSection").IsVisible);
        welcome.Close();
        Assert.Null(welcome.ProjectsFolder);
        Assert.Null(welcome.VanillaRom);
    }

    [AvaloniaFact]
    public void existing_rom_settings_only_need_a_folder_and_preferences_show_the_saved_choice()
    {
        var session = new EditorSession();
        session.SetVanillaRom("smw.smc");
        var welcome = new FirstRunWindow(session.ProjectsFolder is null, session.NeedsVanillaRom);
        Assert.True(welcome.GetControl<StackPanel>("FolderSection").IsVisible);
        Assert.False(welcome.GetControl<StackPanel>("RomSection").IsVisible);
        Assert.False(welcome.GetControl<Button>("SaveButton").IsEnabled);

        Assert.True(session.SetProjectsFolder(root));
        var restarted = new EditorSession();
        Assert.Equal(root, restarted.ProjectsFolder);
        Assert.Equal("smw.smc", restarted.VanillaRomPath);
        var preferences = new PreferencesWindow(restarted);
        Assert.Equal(root, preferences.GetControl<TextBox>("ProjectsPath").Text);
    }

    [Fact]
    public void unavailable_locations_cannot_replace_a_good_choice_or_be_recreated_by_new_project()
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "projects")).FullName;
        var session = new EditorSession();
        Assert.True(session.SetProjectsFolder(folder));
        Assert.False(session.SetProjectsFolder(Path.Combine(root, "absent")));
        Assert.Equal(folder, session.ProjectsFolder);
        Directory.Delete(folder);
        Assert.Null(session.ProjectsFolder);
        Assert.False(session.NewNamedProject("My project", "base.smc"));
        Assert.False(Directory.Exists(folder));
    }

    [AvaloniaFact]
    public void the_name_dialog_suggests_a_free_folder_and_previews_the_new_path()
    {
        Directory.CreateDirectory(Path.Combine(root, "SMW-project"));
        File.WriteAllText(Path.Combine(root, "SMW-project-2"), "keep");
        var window = new NewProjectWindow(root, "SMW.smc");
        window.Show();
        var entry = window.GetControl<TextBox>("ProjectEntry");
        Assert.Equal("SMW-project-3", entry.Text);
        entry.Text = "SMW-project";
        Dispatcher.UIThread.RunJobs();
        var create = window.GetControl<Button>("CreateButton");
        Assert.False(create.IsEnabled);
        entry.Text = "World One";
        Dispatcher.UIThread.RunJobs();
        Assert.True(create.IsEnabled);
        Assert.Equal(Path.Combine(root, "World One"), window.GetControl<TextBlock>("Destination").Text);
        create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("World One", window.ProjectName);
        Assert.False(Directory.Exists(Path.Combine(root, "World One")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("../outside")]
    [InlineData(@"..\outside")]
    [InlineData("/absolute")]
    [InlineData(@"C:\absolute")]
    [InlineData("nested/project")]
    public void project_names_must_be_single_folder_names(string name)
        => Assert.NotNull(EditorSession.ProjectNameProblem(root, name));

    [Fact]
    public void failed_creation_removes_only_its_own_files()
    {
        var session = new EditorSession();
        Assert.True(session.SetProjectsFolder(root));
        var existing = Directory.CreateDirectory(Path.Combine(root, "old"));
        Assert.False(session.NewNamedProject("old", "missing.smc"));
        Assert.False(session.NewNamedProject("new", Path.Combine(root, "missing.smc")));
        Assert.True(Directory.Exists(existing.FullName));
        Assert.Equal(["config", "old"], Directory.GetFileSystemEntries(root).Select(path => Path.GetFileName(path)).Order().ToArray());
    }

    [RealRomFact]
    public void changing_the_folder_only_affects_future_projects()
    {
        var session = new EditorSession();
        Assert.True(session.SetProjectsFolder(root));
        Assert.True(session.NewNamedProject("First", ReferenceRoms.Vanilla), session.Status);
        string original = Path.Combine(root, "First", "project.pdp");
        Assert.Equal(original, session.Project!.FilePath);
        Assert.False(session.NewNamedProject("First", ReferenceRoms.Vanilla));

        string other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
        Assert.True(session.SetProjectsFolder(other));
        Assert.True(session.NewNamedProject("Second", ReferenceRoms.Vanilla), session.Status);
        Assert.Equal(Path.Combine(other, "Second", "project.pdp"), session.Project!.FilePath);
        Assert.True(session.OpenProject(original), session.Status);
        Assert.Equal(other, session.ProjectsFolder);
    }
}
