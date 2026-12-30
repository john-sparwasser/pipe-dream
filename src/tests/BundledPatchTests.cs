using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace PipeDream.Tests;

public class BundledPatchTests
{
    private const string Collision = "sprite-collision.asm";

    [AsarFact]
    public void block_duplication_fix_uses_the_original_column_and_corrects_both_bounce_rows()
    {
        var patch = BundledPatch.All.Single(p => p.Name == "block-duplication-fix.asm");
        Assert.Equal("Prevent block duplication", patch.Title);
        foreach (bool sa1 in new[] { false, true })
        {
            var rom = TestRom.Create(size: sa1 ? 0x400000 : 0x100000);
            if (sa1) rom.Data[0x7FD5] = 0x23;
            var result = PatchInsert.Apply(rom, new() { Name = patch.Name, Source = patch.Source });
            Assert.True(result.Ok, string.Join("\n", result.Errors));

            // Stop at the original game's continuation after each hook.
            foreach (int address in new[] { 0x019302, 0x0195AB, 0x0195BF, 0x0195E6, 0x0195E9 })
                rom.Data[rom.FileOffset(address)] = 0x6B; // RTL
            var cpu = new Cpu65816(rom);
            int slot = cpu.SpriteSlots - 1;
            cpu.PresetRegs(0, slot, 0);
            cpu.At(0x7E1693) = 0x25;
            cpu.Sprite(0xE4, slot) = 0x27;
            cpu.CallLong(0x0192FC, 50);
            Assert.Equal(0x25, cpu.At(0x7E1868));
            cpu.Sprite(0xE4, slot) = 0x28; // The unsticking code pushed the sprite across a column.
            cpu.CallLong(0x0195A6, 50);
            Assert.Equal(0x2F, cpu.Registers.A & 0xFF);
            Assert.Equal(0, cpu.At(0x7E1929));

            // The two-pixel correction must carry into the high byte at a screen boundary.
            cpu.Sprite(0xD8, slot) = 0xFE;
            cpu.Sprite(0x14D4, slot) = 1;
            cpu.CallLong(0x0195B4, 50);
            Assert.Equal(0x0200, cpu.At(0x7E0098) | cpu.At(0x7E0099) << 8);

            cpu.Sprite(0xD8, slot) = 0x18;
            cpu.Sprite(0x9E, slot) = 0x0C;
            cpu.CallLong(0x0195E0, 50);
            Assert.Equal(0x0200, cpu.At(0x7E0098) | cpu.At(0x7E0099) << 8);
            cpu.Sprite(0x9E, slot) = 0x0D;
            cpu.CallLong(0x0195E0, 50);
            Assert.Equal(0x0120, cpu.At(0x7E0098) | cpu.At(0x7E0099) << 8);
        }
    }

    [AsarFact]
    public void prevent_wall_clips_installs_its_three_calls_and_skips_the_old_correction()
    {
        var patch = BundledPatch.All.Single(p => p.Name == "prevent-wall-clips.asm");
        Assert.Equal("Prevent wall clips", patch.Title);
        var rom = TestRom.Create(size: 0x100000);
        var result = PatchInsert.Apply(rom, new() { Name = patch.Name, Source = patch.Source });
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        foreach (int hook in new[] { 0x00E9F6, 0x00EC7E, 0x00ED1C })
        {
            Assert.Equal(0x22, rom.ReadByte(hook)); // JSL to the patch's freecode
            int target = rom.Map.SnesToPc(rom.ReadValue(hook + 1, 3));
            Assert.InRange(target, 0x80000, rom.ActualRomSize - 1);
        }
        Assert.Equal(0x0A80, rom.ReadValue(0x00EA16, 2));
    }

    [AsarFact]
    public void the_24_tweaks_assemble_individually_in_the_browser_order_on_both_mappings()
    {
        int[] ids = [7, 9, 21, 31, 32, 33, 34, 36, 37, 39, 47, 49, 53, 57, 68, 69, 79, 82, 91, 108, 119, 198, 202, 344];
        var tweaks = BundledPatch.All.Where(p => ids.Any(id => p.Name.StartsWith($"{id:D3}-", StringComparison.Ordinal))).ToList();
        Assert.Equal(ids, tweaks.Select(p => int.Parse(p.Name[..3])).Order());

        foreach (bool sa1 in new[] { false, true })
        {
            var rom = TestRom.Create(size: sa1 ? 0x400000 : 0x100000);
            if (sa1) rom.Data[rom.HeaderOffset + 0x7FD5] = 0x23;
            foreach (var patch in tweaks)
            {
                var result = PatchInsert.Apply(rom, new() { Name = patch.Name, Source = patch.Source });
                Assert.True(result.Ok, string.Join("\n", result.Errors));
            }
            Assert.Equal(0x00A2, rom.ReadValue(0x009DFA, 2)); // one player
            Assert.Equal(0x0FA9, rom.ReadValue(0x01858E, 2)); // Fishbone timer
            Assert.Equal(sa1 ? 21 : 11, rom.ReadByte(0x02A0B9));
            Assert.Equal(0x34, rom.ReadByte(0x00913F));
            Assert.Equal(0xF4, rom.ReadByte(0x009170));
        }
    }

    [AsarFact]
    public void the_start_palette_fix_leaves_already_correct_bytes_alone()
    {
        var rom = TestRom.Create();
        rom.Data[rom.FileOffset(0x00913F)] = 0x34;
        rom.Data[rom.FileOffset(0x009170)] = 0xF4;
        var patch = BundledPatch.All.Single(p => p.Name == "119-start-text-palette.asm");
        var result = PatchInsert.Apply(rom, new() { Name = patch.Name, Source = patch.Source });
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.All(result.Written, block => Assert.Equal(0x7FDC, rom.Map.SnesToPc(block.Snes)));
    }

    [Fact]
    public void standalone_patches_have_distinct_names_and_catalogue_text()
    {
        var patches = BundledPatch.All;
        Assert.Contains(patches, p => p.Name == Collision);
        Assert.Equal(patches.Count, patches.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var p in patches)
        {
            Assert.Matches(@"^[a-zA-Z0-9_-]+\.asm$", p.Name);
            Assert.Equal(p.Title, PatchInsert.Description(p.Name, p.Source));
            Assert.NotEmpty(p.Description);
            Assert.DoesNotMatch(@"(?im)^\s*inc(src|bin)\b", p.Source);
        }
    }

    [AvaloniaFact]
    public void bundled_patches_open_without_editor_problems()
    {
        foreach (var patch in BundledPatch.All)
        {
            var editor = new Ui.BlockEditWindow(patch.Name, patch.Source, _ => { });
            var problems = editor.GetControl<TextBlock>("Problems");
            Assert.True(problems.Text == "", $"{patch.Name} — {ToolTip.GetTip(problems)}");
            editor.Close();
        }
    }

    [AvaloniaFact]
    public void the_window_adds_an_editable_copy_and_keeps_disabled_or_edited_copies()
    {
        var dir = Directory.CreateTempSubdirectory("pipedream-patches-");
        string rom = Path.Combine(dir.FullName, "base.sfc");
        File.WriteAllBytes(rom, TestRom.CreateWithLevel().Rom.Data);
        var s = new EditorSession();
        Assert.True(s.NewProject(Path.Combine(dir.FullName, "proj"), rom), s.Status);
        var w = new Ui.PatchesWindow(s);
        w.Show();
        try
        {
            Ui.BundledPatchesWindow Browse()
            {
                w.GetControl<Button>("BrowseButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                return w.OwnedWindows.OfType<Ui.BundledPatchesWindow>().Single();
            }

            CheckBox CollisionBox(Window browser) => browser.GetVisualDescendants().OfType<CheckBox>()
                .Single(b => b.DataContext is EditorSession.BundledPatchInfo { Name: Collision });

            var browser = Browse();
            Assert.False(browser.GetControl<Button>("AddButton").IsEnabled);
            var box = CollisionBox(browser);
            Assert.Equal("Sprite collision optimization", box.Content);
            Assert.Contains(browser.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text == s.BundledPatches.Single(p => p.Name == Collision).Description);
            box.IsChecked = true;
            Assert.True(browser.GetControl<Button>("AddButton").IsEnabled);
            Assert.Empty(s.Patches);
            browser.GetControl<Button>("CancelButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(s.Patches);

            browser = Browse();
            Assert.False(CollisionBox(browser).IsChecked);
            CollisionBox(browser).IsChecked = true;
            browser.GetControl<Button>("AddButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(Assert.Single(s.Patches).Enabled);
            Assert.True(s.HasUnsavedWork);
            Assert.Equal(Collision, Assert.IsType<Ui.PatchesWindow.Row>(w.GetControl<ListBox>("List").SelectedItem).Name);
            string source = s.PatchSource(Collision)!;
            Assert.Contains("PairLoop:", source);
            s.SetPatchEnabled(Collision, false);
            s.SetPatchSource(Collision, "; my changes");
            browser = Browse();
            Assert.True(CollisionBox(browser).IsChecked);
            Assert.False(CollisionBox(browser).IsEnabled);
            Assert.False(browser.GetControl<Button>("AddButton").IsEnabled);
            browser.Close();
            Dispatcher.UIThread.RunJobs();
            s.AddBundledPatch(Collision, out var duplicate);
            Assert.Null(duplicate);
            Assert.False(Assert.Single(s.Patches).Enabled);
            s.Save();
            var saved = Assert.Single(Project.Open(s.Project!.FilePath).Data.Patches);
            Assert.Equal("; my changes", saved.Source);
            Assert.False(saved.Enabled);
            s.DeletePatch(Collision);
            s.AddBundledPatch(Collision, out var restored);
            Assert.Equal(Collision, restored);
            Assert.Equal(source, s.PatchSource(Collision));
        }
        finally { w.Close(); }
    }

    [AvaloniaFact]
    public async Task searching_keeps_checks_even_when_their_rows_are_hidden()
    {
        var owner = new Window();
        owner.Show();
        try
        {
            var patches = new EditorSession().BundledPatches;
            var browser = new Ui.BundledPatchesWindow(patches);
            var result = browser.ShowDialog<string[]>(owner);
            Dispatcher.UIThread.RunJobs();
            var search = browser.GetControl<TextBox>("Search");
            var summary = browser.GetControl<TextBlock>("Summary");
            var boxes = browser.GetVisualDescendants().OfType<CheckBox>().ToArray();
            Assert.True(search.IsVisible);

            var description = boxes[0].GetVisualDescendants().OfType<TextBlock>()
                .Single(t => t.Text == patches[0].Description);
            var point = description.TranslatePoint(new Point(8, 5), browser)!.Value;
            browser.MouseDown(point, MouseButton.Left);
            browser.MouseUp(point, MouseButton.Left);
            Assert.True(boxes[0].IsChecked);

            search.Text = "  SPRITE-COLLISION.asm ";
            Dispatcher.UIThread.RunJobs();
            var match = Assert.Single(boxes, b => b.IsEffectivelyVisible);
            Assert.Equal("Sprite collision optimization", match.Content);
            match.IsChecked = true;
            Assert.Equal("2 selected · 1 hidden by search", summary.Text);
            search.Text = "does not exist";
            Dispatcher.UIThread.RunJobs();
            var empty = browser.GetControl<StackPanel>("Empty");
            Assert.True(empty.IsVisible);
            empty.GetVisualDescendants().OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(empty.IsVisible);
            Assert.True(boxes[0].IsChecked);
            Assert.True(match.IsChecked);
            Assert.Equal("2 selected", summary.Text);

            search.Text = patches[0].Title;
            Dispatcher.UIThread.RunJobs();
            browser.GetControl<Button>("AddButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal([patches[0].Name, Collision], await result);
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task the_browser_returns_only_new_checks_in_catalogue_order()
    {
        var owner = new Window();
        owner.Show();
        try
        {
            var browser = new Ui.BundledPatchesWindow([
                new("a.asm", "A", "First", false),
                new("b.asm", "B", "Already added", true),
                new("c.asm", "C", "Third", false),
            ]);
            var result = browser.ShowDialog<string[]>(owner);
            Dispatcher.UIThread.RunJobs();
            var boxes = browser.GetVisualDescendants().OfType<CheckBox>().ToArray();
            var add = browser.GetControl<Button>("AddButton");
            boxes[2].IsChecked = true;
            boxes[2].IsChecked = false;
            Assert.False(add.IsEnabled);
            boxes[2].IsChecked = true;
            boxes[0].IsChecked = true;
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(["a.asm", "c.asm"], await result);
        }
        finally { owner.Close(); }
    }

    [AsarFact]
    public void the_saved_optimization_builds_on_a_prepared_base_and_can_be_switched_off()
    {
        if (!File.Exists(ReferenceRoms.Vanilla)) return;
        string dir = Directory.CreateTempSubdirectory("pipedream-patches-").FullName;
        var s = new EditorSession();
        Assert.True(s.NewProject(Path.Combine(dir, "proj"), ReferenceRoms.Vanilla), s.Status);
        var project = s.Project!;
        var original = File.ReadAllBytes(project.BaseRomPath);
        s.AddBundledPatch(Collision, out var made);
        Assert.Equal(Collision, made);
        Assert.Empty(s.Sa1Summary(on: true));
        s.Save();
        var copy = Project.Open(project.FilePath);
        var (_, plain) = RomBuilder.Build(copy);
        Assert.NotNull(plain);
        var firstBuild = File.ReadAllBytes(plain);
        var (status, path) = RomBuilder.Build(copy);
        Assert.NotNull(path);
        Assert.Equal(firstBuild, File.ReadAllBytes(path));
        Assert.DoesNotContain("skipped", status);
        var built = Rom.Load(path);
        Assert.Equal(0xF9, built.ReadByte(0x01A420)); // early X test
        Assert.False(PatchInsert.Apply(built, copy.Data.Patches.Single()).Ok);
        Assert.Equal(original, File.ReadAllBytes(project.BaseRomPath));
        s.SetPatchEnabled(Collision, false);
        var (_, off) = RomBuilder.Build(project);
        Assert.NotNull(off);
        Assert.Equal(Rom.Load(project.BaseRomPath).ReadByte(0x01A420), Rom.Load(off).ReadByte(0x01A420));
    }

    [AsarFact]
    public void the_optimization_keeps_the_sa1_slot_loop_on_a_lunar_magic_save()
    {
        if (!File.Exists(ReferenceRoms.Sa1LevelSave)) return;
        var rom = Rom.Load(ReferenceRoms.Sa1LevelSave);
        var patch = BundledPatch.All.Single(p => p.Name == Collision);
        int loop = rom.ReadValue(0x01A4B0, 4);
        var result = PatchInsert.Apply(rom, new() { Name = patch.Name, Source = patch.Source });
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Equal(0xA4B04C, rom.ReadValue(0x01A443, 3)); // JMP $A4B0
        Assert.Equal(loop, rom.ReadValue(0x01A4B0, 4));
    }
}
