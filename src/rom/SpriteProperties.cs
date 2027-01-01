namespace PipeDream;

/// <summary>Vanilla behaviors in spritedriver/properties.asm. Values 2 and 3 in the
/// editor still select the custom sprite with the same number.</summary>
internal static class SpriteProperties
{
    internal static (string Clear, string Set)? Choices(int number) => number switch
    {
        0x09 => ("High bounce", "Low bounce"),
        0x1E => ("Normal", "Fishing"),
        >= 0x22 and <= 0x25 => ("Behind net", "In front of net"),
        0x3A or 0x3B => ("Vertical", "Horizontal"),
        0x3C or 0xA5 or 0xA6 => ("Start left", "Start right"),
        0x3E => ("Blue switch", "Silver switch"),
        0x4D or 0x4E => ("Chase player", "Run and jump"),
        0x63 => ("Short platform", "Long platform"),
        0x64 => ("Short rope", "Long rope"),
        >= 0x65 and <= 0x68 => ("Start right", "Start left"),
        0x73 => ("Flashing cape", "Yellow cape"),
        0x8C => ("Exit with smoke", "Side exit only"),
        0x8F => ("8 tiles apart", "4 tiles apart"),
        0x94 => ("Whistle only", "Call Super Koopas"),
        0x9E or 0xA3 or 0xE0 => ("Clockwise", "Counterclockwise"),
        0xA4 => ("Slow", "Fast"),
        0xAD or 0xC1 => ("Down first", "Up first"),
        0xB1 => ("Create blocks", "Eat blocks"),
        0xB9 => ("Message 1", "Message 2"),
        0xBA => ("Count from 4", "Count from 1"),
        _ => null,
    };

    // Only for records that predate explicit choices. Never infer a bit when moving or saving.
    internal static int LegacyExtra(Sprite s, bool vertical, int memory)
    {
        if (s.Extra != 0 || Choices(s.Number) is null) return s.Extra;
        var (x, y) = s.Cell(vertical);
        return s.Number switch
        {
            0x09 => y & 1,
            0x63 => 1 - (x & 1),
            // Memory 01 reserves slots 6/7 according to the scroll-axis cell ($02A909).
            // Other headers depend on slot availability. Use the highest eligible slot.
            0x64 when memory == 1 => s.XNibble & 1,
            0x64 => memory is 0 or 0x0B or 0x11 or 0x12 ? 0 : 1,
            0xE0 => s.XNibble & 1, // the group copies $00 into each child's X even in a vertical level
            _ => x & 1,
        };
    }

    /// <summary>Prep carries SMW's original three-byte records. Set only bit 2
    /// in the private working copy, including levels the user has never opened.</summary>
    internal static void ConvertBase(Rom rom)
    {
        rom.UsesSpriteProperties = true;
        var visited = new HashSet<int>();
        for (int level = 0; level < Rom.LevelCount; level++)
        {
            int ptr = rom.SpritePointer(level);
            if (!visited.Add(ptr)) continue;
            var list = SpriteData.Parse(rom, level);
            bool vertical = rom.IsVerticalMode(rom.ReadByte(rom.Layer1Pointer(level) + 1));
            int p = rom.FileOffset(ptr) + 1;
            foreach (var s in list.Sprites)
            {
                if (s.Extra == 0 && LegacyExtra(s, vertical, list.SpriteMemory) == 1)
                    rom.Data[p] |= 4;
                p += 3;
            }
        }
    }
}
