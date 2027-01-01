using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PipeDream.Ui;
using Xunit;

namespace PipeDream.Ui.Tests;

public class SpriteExtraBitsTests
{
    private static MainWindow Open()
    {
        Program.RomPath = ReferenceRoms.Vanilla;
        var w = new MainWindow();
        w.Show();
        w.GetControl<TabStrip>("PaletteTabs").SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        return w;
    }

    [AvaloniaFact]
    public void ordinary_sprites_hide_the_fields_and_goal_tape_exits_stay_independent()
    {
        if (!File.Exists(ReferenceRoms.Vanilla)) return;
        var w = Open();
        var c = w.GetControl<LevelView>("Canvas");
        var sp = c.Sprites!;
        var list = w.GetControl<ListBox>("SpriteList");
        list.SelectedIndex = 0;
        var next = w.GetControl<ComboBox>("NextSpriteBits");
        var selected = w.GetControl<ComboBox>("SelectedSpriteBits");
        Assert.False(next.IsVisible);
        Assert.False(w.GetControl<CheckBox>("NextExtraBit").IsVisible);
        Assert.False(w.GetControl<TextBox>("NextBytesBox").IsVisible);
        w.GetControl<CheckBox>("LoadedOnly").IsChecked = false;
        list.SelectedItem = list.ItemsSource!.Cast<CatalogRow>().First(i => i.Number == Sprite.GoalTape);
        Assert.Equal(4, next.ItemCount);
        Assert.Equal(0, next.SelectedIndex);
        Assert.False(selected.IsEffectivelyVisible);
        int start = sp.Sprites.Sprites.Count;
        for (int extra = 0; extra < 2; extra++)
        {
            next.SelectedIndex = extra;
            var p = c.TranslatePoint(new Point((80 + 64 * extra) * c.Zoom, 96 * c.Zoom), w)!.Value;
            w.MouseDown(p, MouseButton.Right);
            w.MouseUp(p, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(extra, sp.Sprites.Sprites[start + extra].Extra);
        }

        var (x0, y0, x1, y1) = sp.PixelRect(start);
        var hit = c.TranslatePoint(new Point((x0 + x1) * c.Zoom / 2, (y0 + y1) * c.Zoom / 2), w)!.Value;
        w.MouseDown(hit, MouseButton.Left);
        w.MouseUp(hit, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.True(selected.IsEffectivelyVisible);
        Assert.Equal(4, selected.ItemCount);
        Assert.Equal(0, selected.SelectedIndex);
        next.SelectedIndex = 0;
        selected.SelectedIndex = 1;
        Assert.Equal(1, sp.Sprites.Sprites[start].Extra);
        Assert.Equal(0, next.SelectedIndex);
        next.SelectedIndex = 3;
        w.GetControl<CheckBox>("LoadedOnly").IsChecked = true;
        Assert.Equal(3, c.CatalogSpriteData.Extra);
        Assert.Equal(3, next.SelectedIndex);
        Assert.Equal(4, next.ItemCount);
        w.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, sp.Sprites.Sprites[start].Extra);
        Assert.False(selected.IsEffectivelyVisible);
        w.Close();
    }

    [AvaloniaFact]
    public void insert_key_prepares_a_goal_tape_and_cancel_keeps_the_previous_choice()
    {
        if (!File.Exists(ReferenceRoms.Vanilla)) return;
        var w = Open();
        var canvas = w.GetControl<LevelView>("Canvas");
        int before = canvas.Sprites!.Sprites.Sprites.Count;
        w.KeyPressQwerty(PhysicalKey.Insert, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        var dlg = Assert.IsType<SpriteDataWindow>(Assert.Single(w.OwnedWindows));
        dlg.GetControl<TextBox>("NumberBox").Text = "7B";
        Dispatcher.UIThread.RunJobs();
        var bits = dlg.GetControl<ComboBox>("ExtraBox");
        bits.SelectedIndex = 3;
        Assert.Contains("Exit", bits.SelectedItem!.ToString());
        dlg.GetControl<Button>("Apply").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Sprite.GoalTape, canvas.CatalogSprite);
        Assert.Equal(3, canvas.CatalogSpriteData.Extra);
        Assert.Null(canvas.CatalogSpriteData.Bytes);
        w.GetControl<Button>("NextSpriteData").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var second = Assert.Single(w.OwnedWindows);
        second.GetControl<ComboBox>("ExtraBox").SelectedIndex = 0;
        second.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, canvas.CatalogSpriteData.Extra);
        Assert.Equal(before, canvas.Sprites.Sprites.Sprites.Count);
        w.Close();
    }

    [Fact]
    public void changing_a_selection_preserves_positions_and_resizes_each_record_in_one_undo_step()
    {
        var data = new SpriteData();
        var edit = new SpriteEdit(data, null, false) { EntrySize = (extra, n) => extra == 3 ? 3 + n : 5 };
        edit.Place(1, 20, 38, 2, [0xA1, 0xB1]);
        edit.Place(3, 22, 40, 2, [0xA2, 0xB2]);
        edit.Selection.UnionWith([0, 1]);
        Assert.False(edit.SetSelectedExtraBits(2));
        Assert.False(edit.SetSelectedExtraBits(4));
        Assert.True(edit.SetSelectedExtraBits(3));
        Assert.Equal(3, edit.UndoDepth);
        Assert.Equal([0xA1], data.Sprites[0].ExtraBytes);
        Assert.Equal([0xA2, 0xB2, 0], data.Sprites[1].ExtraBytes);
        Assert.Equal((22, 40), data.Sprites[1].Cell(false));
        Assert.True(edit.Undo());
        Assert.Equal([0xA1, 0xB1], data.Sprites[0].ExtraBytes);
        Assert.All(data.Sprites, s => Assert.Equal(2, s.Extra));
        Assert.True(edit.Redo());
        Assert.All(data.Sprites, s => Assert.Equal(3, s.Extra));
    }

    [AsarFact]
    public void the_project_config_sizes_new_and_edited_custom_records_before_the_first_build()
    {
        if (!File.Exists(ReferenceRoms.Vanilla)) return;
        var session = new EditorSession();
        string dir = Directory.CreateTempSubdirectory("pipedream-extra-").FullName;
        Assert.True(session.NewProject(Path.Combine(dir, "proj"), ReferenceRoms.Vanilla), session.Status);
        session.NewCustomSprite("test", "sprite", out _);
        var config = PixiConfig.Parse(session.CustomSpriteConfig("test")!);
        config.ExtraBytes = 2;
        config.ExtraBytesSet = 3;
        session.SetCustomSpriteConfig("test", config.ToJson());
        session.SetCustomSpriteSlots("test", "1A, 105:B0, 7B");
        session.ShowLevel(0x105);
        var sp = session.Sprites!;
        Assert.True(sp.HasCustomSlot(0x1A));
        Assert.True(sp.HasCustomSlot(0xB0));
        Assert.False(sp.HasCustomSlot(Sprite.GoalTape));
        Assert.False(sp.HasCustomSlot(0x1B));
        Assert.Equal(7, sp.EntrySize(2, 0xB0));
        Assert.Equal(3, sp.EntrySize(3, Sprite.GoalTape));
        sp.Place(0x1A, 12, 9, 2);
        Assert.Equal([0, 0], sp.Sprites.Sprites[^1].ExtraBytes);
        sp.Place(0x1A, 13, 9, 2, [7, 9]);
        sp.Selection.Add(sp.Sprites.Sprites.Count - 1);
        Assert.True(sp.SetSelectedExtraBits(3));
        Assert.Equal([7, 9, 0], sp.Sprites.Sprites[^1].ExtraBytes);
        session.Save();
        var saved = Project.Open(session.Project!.FilePath);
        var (status, path) = RomBuilder.Build(saved);
        Assert.True(path is not null, status);
        var records = SpriteData.Parse(Rom.Load(path), 0x105).Sprites;
        Assert.Equal([7, 9, 0], records.Single(s => s.Number == 0x1A && s.Extra == 3).ExtraBytes);
        Assert.Equal([0, 0], records.Single(s => s.Number == 0x1A && s.Extra == 2).ExtraBytes);

        // At this position a raw 3 would terminate the sprite list early.
        saved.Data.Level(0x105).Sprites.Add(ProjectFile.SpriteDto.From(SpriteEdit.At(0x1A, 3, 256, 31, false)));
        var (error, badPath) = RomBuilder.Build(saved);
        Assert.Null(badPath);
        Assert.Contains("encode as $FF", error);
    }
}
