namespace PipeDream;

/// <summary>Vanilla behaviors in spritedriver/properties.asm. Values 2 and 3 in the
/// editor still select the custom sprite with the same number.</summary>
internal static class SpriteProperties
{
    // These sprites used the low two bits of the X cell. Their first extra
    // byte now holds that index. Both vanilla bit patterns use the same size.
    // Block previews use the same vanilla thumbnail numbers as Map16Tiles.
    internal sealed record Variant(string Label, string[] Options, int[]? BlockSpawns = null);
    internal static readonly IReadOnlyDictionary<int, Variant> Variants = MakeVariants();

    private static Dictionary<int, Variant> MakeVariants()
    {
        var flying = new Variant("Contents", ["Coin", "Fire flower", "Cape feather", "1-Up"],
                                 [0x21, 0x75, 0x77, 0x78]);
        return new()
        {
            [0x4C] = new("Contents", ["Fish", "Goomba", "Shell-less Koopa", "Green Koopa"],
                         [0x15, 0x0F, 0x00, 0x04]),
            [0x83] = flying,
            [0x84] = flying,
            [0x9D] = new("Contents", ["Goomba", "Bob-omb", "Fish", "Mushroom"]),
            // SMW dispatches both 1 and 3 to $038A54. Preserve either on a round trip.
            [0xBC] = new("Behavior", ["Stationary", "Breathe fire", "Jump", "Breathe fire (3)"]),
        };
    }

    internal static bool UsesByte(int number, int extra) => extra is 0 or 1 && Variants.ContainsKey(number);

    internal static byte LegacyVariant(Sprite s, bool vertical) => (byte)(s.Cell(vertical).X & 3);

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

    /// <summary>Convert the working copy only. Parse every original list before
    /// installing the new sizes, and repoint all levels that share a list.</summary>
    internal static void ConvertBase(Rom rom, int[]? originalMemory)
    {
        rom.UsesSpriteProperties = true;
        int bankTable = rom.LmSpriteBankTable;
        if (bankTable < 0) throw new InvalidDataException("Sprite behaviors need a sprite bank table. Upgrade the project base.");
        var converted = new Dictionary<(int Pointer, bool Vertical), int>();
        for (int level = 0; level < Rom.LevelCount; level++)
        {
            int ptr = rom.SpritePointer(level);
            bool vertical = rom.IsVerticalMode(rom.ReadByte(rom.Layer1Pointer(level) + 1));
            if (!converted.TryGetValue((ptr, vertical), out int address))
            {
                address = ConvertList(rom, level, ptr, vertical, originalMemory?[level]);
                converted.Add((ptr, vertical), address);
            }
            if (address == ptr) continue;
            rom.SetSpritePointerWord(level, address & 0xFFFF);
            rom.Data[rom.FileOffset(bankTable + level)] = (byte)(address >> 16);
        }
        ReserveSizePointer(rom);
        foreach (int number in Variants.Keys)
        {
            rom.SetSpriteEntrySize(0, number, 4);
            rom.SetSpriteEntrySize(1, number, 4);
        }
    }

    // Prep versions 1–9 mirror the level number here, in the four bytes
    // Lunar Magic later reserved for the size table pointer and flag.
    private static void ReserveSizePointer(Rom rom)
    {
        var tail = rom.Data.AsSpan(rom.FileOffset(RomPrep.SpriteStub + 10), 19);
        if (!tail.StartsWith((ReadOnlySpan<byte>)[0x08, 0xC2, 0x20, 0x48, 0xA5, 0x0E, 0x8D, 0x0B, 0x01, 0x68, 0x28, 0xAB, 0x6B])) return;
        if (tail[13..].ContainsAnyExcept((byte)0xFF))
            throw new InvalidDataException("No room for the sprite size pointer. Upgrade the project base.");
        tail[..13].CopyTo(tail[6..]);
        tail[0] = 0x80; // BRA over $0EF30C–0F to the relocated tail
        tail[1] = 4;
    }

    private static int ConvertList(Rom rom, int level, int ptr, bool vertical, int? originalMemory)
    {
        var list = SpriteData.Parse(rom, level);
        bool changed = false;
        for (int i = 0; i < list.Sprites.Count; i++)
        {
            var s = list.Sprites[i];
            int extra = LegacyExtra(s, vertical, originalMemory ?? list.SpriteMemory);
            if (UsesByte(s.Number, extra))
                list.Sprites[i] = s with { ExtraBytes = [LegacyVariant(s, vertical)] };
            else if (extra != s.Extra)
                list.Sprites[i] = s with { Extra = extra };
            else continue;
            changed = true;
        }
        return changed ? RatsWriter.Allocate(rom, list.Encode(), avoidBankCross: true) : ptr;
    }
}
