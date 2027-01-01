namespace PipeDream;

/// <summary>One sprite entry (CONTRACT §11). Decoded from the 3-byte format confirmed at
/// $02A82C: b1 = YYYYEEsy, b2 = XXXXSSSS, b3 = sprite number. <paramref name="Band"/> is Lunar
/// Magic's 32-row band from the list's `FF nn` markers (extended list, header bit 5): the
/// sprite's row is Band * 32 + Y, exactly as objects use ext 01/03.</summary>
public readonly record struct Sprite(int Screen, int XNibble, int Y, int Extra, int Number, byte[]? ExtraBytes = null, int Band = 0)
{
    // Reopening a level or copying it in Course Bot creates fresh byte arrays.
    // Two placements with the same contents still describe the same sprite.
    public bool Equals(Sprite other) =>
        Screen == other.Screen && XNibble == other.XNibble && Y == other.Y && Band == other.Band
        && Number == other.Number && Extra == other.Extra && ExtraBytes.AsSpan().SequenceEqual(other.ExtraBytes);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(HashCode.Combine(Screen, XNibble, Y, Band, Number, Extra));
        hash.AddBytes(ExtraBytes);
        return hash.ToHashCode();
    }

    public int AbsoluteX => Screen * 16 + XNibble;
    public int AbsoluteY => Band * 32 + Y;
    /// <summary>Numbers >= 0xE7 are scroll commands, not real sprites ($02A866).</summary>
    public bool IsScrollCommand => Number >= 0xE7;
    /// <summary>The goal tape. Its extra bits choose the exit it opens (Lunar Magic; $01C0E7 reads them), so
    /// a placed one is SMW's with any of them, never a custom sprite.</summary>
    public const int GoalTape = 0x7B;
    /// <summary>Extra bits 2 or 3: a custom sprite, where a driver for them is in.</summary>
    public bool HasCustomBit => Extra >= 2 && Number != GoalTape;
    /// <summary>
    /// Cell position honoring the level orientation. Vertical levels use the same decode
    /// "with X and Y coords swapped" ($02A943): the Y field becomes the X cell (0-31) and
    /// the screen walk (our AbsoluteX) runs down the level. Bands are a horizontal thing.
    /// </summary>
    public (int X, int Y) Cell(bool vertical) => vertical ? (Y, AbsoluteX) : (AbsoluteX, AbsoluteY);
}
