using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PipeDream.Services;
using PipeDream.Ui;
using Xunit;

namespace PipeDream.Tests;

public class BundledUberTests
{
    private const string Retry = "retry-system", Entry = "gamemode/retry_gm.asm", Settings = "retry_config/settings_global.asm";

    private static EditorSession NewProject()
    {
        string dir = Directory.CreateTempSubdirectory("pd-uber-").FullName;
        string rom = Path.Combine(dir, "base.sfc");
        File.WriteAllBytes(rom, TestRom.CreateWithLevel().Rom.Data);
        var session = new EditorSession();
        Assert.True(session.NewProject(Path.Combine(dir, "proj"), rom), session.Status);
        return session;
    }

    [AvaloniaFact]
    public void the_browser_adds_editable_retry_files_and_preserves_other_game_modes()
    {
        var s = NewProject();
        s.NewUberFile("gamemode/other.asm", out _);
        s.SetUberLine("gamemode", UberEntry.All, "other.asm : 01");
        s.SetUberLine("gamemode", 0x14, "other.asm");
        var window = new UberAsmWindow(s);
        window.Show();
        try
        {
            void Click(Button button)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
            }
            Click(window.GetControl<Button>("BrowseButton"));
            var browser = window.OwnedWindows.OfType<BundledPatchesWindow>().Single();
            Assert.False(browser.GetControl<TextBox>("Search").IsVisible);
            Assert.Contains(browser.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == Settings && t.IsEffectivelyVisible);
            var box = browser.GetVisualDescendants().OfType<CheckBox>().Single(b =>
                b.DataContext is EditorSession.BundledPatchInfo { Name: Retry });
            box.IsChecked = true;
            Assert.Null(s.UberText(Entry));
            Click(browser.GetControl<Button>("AddButton"));
            var list = window.GetControl<TreeView>("FileList");
            var retry = Assert.IsType<UberAsmWindow.PatchRow>(list.SelectedItem);
            Assert.Equal("Retry System v2.2.0", retry.Name);
            Assert.Equal(66, retry.Files.Count);
            Assert.False(retry.Expanded);
            Assert.Equal("Settings…", window.GetControl<Button>("EditButton").Content);
            Assert.True(window.GetControl<Button>("EditButton").IsEnabled);
            Click(window.GetControl<Button>("EditButton"));
            var editor = Assert.Single(window.OwnedWindows.OfType<BlockEditWindow>());
            Assert.Contains(Settings, editor.Title);
            editor.Close();
            Dispatcher.UIThread.RunJobs();
            retry = Assert.IsType<UberAsmWindow.PatchRow>(list.SelectedItem);
            Assert.Equal(1, window.GetControl<ComboBox>("KindBox").SelectedIndex);
            Assert.Equal("other.asm : 01, retry_gm.asm", s.UberLine("gamemode", UberEntry.All));
            Assert.True(s.BundledUberPackages.Single(p => p.Name == Retry).InProject);
            Assert.Empty(AsmLint.Check(s.UberText(Settings)!));
            s.SetUberText(Settings, "; edited");
            s.AddBundledUber(Retry, out var duplicate);
            Assert.Null(duplicate);
            Assert.Equal("; edited", s.UberText(Settings));
            var group = Assert.IsType<TreeViewItem>(list.ContainerFromItem(retry));
            group.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            list.SelectedItem = retry.Files.Single(f => f.Path == Entry);
            Click(window.GetControl<Button>("DeleteButton"));
            var confirm = window.OwnedWindows.OfType<ConfirmWindow>().Single();
            Assert.NotNull(s.UberText(Entry));
            Click(confirm.GetControl<Button>("Action"));
            Assert.Equal("gamemode/other.asm", Assert.Single(s.UberFiles).Path);
            Assert.Equal("other.asm : 01", s.UberLine("gamemode", UberEntry.All));
            Assert.Equal("other.asm", s.UberLine("gamemode", 0x14));
        }
        finally { window.Close(); }
    }

    [Fact]
    public void older_projects_still_group_the_complete_package_without_modifying_the_project()
    {
        var s = NewProject();
        s.AddBundledUber(Retry, out _);
        s.NewUberFile("level/waves", out _);
        s.Project!.Data.Uber.PatchNames.Clear();
        s.Save();
        Assert.True(s.OpenProject(s.Project.FilePath), s.Status);
        var patches = s.UberPatches;
        Assert.Equal(["Retry System v2.2.0", "waves"], patches.Select(p => p.Name));
        Assert.Equal(66, patches[0].Files.Count);
        Assert.Empty(s.Project.Data.Uber.PatchNames);
        Assert.False(s.HasUnsavedWork);
    }

    [Fact]
    public void a_path_conflict_leaves_the_project_untouched()
    {
        var s = NewProject();
        s.NewUberFile("library/Retry.asm", out _);
        s.Save();
        Assert.Contains("already in the project", s.AddBundledUber(Retry, out var made));
        Assert.Null(made);
        Assert.Single(s.UberFiles);
        Assert.Empty(s.UberNumbers("gamemode"));
        Assert.False(s.HasUnsavedWork);
    }

    [AsarFact]
    public void a_saved_package_builds_and_restores_smws_data_bank_after_retry_startup()
    {
        if (!File.Exists(ReferenceRoms.Vanilla)) return;
        var s = new EditorSession();
        string dir = Directory.CreateTempSubdirectory("pd-retry-").FullName;
        Assert.True(s.NewProject(Path.Combine(dir, "proj"), ReferenceRoms.Vanilla), s.Status);
        s.AddBundledUber(Retry, out var settings);
        Assert.Equal(Settings, settings);
        Assert.True(s.HasUnsavedWork);
        s.SetUberText(Settings, s.UberText(Settings)!.Replace("!default_prompt_type = 1", "!default_prompt_type = 2"));
        s.Save();
        var copy = Project.Open(s.Project!.FilePath);
        Assert.Equal(66, copy.Data.Uber.Files.Count);
        Assert.Equal(4096, copy.Data.Uber.Files["retry_config/gfx/prompt1.bin"].Length);
        Assert.Contains("!default_prompt_type = 2", System.Text.Encoding.UTF8.GetString(copy.Data.Uber.Files[Settings]));
        var (status, path) = RomBuilder.Build(copy);
        Assert.True(path is not null, status);
        Assert.DoesNotContain("skipped", status);
        var rom = Rom.Load(copy.BaseRomPath);
        var r = UberInsert.Insert(rom, copy.Data);
        Assert.True(r.Ok, string.Join("\n", r.Errors));
        var cpu = new Cpu65816(rom);
        cpu.CallLong(r.Labels!["GameModeInitDispatch"]);
        Assert.Equal(42069, cpu.Ram7F[0xB42A] | cpu.Ram7F[0xB42B] << 8); // Retry WRAM canary
        Assert.Equal(0, cpu.Registers.DBR);

        var lives = BundledPatch.All.Single(p => p.Name == "009-no-life-loss.asm");
        var result = PatchInsert.Apply(rom, new() { Name = lives.Name, Source = lives.Source });
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.All(result.Written, block => Assert.Equal(0x7FDC, rom.Map.SnesToPc(block.Snes)));
    }
}
