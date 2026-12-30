using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PipeDream.Services;
using PipeDream.Ui;
using Xunit;

namespace PipeDream.Tests;

public class AssignmentTests
{
    private static EditorSession Create(string dir)
    {
        string rom = Path.Combine(dir, "base.sfc");
        File.WriteAllBytes(rom, TestRom.CreateWithLevel().Rom.Data);
        var s = new EditorSession();
        Assert.True(s.NewProject(Path.Combine(dir, "p"), rom), s.Status);
        return s;
    }

    private static void Click(Window w, string name)
    {
        var button = w.GetControl<Button>(name);
        Assert.True(button.IsEnabled, name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void assign_by_patch_name_stage_multiple_targets_and_keep_order_bytes_and_skips_on_reopen()
    {
        string dir = Directory.CreateTempSubdirectory("pd-assign-").FullName;
        var s = Create(dir);
        Directory.CreateDirectory(Path.Combine(dir, "level"));
        File.WriteAllText(Path.Combine(dir, "level", "waves.asm"), "main:\n    RTL\n");
        s.Project!.Data.Uber.FreeRam = 0x7FB000;
        Assert.Equal("imported 1 file(s) and 0 assignments", s.ImportUberFolder(dir, "Ocean currents"));
        Assert.Equal(0x7FB000, s.Project.Data.Uber.FreeRam);
        s.NewUberFile("level/Wind", out _);
        s.NewUberFile("level/Camera", out _);
        s.SetUberCalls("level", UberEntry.All, [new() { File = "level/Camera.asm" }]);
        s.SetUberCalls("level", 0x105, [new() { File = "level/Wind.asm", Bytes = [2] }]);
        var w = new UberAsmWindow(s);
        w.Show();
        Dispatcher.UIThread.RunJobs();
        var tree = w.GetControl<TreeView>("FileList");
        tree.SelectedItem = tree.Items.OfType<UberAsmWindow.PatchRow>().Single(p => p.Name == "Ocean currents");
        Click(w, "RunInButton");
        var editor = Assert.Single(w.OwnedWindows.OfType<UberAssignmentWindow>());
        var target = editor.GetControl<ComboBox>("TargetBox");
        target.SelectedItem = "Level 000";
        target.Focus();
        Dispatcher.UIThread.RunJobs();
        foreach (char key in "105") editor.KeyTextInput(key.ToString());
        Assert.Equal("Level 105", target.SelectedItem);
        Assert.Equal("Ocean currents", editor.GetControl<ComboBox>("PatchBox").SelectedItem);
        Assert.Single(editor.GetControl<StackPanel>("Defaults").Children.OfType<CheckBox>()).IsChecked = false;
        Click(editor, "AddButton");
        Click(editor, "UpButton");
        var order = editor.GetControl<ListBox>("Order");
        Assert.Equal(["Ocean currents", "Wind"], order.Items.Cast<UberAssignmentWindow.Row>().Select(r => r.Name));
        var entry = order.GetVisualDescendants().OfType<TextBox>().First(t => string.IsNullOrEmpty(t.Text));
        entry.Text = "GG";
        target.SelectedItem = "Level 106";
        Click(editor, "AddButton");
        Click(editor, "ApplyButton");
        Assert.Equal("Level 105", target.SelectedItem);
        Assert.True(editor.GetControl<TextBlock>("Problem").IsVisible);
        Assert.Empty(s.UberCalls("level", 0x106));
        order.GetVisualDescendants().OfType<TextBox>().Single(t => t.Text == "GG").Text = "0A FF";
        Click(editor, "ApplyButton");
        Assert.Empty(w.OwnedWindows);
        w.Close();
        s.Save();
        Assert.True(s.OpenProject(s.Project.FilePath), s.Status);
        var saved = s.UberCalls("level", 0x105);
        Assert.True(saved[0].Skip);
        Assert.Equal("level/Camera.asm", saved[0].File);
        Assert.Equal("level/waves.asm", saved[1].File);
        Assert.Equal([10, 255], saved[1].Bytes);
        Assert.Equal([2], saved[2].Bytes);
        Assert.Equal("level/waves.asm", Assert.Single(s.UberCalls("level", 0x106)).File);
    }

    [AvaloniaFact]
    public void cancelling_an_edit_keeps_the_original_assignment()
    {
        var s = Create(Directory.CreateTempSubdirectory("pd-cancel-").FullName);
        s.NewUberFile("overworld/Camera", out _);
        s.SetUberCalls("overworld", 6, [new() { File = "overworld/Camera.asm", Bytes = [7] }]);
        var editor = new UberAssignmentWindow(s, "overworld", 6);
        editor.Show();
        Assert.Equal(8, editor.GetControl<ComboBox>("TargetBox").ItemCount);
        editor.GetControl<ListBox>("Order").SelectedIndex = 0;
        Click(editor, "RemoveButton");
        editor.Close();
        Assert.Null(editor.Changes);
        Assert.Equal([7], Assert.Single(s.UberCalls("overworld", 6)).Bytes);
    }

    [AvaloniaFact]
    public void sprites_pick_valid_slots_by_scope_and_type()
    {
        string dir = Directory.CreateTempSubdirectory("pd-slots-").FullName;
        var s = Create(dir);
        Directory.CreateDirectory(Path.Combine(dir, "cluster"));
        File.WriteAllText(Path.Combine(dir, "cluster", "Sparkle.asm"), "RTL");
        File.WriteAllText(Path.Combine(dir, "cluster", "_header.asm"), "; header");
        s.ImportPixiFolder(dir);
        Assert.Equal("Sparkle", Assert.Single(s.CustomSprites).Name);
        s.NewCustomSprite("Hopper", "sprite", out _);
        var window = new CustomSpritesWindow(s);
        window.Show();
        var list = window.GetControl<ListBox>("List");
        list.SelectedIndex = 0;
        Click(window, "SlotsButton");
        var slots = Assert.Single(window.OwnedWindows.OfType<SpriteSlotsWindow>());
        var slot = slots.GetControl<ComboBox>("Slot");
        Assert.Equal(192, slot.ItemCount);
        slot.SelectedItem = "1A";
        Click(slots, "AddButton");
        slots.GetControl<ComboBox>("Scope").SelectedItem = "Level 105";
        Assert.Equal(16, slot.ItemCount);
        Assert.Equal("B0", slot.SelectedItem);
        Click(slots, "AddButton");
        Assert.Empty(s.SpriteSlotOwners);
        Click(slots, "ApplyButton");
        Assert.Equal(["105:B0", "1A"], s.CustomSprites[0].Slots);
        list.SelectedIndex = 1;
        Click(window, "SlotsButton");
        slots = Assert.Single(window.OwnedWindows.OfType<SpriteSlotsWindow>());
        Assert.Equal(PixiImport.ListLength("cluster"), slots.GetControl<ComboBox>("Slot").ItemCount);
        Click(slots, "AddButton");
        Click(slots, "ApplyButton");
        Assert.Equal("cluster 00", Assert.Single(s.CustomSprites[1].Slots));
        window.Close();
    }

    [AvaloniaFact]
    public void music_folders_can_supply_unassigned_songs_and_effects_use_separate_port_and_slot_fields()
    {
        string dir = Directory.CreateTempSubdirectory("pd-audio-").FullName;
        var s = Create(dir);
        Directory.CreateDirectory(Path.Combine(dir, "music"));
        File.WriteAllText(Path.Combine(dir, "music", "test.mml"), "; test");
        s.ImportAmkFolder(dir);
        Assert.Empty(Assert.Single(s.MusicSongs).Number);
        s.SetSongNumber("test.mml", 0x29, false);
        Assert.Equal((0x29, false), s.SongNumber("test.mml"));
        var dialog = new SongNumberWindow("test.txt");
        dialog.Show();
        dialog.GetControl<TextBox>("Entry").Text = "22";
        dialog.GetControl<RadioButton>("LocalButton").IsChecked = true;
        dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Apply")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(("1DFC", 0x22), dialog.EffectSlot);
    }
}
