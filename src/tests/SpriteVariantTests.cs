using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PipeDream.Ui;
using PipeDream.Ui.Tests;
using Xunit;

namespace PipeDream.Tests;

public class SpriteVariantTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("pd-variants-").FullName;
    public void Dispose() => Directory.Delete(dir, true);

    [Fact]
    public void new_placements_and_number_changes_default_to_the_first_option_in_any_column()
    {
        var edit = new SpriteEdit(new(), null, false) { UsesSpriteProperties = true };
        Assert.True(edit.Place(0x4C, 7, 8));
        Assert.Equal([0], edit.Sprites.Sprites[0].ExtraBytes);
        Assert.True(edit.SetData(0, 0x83, 1, null));
        Assert.Equal([0], edit.Sprites.Sprites[0].ExtraBytes);
        Assert.True(edit.SetData(0, 0x83, 3, [0xFF, 0xAB]));
        Assert.Equal([0xFF, 0xAB], edit.Sprites.Sprites[0].ExtraBytes);
    }

    [AvaloniaFact]
    public void a_vanilla_block_shows_only_contents_even_when_a_custom_sprite_shares_its_number()
    {
        var edit = new SpriteEdit(new(), null, false) { UsesSpriteProperties = true, HasCustomSlot = n => n == 0x4C };
        var dialog = new SpriteDataWindow(SpriteEdit.At(0x4C, 0, 5, 8, false, [3]), edit);
        dialog.Show();
        var box = dialog.GetControl<ComboBox>("ExtraBox");
        Assert.Equal(["Fish", "Goomba", "Shell-less Koopa", "Green Koopa"],
            box.Items.Cast<object>().Select(item => item.ToString()));
        Assert.Equal(3, box.SelectedIndex);
        Assert.False(dialog.GetControl<CheckBox>("ExtraBit").IsVisible);
        Assert.False(dialog.GetControl<TextBox>("BytesBox").IsVisible);
        dialog.Close();
    }

    [AvaloniaFact]
    public void manual_choices_keep_custom_bits_separate_from_the_four_contents()
    {
        var edit = new SpriteEdit(new(), null, false)
        {
            UsesSpriteProperties = true, HasCustomSlot = n => n == 0x4C,
            EntrySize = (extra, n) => extra == 3 ? 6 : 5
        };
        var dialog = new SpriteDataWindow(SpriteEdit.At(0x4C, 2, 5, 8, false, [0x10, 0x20]), edit);
        dialog.Show();
        var box = dialog.GetControl<ComboBox>("ExtraBox");
        var bytes = dialog.GetControl<TextBox>("BytesBox");
        var bit = dialog.GetControl<CheckBox>("ExtraBit");
        Assert.False(box.IsVisible);
        Assert.True(bit.IsVisible);
        Assert.False(bit.IsChecked);
        Assert.Equal("10 20", bytes.Text);
        bytes.Text = "7F 80";
        bit.IsChecked = true;
        Assert.Equal("7F 80 00", bytes.Text);
        bytes.Text = "11 22";
        Dispatcher.UIThread.RunJobs();
        Assert.False(dialog.GetControl<Button>("Apply").IsEnabled);
        bytes.Text = "11 22 33";
        bit.IsChecked = false;
        Assert.Equal("7F 80", bytes.Text);
        bit.IsChecked = true;
        Assert.Equal("11 22 33", bytes.Text);
        dialog.GetControl<TextBox>("NumberBox").Text = "84";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, box.ItemCount);
        Assert.False(bit.IsVisible);
        Assert.False(bytes.IsVisible);
        box.SelectedIndex = 3;
        Assert.Equal("1-Up", box.SelectedItem!.ToString());
        dialog.GetControl<Button>("Apply").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var record = dialog.Applied!.Value;
        Assert.Equal((0x84, 0), (record.Number, record.Extra));
        Assert.Equal([3], record.ExtraBytes);
    }

    [AvaloniaFact]
    public async Task custom_controls_keep_the_next_placement_separate_from_the_selected_record()
    {
        if (!Asar.Available || !File.Exists(ReferenceRoms.Vanilla)) return;
        var session = new EditorSession();
        Assert.True(session.NewProject(Path.Combine(dir, "controls"), ReferenceRoms.Vanilla), session.Status);
        session.NewCustomSprite("test", "sprite", out _);
        var config = PixiConfig.Parse(session.CustomSpriteConfig("test")!);
        config.ExtraBytes = 2;
        config.ExtraBytesSet = 3;
        session.SetCustomSpriteConfig("test", config.ToJson());
        session.SetCustomSpriteSlots("test", "4C");
        session.Save();
        var saved = Program.RomPath;
        try
        {
            Program.RomPath = null;
            var w = new MainWindow();
            w.Show();
            // A headless window skips startup dialogs and project loading.
            var open = typeof(MainWindow).GetMethod("OpenProjectPath",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            await (Task)open.Invoke(w, [session.Project!.FilePath])!;
            Dispatcher.UIThread.RunJobs();
            w.GetControl<TabStrip>("PaletteTabs").SelectedIndex = 1;
            w.GetControl<CheckBox>("LoadedOnly").IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            var list = w.GetControl<ListBox>("SpriteList");
            var rows = list.ItemsSource!.Cast<CatalogRow>().Where(r => r.Number == 0x4C).ToList();
            var next = w.GetControl<ComboBox>("NextSpriteBits");
            var bit = w.GetControl<CheckBox>("NextExtraBit");
            var bytes = w.GetControl<TextBox>("NextBytesBox");
            list.SelectedItem = rows.First(r => r.Item.Extra == 0);
            Assert.Equal(4, next.ItemCount);
            Assert.False(bit.IsVisible);
            Assert.False(bytes.IsVisible);
            list.SelectedItem = rows.First(r => r.Item.Extra == 2);
            Assert.False(next.IsVisible);
            Assert.True(bit.IsVisible);
            Assert.Equal("00 00", bytes.Text);
            bytes.Focus();
            bytes.Text = "A0 1B";
            w.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            bit.IsChecked = true;
            Assert.Equal("A0 1B 00", bytes.Text);
            bytes.Text = "DE AD 42";
            CheckPlacement(w);
            w.Close();
        }
        finally { Program.RomPath = saved; }
    }

    private static void CheckPlacement(MainWindow w)
    {
        var canvas = w.GetControl<LevelView>("Canvas");
        var sp = canvas.Sprites!;
        var point = canvas.TranslatePoint(new Point(80 * canvas.Zoom, 96 * canvas.Zoom), w)!.Value;
        foreach (var button in new[] { MouseButton.Right, MouseButton.Left })
        {
            w.MouseDown(point, button);
            w.MouseUp(point, button);
            Dispatcher.UIThread.RunJobs();
        }
        var bit = w.GetControl<CheckBox>("SelectedExtraBit");
        var bytes = w.GetControl<TextBox>("SelectedBytesBox");
        Assert.False(w.GetControl<ComboBox>("SelectedSpriteBits").IsVisible);
        Assert.True(bit.IsChecked);
        Assert.Equal("DE AD 42", bytes.Text);
        bit.IsChecked = false;
        Assert.Equal("DE AD", bytes.Text);
        bytes.Focus();
        bytes.Text = "A5";
        w.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal("DE AD", bytes.Text);
        bytes.Text = "A5 07";
        w.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal([0xA5, 7], sp.Sprites.Sprites[^1].ExtraBytes);
        Assert.Equal(2, sp.Sprites.Sprites[^1].Extra);
        Assert.Equal(3, canvas.CatalogSpriteData.Extra);
        Assert.Equal([0xDE, 0xAD, 0x42], canvas.CatalogSpriteData.Bytes);
        Assert.True(sp.Undo());
        Assert.Equal([0xDE, 0xAD], sp.Sprites.Sprites[^1].ExtraBytes);
    }

    [AsarRomFact]
    public void older_projects_seed_from_the_physical_column_once_and_keep_moved_copies_independent()
    {
        var p = Project.Create(dir, ReferenceRoms.Vanilla);
        Assert.True(p.Data.SpriteBehaviorsMigrated); // previous release already migrated binary options
        var state = p.Data.Level(0x105);
        state.Sprites = [
            ProjectFile.SpriteDto.From(SpriteEdit.At(0x4C, 0, 7, 8, false)),
            ProjectFile.SpriteDto.From(SpriteEdit.At(0x4C, 0, 8, 8, false)),
            ProjectFile.SpriteDto.From(SpriteEdit.At(0x9D, 1, 9, 8, false)),
            ProjectFile.SpriteDto.From(SpriteEdit.At(0xBC, 0, 10, 8, false, [0])),
        ];
        var vertical = p.Data.Level(0x106);
        vertical.Header = "000A000000";
        vertical.Sprites.Add(ProjectFile.SpriteDto.From(SpriteEdit.At(0x83, 0, 6, 3, true)));
        p.Save();
        var session = new EditorSession();
        Assert.True(session.OpenProject(p.FilePath), session.Status);
        session.ShowLevel(0x105);
        var edit = session.Sprites!;
        Assert.Equal([3, 0, 1, 0], edit.Sprites.Sprites.Select(s => (int)s.ExtraBytes![0]));
        Assert.Equal([2], session.Project!.Data.Level(0x106).Sprites[0].ExtraBytes);
        edit.Selection.UnionWith([0, 1]);
        Assert.True(edit.SetSelectedVariant(2));
        Assert.True(edit.Undo());
        Assert.Equal([3], edit.Sprites.Sprites[0].ExtraBytes);
        Assert.True(edit.Redo());
        edit.Selection.UnionWith([0, 1]);
        Assert.True(edit.DuplicateSelected(12, 8));
        Assert.True(edit.SetSelectedVariant(0));
        Assert.True(edit.MoveSelected(1, 0));
        session.Save();
        var reopened = Project.Open(p.FilePath);
        var (status, path) = RomBuilder.Build(reopened);
        Assert.True(path != null, status);
        var rom = Rom.Load(path!);
        Assert.Equal([(7, 2), (8, 2), (13, 0), (14, 0)], SpriteData.Parse(rom, 0x105).Sprites
            .Where(s => s.Number == 0x4C).Select(s => (s.AbsoluteX, (int)s.ExtraBytes![0])));
        Assert.Null(reopened.ValidateBase());
    }

    [AsarRomFact]
    public void pre_v10_level_number_mirror_survives_the_size_table()
    {
        var p = Project.Create(dir, ReferenceRoms.Vanilla);
        File.Copy(ReferenceRoms.Vanilla, p.BaseRomPath, true);
        Assert.Null(RomPrep.PrepInPlace(p.BaseRomPath, version: 1));
        p.Data.BaseRom.PrepVersion = 1;
        p.Data.BaseRom.Sha256 = RomHash.HeaderlessSha256File(p.BaseRomPath);
        var (status, path) = RomBuilder.Build(p);
        Assert.True(path != null, status);
        var rom = Rom.Load(path!);
        Assert.Equal(4, rom.SpriteEntrySize(0, 0x4C));
        var cpu = new Cpu65816(rom);
        cpu.At(0x7E000E) = 5;
        cpu.At(0x7E000F) = 1;
        cpu.PresetP(0x20);
        cpu.CallLong(RomPrep.SpriteStub, 100);
        Assert.Equal(5, cpu.At(0x7E010B));
        Assert.Equal(1, cpu.At(0x7E010C));
        Assert.Equal(rom.SpritePointer(0x105) >> 16, cpu.At(0x7E00D0));
    }
}
