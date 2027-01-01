namespace PipeDream.Services;

/// <summary>
/// Editing a level's sprite list: place, lasso-select, move, duplicate, delete.
///
/// Sprites are positioned by CELL but selected by PIXEL. A sprite's spawn cell is a single
/// 16x16 square, while what it draws can be far larger and offset — a Banzai Bill's cell is
/// nowhere near its sprite — so lassoing by cell would miss most of what you can see. The
/// overlay's pixel bounds are the hit target, and the spawn cell is only used for placement.
/// </summary>
public sealed class SpriteEdit(SpriteData sprites, SpriteOverlay? overlay, bool vertical)
{
    internal bool UsesSpriteProperties { get; init; }
    private readonly Stack<List<Sprite>> undo = new();
    private readonly Stack<List<Sprite>> redo = new();

    public SpriteData Sprites { get; } = sprites;
    public SpriteOverlay? Overlay { get; set; } = overlay;
    public HashSet<int> Selection { get; } = [];
    public bool Dirty { get; internal set; }
    public int UndoDepth => undo.Count;

    /// <summary>Build a sprite record at a cell. Vertical levels swap the axes: the "screen"
    /// runs down the level, so the cell's Y is the absolute coordinate.</summary>
    public static Sprite At(int number, int extra, int cx, int cy, bool vert, byte[]? extraBytes = null)
    {
        int abs = vert ? cy : cx, y = vert ? cx : cy;
        return new Sprite(Screen: (abs >> 4) & 0x1F, XNibble: abs & 15, Y: y & 0x1F,
                          Extra: extra, Number: number, ExtraBytes: extraBytes, Band: vert ? 0 : y >> 5);
    }

    /// <summary>Pixel rectangle a sprite occupies on screen, falling back to its spawn cell
    /// for sprites the overlay could not draw (badge-only).</summary>
    public (int X0, int Y0, int X1, int Y1) PixelRect(int i)
    {
        if (Overlay?.PixelBounds(i) is { } b) return (b.MinX, b.MinY, b.MaxX, b.MaxY);
        var (cx, cy) = Sprites.Sprites[i].Cell(vertical);
        return (cx * 16, cy * 16, cx * 16 + 16, cy * 16 + 16);
    }

    /// <summary>Is this level pixel inside a SELECTED sprite's drawn area? Pressing there starts
    /// a move, as it does on a selected object — and it has to ask the same pixel geometry
    /// selection does: hit-testing the spawn cell instead meant the sprite you could see and
    /// select was not the one you could grab, so the drag banded a new selection instead.</summary>
    public bool SelectionCovers(int px, int py)
        => Selection.Any(i =>
        {
            if (i < 0 || i >= Sprites.Sprites.Count) return false;
            var (x0, y0, x1, y1) = PixelRect(i);
            return px >= x0 && px < x1 && py >= y0 && py < y1;
        });

    /// <summary>Topmost sprite whose drawn pixels cover this level pixel, or -1. Later entries
    /// in the list draw over earlier ones, so the search runs backwards.</summary>
    public int SpriteAt(int px, int py)
    {
        for (int i = Sprites.Sprites.Count - 1; i >= 0; i--)
        {
            var (x0, y0, x1, y1) = PixelRect(i);
            if (px >= x0 && px < x1 && py >= y0 && py < y1) return i;
        }
        return -1;
    }

    /// <summary>Select everything whose drawn pixels overlap a level-pixel rectangle.</summary>
    public void SelectInPixelRect(int rx, int ry, int rw, int rh)
    {
        Selection.Clear();
        for (int i = 0; i < Sprites.Sprites.Count; i++)
        {
            var (x0, y0, x1, y1) = PixelRect(i);
            if (x0 < rx + rw && x1 > rx && y0 < ry + rh && y1 > ry) Selection.Add(i);
        }
    }

    /// <summary>Record size for (extra bits, number) — LM's size table when the ROM has one, else 3.
    /// A placed sprite gets zeroed extra bytes to that size, or the game reads the next record
    /// as its data.</summary>
    public Func<int, int, int> EntrySize { get; init; } = (_, _) => 3;

    public bool Place(int number, int cx, int cy, int extra = 0, byte[]? extraBytes = null)
    {
        if (extra is < 0 or > 3) return false;
        Snapshot();
        var bytes = extraBytes is { Length: > 0 } ? extraBytes.ToArray() : BytesFor(extra, number, null);
        Sprites.Sprites.Add(At(number, extra, cx, cy, vertical, bytes));
        return Commit();
    }

    // The new bit pattern may use a different length. Copy the common prefix and
    // leave new bytes zeroed. Never mutate the catalog preset or an undo snapshot.
    public byte[]? BytesFor(int extra, int number, byte[]? previous)
    {
        int count = EntrySize(extra, number) - 3;
        if (count <= 0) return null;
        var bytes = new byte[count];
        if (previous is not null) Array.Copy(previous, bytes, Math.Min(count, previous.Length));
        return bytes;
    }

    public bool SetSelectedExtraBits(int extra)
    {
        if (extra is < 0 or > 3) return false;
        var changed = Selection.Where(i => Sprites.Sprites[i].Extra != extra).ToList();
        if (changed.Count == 0) return false;
        Snapshot();
        foreach (int i in changed)
        {
            var s = Sprites.Sprites[i];
            Sprites.Sprites[i] = s with { Extra = extra, ExtraBytes = BytesFor(extra, s.Number, s.ExtraBytes) };
        }
        return Commit();
    }

    /// <summary>Rewrite what one sprite IS — number, extra bits, extra bytes — keeping its cell.
    /// LM's "insert manually" fields; the size table follows at build time.</summary>
    public bool SetData(int i, int number, int extra, byte[]? extraBytes)
    {
        if (i < 0 || i >= Sprites.Sprites.Count) return false;
        Snapshot();
        var s = Sprites.Sprites[i];
        Sprites.Sprites[i] = s with { Number = number & 0xFF, Extra = extra & 3,
                                      ExtraBytes = extraBytes is { Length: > 0 } ? extraBytes : null };
        return Commit();
    }

    /// <summary>Shift the selection. <paramref name="coalesce"/> skips the undo snapshot, so a
    /// live drag across twenty cells stays ONE undo entry rather than twenty.</summary>
    public bool MoveSelected(int dx, int dy, bool coalesce = false)
    {
        if (Selection.Count == 0 || (dx == 0 && dy == 0)) return false;
        if (!coalesce) Snapshot();
        foreach (int i in Selection)
        {
            var s = Sprites.Sprites[i];
            var (cx, cy) = s.Cell(vertical);
            Sprites.Sprites[i] = At(s.Number, s.Extra, cx + dx, cy + dy, vertical, s.ExtraBytes);
        }
        return Commit();
    }

    /// <summary>Copy the selection so its top-left cell lands on (cx, cy), and select the copies.</summary>
    public bool DuplicateSelected(int cx, int cy)
    {
        if (Selection.Count == 0) return false;
        Snapshot();
        var cells = Selection.Select(i => (I: i, Cell: Sprites.Sprites[i].Cell(vertical))).ToList();
        int ax = cells.Min(c => c.Cell.X), ay = cells.Min(c => c.Cell.Y);
        var added = new List<int>();
        foreach (var (i, cell) in cells)
        {
            var s = Sprites.Sprites[i];
            added.Add(Sprites.Sprites.Count);
            Sprites.Sprites.Add(At(s.Number, s.Extra, cx + cell.X - ax, cy + cell.Y - ay, vertical, s.ExtraBytes));
        }
        Selection.Clear();
        foreach (int i in added) Selection.Add(i);
        return Commit();
    }

    /// <summary>Step the selection through the list: later entries draw over earlier ones here
    /// and load first in-game, so this is the sprite's "bring forward / send backward".</summary>
    public bool ReorderSelected(int step)
    {
        var before = new List<Sprite>(Sprites.Sprites);
        if (!StreamOrder.Nudge(Sprites.Sprites, Selection, step)) return false;
        undo.Push(before);
        redo.Clear();
        return Commit();
    }

    public bool DeleteSelected()
    {
        if (Selection.Count == 0) return false;
        Snapshot();
        foreach (int i in Selection.OrderByDescending(i => i))
            if (i < Sprites.Sprites.Count) Sprites.Sprites.RemoveAt(i);
        Selection.Clear();
        return Commit();
    }

    public bool Undo()
    {
        if (undo.Count == 0) return false;
        redo.Push([.. Sprites.Sprites]);
        Restore(undo.Pop());
        return true;
    }

    public bool Redo()
    {
        if (redo.Count == 0) return false;
        undo.Push([.. Sprites.Sprites]);
        Restore(redo.Pop());
        return true;
    }

    private void Snapshot() { undo.Push([.. Sprites.Sprites]); redo.Clear(); }

    private bool Commit() { Dirty = true; return true; }

    private void Restore(List<Sprite> list)
    {
        Sprites.Sprites.Clear();
        Sprites.Sprites.AddRange(list);
        // Indices shift when the list changes length, so a stale selection would point at
        // whatever moved into those slots.
        Selection.Clear();
        Dirty = true;
    }
}
