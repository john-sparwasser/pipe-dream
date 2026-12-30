using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PipeDream.Services;
using PipeDream.Ui;
using Xunit;

namespace PipeDream.Tests;

/// <summary>UberASM's window and level assignments in Level Properties (reference/UBERASM_PORT.md, phase 3).</summary>
public class UberWindowTests
{
    private static readonly RoutedEventArgs Click = new(Button.ClickEvent);

    private static EditorSession Project()
    {
        var s = new EditorSession();
        Assert.True(s.NewProject(Path.Combine(Directory.CreateTempSubdirectory("pd-uberwin-").FullName, "p"), ReferenceRoms.Vanilla), s.Status);
        s.NewUberFile("level/waves", out _);
        s.NewUberFile("level/star.asm", out _);
        s.NewUberFile("gamemode/gm.asm", out _);
        return s;
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void lines_are_set_in_list_txts_own_syntax()
    {
        if (!File.Exists(ReferenceRoms.Vanilla)) return;
        var s = Project();
        Assert.Equal("Updated assignments for level 105", s.SetUberLine("level", 0x105, "waves.asm : 01 (@300), -star.asm"));
        Assert.Equal("waves.asm : 01 2C 01, -star.asm", s.UberLine("level", 0x105));
        Assert.Equal("\"zz\" is not an extra byte", s.SetUberLine("level", 0x105, "waves.asm : zz"));
        Assert.Equal("level/gone.asm is not in the project", s.SetUberLine("level", 0x106, "gone.asm"));
        Assert.Equal("Cleared assignments for level 105", s.SetUberLine("level", 0x105, ""));
        Assert.Equal("a file is in level/, gamemode/, overworld/, library/, routines/ or other/ (\"level/waves.asm\")", s.NewUberFile("waves.asm", out _));
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void run_in_adds_a_file_to_the_levels_it_names()
    {
        if (!File.Exists(ReferenceRoms.Vanilla)) return;
        var s = Project();
        Assert.Equal("level/waves.asm runs in level 105", s.RunUberFileIn("level/waves.asm", "105"));
        Assert.Equal("level/star.asm runs in level 105, 106, *", s.RunUberFileIn("level/star.asm", "105, 106 *"));
        s.RunUberFileIn("level/waves.asm", "105");                                       // already there: not twice
        Assert.Equal("waves.asm, star.asm", s.UberLine("level", 0x105));
        Assert.Equal("gamemode/gm.asm runs in gamemode 14", s.RunUberFileIn("gamemode/gm.asm", "14"));
        Assert.Equal("\"200\" is not a level number (hex) or *", s.RunUberFileIn("level/waves.asm", "200"));
        Assert.Equal("which levels? A number (hex), several, or *", s.RunUberFileIn("level/waves.asm", " "));
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void a_new_file_is_placed_by_picking_its_kind_not_typing_a_folder()
    {
        var w = new UberFileWindow("New UberASM file");
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var kinds = w.GetControl<ComboBox>("FolderBox");
        Assert.Equal(["Level code", "Game mode code", "Overworld code", "Library", "Shared routine", "Other"], kinds.ItemsSource!.Cast<string>());
        kinds.SelectedIndex = 3;
        Assert.StartsWith("Shared code or data", w.GetControl<TextBlock>("About").Text);
        w.GetControl<TextBox>("NameBox").Text = "math";
        w.GetLogicalDescendants().OfType<Button>().First(b => b.Content as string == "OK").RaiseEvent(Click);
        Assert.Equal("library/math", w.Result);                                        // NewUberFile adds the .asm

        var import = new UberFileWindow("Import as", "waves.asm");
        import.Show();
        Assert.True(import.GetControl<TextBox>("NameBox").IsReadOnly);                // an imported file keeps its name
        var patch = import.GetControl<TextBox>("PatchNameBox");
        Assert.Equal("waves", patch.Text);
        var ok = import.GetLogicalDescendants().OfType<Button>().First(b => b.Content as string == "OK");
        patch.Text = "  ";
        ok.RaiseEvent(Click);
        Assert.Null(import.Result);
        patch.Text = "  Ocean currents  ";
        ok.RaiseEvent(Click);
        Assert.Equal("level/waves.asm", import.Result);
        Assert.Equal("Ocean currents", import.PatchName);
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void the_window_groups_assignments_by_target()
    {
        if (!File.Exists(ReferenceRoms.Vanilla)) return;
        var s = Project();
        s.SetUberLine("level", UberEntry.All, "star.asm");
        s.SetUberLine("level", 0x105, "waves.asm");
        s.SetUberLine("gamemode", 0x14, "gm.asm");
        var w = new UberAsmWindow(s);
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var tree = w.GetControl<TreeView>("FileList");
        var patches = tree.Items.Cast<UberAsmWindow.PatchRow>().ToList();
        Assert.Equal(["gm", "star", "waves"], patches.Select(p => p.Name));
        Assert.All(patches, p => Assert.False(p.Expanded));
        var files = patches.Select(p => Assert.Single(p.Files));
        Assert.Equal([("gamemode/gm.asm", "game mode 14"), ("level/star.asm", "All levels"), ("level/waves.asm", "level 105")], files.Select(f => (f.Path, f.RunsIn)));
        var lines = w.GetControl<ListBox>("Assignments");
        Assert.Equal([("All levels", "star"), ("Level 105", "waves")], ((System.Collections.IEnumerable)lines.ItemsSource!).Cast<UberAsmWindow.AssignmentRow>().Select(l => (l.Where, l.Summary)));
        w.GetControl<ComboBox>("KindBox").SelectedIndex = 1;                         // game modes
        Assert.Equal(["Game mode 14"], ((System.Collections.IEnumerable)lines.ItemsSource!).Cast<UberAsmWindow.AssignmentRow>().Select(l => l.Where));

        Assert.False(w.GetControl<Button>("RemoveAssignmentButton").IsEnabled);
        lines.SelectedIndex = 0;
        w.GetControl<Button>("RemoveAssignmentButton").RaiseEvent(Click);
        Assert.Empty(s.UberNumbers("gamemode"));
        Assert.Equal("Cleared assignments for gamemode 14", w.GetControl<TextBlock>("Hint").Text);
        w.Close();
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void named_imports_survive_reopening_and_expand_into_the_original_files()
    {
        var dir = Directory.CreateTempSubdirectory("pd-uber-groups-").FullName;
        var rom = Path.Combine(dir, "base.sfc");
        File.WriteAllBytes(rom, TestRom.CreateWithLevel().Rom.Data);
        Directory.CreateDirectory(Path.Combine(dir, "level"));
        Directory.CreateDirectory(Path.Combine(dir, "library"));
        File.WriteAllText(Path.Combine(dir, "list.txt"), "level:\n105 waves.asm\n");
        File.WriteAllText(Path.Combine(dir, "level", "waves.asm"), "main:\n    RTL\n");
        File.WriteAllBytes(Path.Combine(dir, "library", "table.bin"), [1, 2]);
        var helper = Path.Combine(dir, "helper.asm");
        File.WriteAllText(helper, "    RTL\n");

        var s = new EditorSession();
        Assert.True(s.NewProject(Path.Combine(dir, "p"), rom), s.Status);
        s.ImportUberFolder(dir, "Ocean currents");
        s.ImportUberFile(helper, "routines", out _, "Ocean currents");
        s.NewUberFile("level/Wind", out _);
        s.SetUberLine("level", 0x105, "waves.asm, Wind.asm");
        s.Save();
        Assert.True(s.OpenProject(s.Project!.FilePath), s.Status);

        var window = new UberAsmWindow(s);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var tree = window.GetControl<TreeView>("FileList");
        var ocean = Assert.IsType<UberAsmWindow.PatchRow>(tree.Items[0]);
        Assert.Equal(["Ocean currents", "Wind"], tree.Items.Cast<UberAsmWindow.PatchRow>().Select(p => p.Name));
        Assert.Equal(["level/waves.asm", "library/table.bin", "routines/helper.asm"], ocean.Files.Select(f => f.Path));
        Assert.Equal("level 105", ocean.RunsIn);
        var group = Assert.IsType<TreeViewItem>(tree.ContainerFromItem(ocean));
        Assert.False(group.IsExpanded);
        group.IsExpanded = true;
        Dispatcher.UIThread.RunJobs();
        tree.SelectedItem = ocean.Files[1];
        Assert.False(window.GetControl<Button>("EditButton").IsEnabled);
        tree.SelectedItem = ocean.Files[0];
        Assert.True(window.GetControl<Button>("RunInButton").IsEnabled);
        window.GetControl<ComboBox>("KindBox").SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        group = Assert.IsType<TreeViewItem>(tree.ContainerFromIndex(0));
        Assert.True(group.IsExpanded);
        Assert.Equal("level/waves.asm", Assert.IsType<UberAsmWindow.FileRow>(tree.SelectedItem).Path);
        group.IsExpanded = false;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Ocean currents", Assert.IsType<UberAsmWindow.PatchRow>(tree.SelectedItem).Name);
        Assert.False(window.GetControl<Button>("RunInButton").IsEnabled);
        window.GetControl<Button>("DeleteButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var confirm = Assert.Single(window.OwnedWindows.OfType<ConfirmWindow>());
        Assert.Equal(4, s.UberFiles.Count);
        confirm.GetControl<Button>("Action").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Wind", Assert.Single(s.UberPatches).Name);
        Assert.Equal("Wind.asm", s.UberLine("level", 0x105));
        Assert.Equal("level/Wind.asm", Assert.Single(s.Project.Data.Uber.PatchNames).Key);
        window.Close();
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void level_properties_stages_the_level_assignments_until_apply()
    {
        if (!File.Exists(ReferenceRoms.Vanilla)) return;
        var s = Project();
        s.ShowLevel(0x105);
        s.SetUberCalls("level", UberEntry.All, [new() { File = "level/star.asm" }]);
        var dlg = new LevelPropertiesWindow(s.Header!.Value, s.MainEntrance!.Value, false, LevelChoices.Default, s);
        dlg.Show();
        void Press(Button b)
        {
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
        Press(dlg.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == "Assign patches…"));
        var editor = Assert.Single(dlg.OwnedWindows.OfType<UberAssignmentWindow>());
        Assert.False(editor.GetControl<ComboBox>("TargetBox").IsVisible);
        editor.GetControl<ComboBox>("PatchBox").SelectedItem = "waves";
        Press(editor.GetControl<Button>("AddButton"));
        Press(editor.GetControl<Button>("ApplyButton"));
        Assert.Empty(s.UberCalls("level", 0x105));
        Assert.Null(dlg.AppliedUber);
        Press(dlg.GetLogicalDescendants().OfType<Button>().First(b => b.Content as string == "Apply"));
        Assert.Equal("level/waves.asm", Assert.Single(dlg.AppliedUber!).File);
    }
}
