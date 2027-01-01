using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using PipeDream.Ui;
using PipeDream.Ui.Tests;
using Xunit;

namespace PipeDream.Tests;

public class SpritePropertiesTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("pd-behaviors-").FullName;
    public void Dispose() => Directory.Delete(dir, true);

    [AvaloniaFact]
    public void manual_entry_only_offers_custom_choices_for_assigned_numbers()
    {
        var edit = new SpriteEdit(new(), null, false) { UsesSpriteProperties = true, HasCustomSlot = n => n == 0xC0 };
        var dialog = new SpriteDataWindow(SpriteEdit.At(0x3E, 1, 0, 0, false), edit, placing: true);
        dialog.Show();
        var box = dialog.GetControl<ComboBox>("ExtraBox");
        var label = dialog.GetControl<TextBlock>("BitsLabel");
        var number = dialog.GetControl<TextBox>("NumberBox");
        Assert.Equal("Behavior", label.Text);
        Assert.Equal(2, box.ItemCount);
        Assert.Contains("Silver", box.SelectedItem!.ToString());
        number.Text = "B9";
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("Message 2", box.SelectedItem!.ToString());
        Assert.Equal(2, box.ItemCount);
        number.Text = "C0";
        Dispatcher.UIThread.RunJobs();
        var bit = dialog.GetControl<CheckBox>("ExtraBit");
        Assert.False(box.IsVisible);
        Assert.True(bit.IsVisible);
        Assert.False(dialog.GetControl<TextBox>("BytesBox").IsEnabled);
        bit.IsChecked = true;
        number.Text = "00";
        Dispatcher.UIThread.RunJobs();
        Assert.False(label.IsVisible);
        Assert.False(box.IsVisible);
        Assert.False(bit.IsVisible);
        Assert.False(dialog.GetControl<TextBox>("BytesBox").IsVisible);
        dialog.Close();
    }

    [Fact]
    public void migration_uses_the_correct_axis_and_leaves_existing_extra_bits_alone()
    {
        int Bit(int n, int extra = 0, bool vertical = false, int memory = 0)
            => SpriteProperties.LegacyExtra(new Sprite(0, 1, 2, extra, n), vertical, memory);
        Assert.Equal(0, Bit(9));
        Assert.Equal(1, Bit(9, vertical: true));
        Assert.Equal(1, Bit(0x3E));
        Assert.Equal(0, Bit(0x3E, vertical: true));
        Assert.Equal(0, Bit(0x63));
        Assert.Equal(1, Bit(0x63, vertical: true));
        Assert.Equal(0, Bit(0x64));
        Assert.Equal(1, Bit(0x64, memory: 1));
        Assert.Equal(0, SpriteProperties.LegacyExtra(new Sprite(0, 2, 1, 0, 0x64), false, 1));
        Assert.Equal(3, Bit(0x7B, 3));
        Assert.Equal(0, Bit(0x7B));
        Assert.Equal(2, Bit(0x3E, 2));
        Assert.Equal(1, Bit(9, 1));
    }

    [AsarRomFact]
    public void conversion_preserves_untouched_levels_and_keeps_explicit_choices_after_reopening()
    {
        var p = Project.Create(dir, ReferenceRoms.Vanilla);
        p.Data.SpriteBehaviorsMigrated = false;
        p.Data.Level(0x105).Sprites = [
            ProjectFile.SpriteDto.From(SpriteEdit.At(0x3E, 0, 5, 8, false)),
            ProjectFile.SpriteDto.From(SpriteEdit.At(0xB9, 0, 8, 8, false)),
        ];
        p.Save();
        var session = new EditorSession();
        Assert.True(session.OpenProject(p.FilePath), session.Status);
        session.ShowLevel(0x105);
        var sp = session.Sprites!;
        Assert.True(sp.UsesSpriteProperties);
        var catalog = session.SpriteCatalog().Items;
        foreach (int n in Enumerable.Range(0, 256).Where(n => SpriteProperties.Choices(n) != null))
            Assert.Contains(catalog, item => item.Number == n && !string.IsNullOrWhiteSpace(item.Name));
        Assert.Equal([1, 0], sp.Sprites.Sprites.Select(s => s.Extra));
        sp.Selection.UnionWith([0, 1]);
        Assert.True(sp.MoveSelected(1, 0));
        session.Save();

        var reopened = Project.Open(p.FilePath);
        var (status, path) = RomBuilder.Build(reopened);
        Assert.True(path != null, status);
        var built = Rom.Load(path!);
        var records = SpriteData.Parse(built, 0x105).Sprites;
        Assert.Equal([(6, 1), (9, 0)], records.Select(s => (s.AbsoluteX, s.Extra)));
        Assert.Null(reopened.ValidateBase());
        var original = Rom.Load(p.BaseRomPath);
        int changed = 0;
        for (int level = 0; level < Rom.LevelCount; level++)
        {
            if (level == 0x105) continue;
            var before = SpriteData.Parse(original, level);
            bool vertical = original.IsVerticalMode(original.ReadByte(original.Layer1Pointer(level) + 1));
            var expected = before.Sprites.Select(s => s with
            {
                Extra = SpriteProperties.LegacyExtra(s, vertical, before.SpriteMemory),
                ExtraBytes = s.Number is 0x4C or 0x83 or 0x84 or 0x9D or 0xBC && !s.HasCustomBit
                    ? [(byte)(s.Cell(vertical).X % 4)] : s.ExtraBytes,
            }).ToList();
            changed += expected.Count(s => s.Extra == 1 && SpriteProperties.Choices(s.Number) != null);
            Assert.Equal(expected, SpriteData.Parse(built, level).Sprites);
        }
        Assert.True(changed > 0);
    }

    [Fact]
    public void instance_previews_keep_the_shared_display_tiles_intact()
    {
        SpriteRender.Oam[] Preview(int number, int bit)
        {
            Assert.True(SpriteDisplay.TryGet(number, out var tiles));
            return SpriteOverlay.BehaviorTiles(new Sprite(0, 0, 0, bit, number), tiles);
        }
        Assert.Equal(2, Preview(0x3E, 1)[0].Attr & 14);
        Assert.Equal(6, Preview(0x3E, 0)[0].Attr & 14);
        Assert.Equal(3, Preview(0x63, 0).Length);
        Assert.Equal(5, Preview(0x63, 1).Length);
        Assert.Equal(9, Preview(0x64, 1).Length);
        Assert.Equal(5, Preview(0x64, 0).Length);
        Assert.Equal(64, Preview(0x8F, 0)[0].X - Preview(0x8F, 1)[0].X);
        Assert.Equal(0x1B6, Preview(0xBA, 1)[0].Tile);
    }

    [AsarRomFact]
    public void each_behavior_hook_reads_the_bit_with_position_parity_reversed()
    {
        var p = Project.Create(dir, ReferenceRoms.Vanilla);
        var (status, path) = RomBuilder.Build(p);
        Assert.True(path != null, status);
        var rom = Rom.Load(path!);
        foreach (int bit in new[] { 0, 1 })
        {
            // Stop after the affected code, before unrelated physics and graphics.
            Cpu65816 Run(int start, int end, int y = 0)
            {
                var cpu = new Cpu65816(rom);
                cpu.Ram7F[0xAB10] = (byte)(bit << 2);
                cpu.Sprite(0xE4, 0) = cpu.Sprite(0xD8, 0) = (byte)((1 - bit) << 4);
                cpu.PresetDbr(start >> 16);
                cpu.PresetP(0x30);
                cpu.PresetRegs(0, 0, y);
                int offset = rom.FileOffset(end);
                byte original = rom.Data[offset];
                rom.Data[offset] = 0x60; // RTS
                cpu.CallNear(start, 2000);
                rom.Data[offset] = original;
                return cpu;
            }

            Assert.Equal(bit << 4, Run(0x01856E, 0x018575).Sprite(0x160E, 0));
            Assert.Equal(bit << 4, Run(0x0184CE, 0x0184D5).Sprite(0x151C, 0));
            Assert.Equal(1 - bit, Run(0x01B950, 0x01B95D).Sprite(0x1632, 0));
            Assert.Equal(bit * 8, Run(0x01841B, 0x018434).Sprite(0xB6, 0));
            Assert.Equal(bit, Run(0x01D6D2, 0x01D6E0).Sprite(0x1662, 0));
            Assert.Equal(bit, Run(0x01D6C4, 0x01D6E0).Sprite(0x1662, 0));
            Assert.Equal(5 + bit * 4, Run(0x01DC71, 0x01DC7E).Registers.A & 255);
            Assert.Equal(4 + bit * 4, Run(0x01DCC1, 0x01DCCE).Registers.A & 255);
            Assert.Equal(bit, Run(0x01D6F0, 0x01D711).Sprite(0x157C, 0));
            Assert.Equal(1 - bit, Run(0x018531, 0x01854A).Sprite(0x1534, 0));
            Assert.Equal(bit * 4, Run(0x02F4DA, 0x02F4DE).Registers.A & 255);
            Assert.Equal(bit, Run(0x0183C0, 0x0183C9).Registers.Y);
            Assert.Equal(bit * 9, Run(0x02C3A1, 0x02C3B2).At(0x7E18B9));
            Assert.Equal(bit == 1 ? 2 : 254, Run(0x02D631, 0x02D653).Sprite(0x1602, 0));
            Assert.Equal(bit == 1 ? 16 : 8, Run(0x01B21C, 0x01B229).Sprite(0xB6, 0));
            Assert.Equal(bit + 1, Run(0x038D87, 0x038D93).At(0x7E1426));
            Assert.Equal(bit == 1 ? 63 : 255, Run(0x018328, 0x018334, 63).Sprite(0x1570, 0));
        }
    }

    [AsarRomFact]
    public void spike_top_keeps_its_player_relative_direction_on_both_sides()
    {
        var p = Project.Create(dir, ReferenceRoms.Vanilla);
        var original = Rom.Load(p.BaseRomPath);
        var (status, path) = RomBuilder.Build(p);
        Assert.True(path != null, status);
        var built = Rom.Load(path!);
        static int[] Init(Rom rom, byte x)
        {
            var cpu = new Cpu65816(rom);
            cpu.At(0x7E0094) = x;
            cpu.Sprite(0xE4, 0) = 0x80;
            cpu.PresetDbr(1);
            cpu.PresetP(0x30);
            cpu.CallNear(0x0183F2, 2000);
            return [cpu.Sprite(0xC2, 0), cpu.Sprite(0x151C, 0), cpu.Sprite(0x164A, 0),
                    cpu.Sprite(0xAA, 0), cpu.Sprite(0xB6, 0)];
        }
        foreach (byte x in new byte[] { 0x10, 0xF0 })
            Assert.Equal(Init(original, x), Init(built, x));
    }
}
