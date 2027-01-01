namespace PipeDream;

/// <summary>
/// Cached sprite overlay: the expensive part (per-sprite 65816 OAM capture + SP tile
/// decode) runs once in Build; Draw is cheap pixel blits, safe to repeat on a live
/// canvas (used by the editor on every incremental repaint).
/// </summary>
public sealed class SpriteOverlay
{
    private readonly (Sprite s, List<SpriteRender.Oam>? oam)[] items;
    private readonly byte[][]? sp;
    private readonly bool vert;
    private readonly bool pixi;

    private SpriteOverlay((Sprite, List<SpriteRender.Oam>?)[] items, byte[][]? sp, bool vert, bool pixi)
    { this.items = items; this.sp = sp; this.vert = vert; this.pixi = pixi; }

    /// <param name="custom">The configs of the custom sprites this level can place, by number, when
    /// the project inserts custom sprites at build (our driver, not in the base): extra bits 2/3
    /// then mean a custom sprite even on a base without PIXI's hook, drawn from its Displays.</param>
    public static SpriteOverlay Build(Rom rom, SpriteData sprites, LevelHeader h, int level,
                                      IReadOnlyDictionary<int, PixiConfig>? custom = null)
    {
        byte[][]? sp = null;
        try { sp = SpriteRender.LoadMap16Tiles(rom, SpriteRender.ResolveSpFiles(rom, h, level)); } catch { }
        bool vert = rom.IsVerticalMode(h.LevelMode);
        bool pixi = rom.HasPixiSpriteHook || custom is not null;
        var items = new (Sprite, List<SpriteRender.Oam>?)[sprites.Sprites.Count];
        for (int i = 0; i < items.Length; i++)
        {
            var s = sprites.Sprites[i];
            var (cx, cy) = s.Cell(vert);
            List<SpriteRender.Oam>? oam = null;
            // A custom sprite (extra bits 2/3) draws its config's display, as Lunar Magic does. One
            // with no config here (a base's own PIXI sprites, whose look is in LM's .ssc, which we
            // don't read) stays null, and Draw shows a red-X box.
            if (pixi && s.HasCustomBit && !s.IsScrollCommand)
            {
                if (custom?.GetValueOrDefault(s.Number) is { } c
                    && SpriteMap16.Pick(c, (s.Extra & 1) != 0, s.ExtraBytes, cx, cy) is { } d
                    && SpriteMap16.Oam(d, c.Map16, cx * 16, cy * 16) is { Count: > 0 } drawn)
                    oam = drawn;
            }
            else if (sp is not null && !s.IsScrollCommand)
            {
                if (!s.HasCustomBit && SpriteDisplay.TryGet(s.Number, out var rel))
                {
                    if (rom.UsesSpriteProperties) rel = BehaviorTiles(s, rel);
                    oam = rel.Select(o => o with { X = o.X + cx * 16, Y = o.Y + cy * 16 }).ToList();
                }
                else
                    oam = SpriteRender.Capture(rom, s, cx, cy, vert, rom.LevelHeightRows(level));
            }
            items[i] = (s, oam);
        }
        return new SpriteOverlay(items, sp, vert, pixi);
    }

    // The display table has a blue switch, five-tile platform, short rope and wide scales.
    // Return new tiles so two instances of a number can look different on the same canvas.
    internal static SpriteRender.Oam[] BehaviorTiles(Sprite s, SpriteRender.Oam[] tiles)
        => (s.Number, s.Extra) switch
        {
            (0x3E, 1) => tiles.Select(t => t with { Attr = (t.Attr & ~0x0E) | 2 }).ToArray(),
            (0x63, 0) when tiles.Length == 5 => [tiles[0], tiles[1], tiles[4] with { X = tiles[4].X - 32 }],
            (0x64, 1) when tiles.Length == 5 =>
                [.. tiles[..4], .. Enumerable.Range(1, 4).Select(i => tiles[3] with { Y = tiles[3].Y + i * 16 }),
                 tiles[4] with { Y = tiles[4].Y + 64 }],
            (0x8F, 1) => tiles.Select(t => t.X >= 64 ? t with { X = t.X - 64 } : t).ToArray(),
            (0xBA, 1) => tiles.Select(t => t.Tile == 0x1B3 ? t with { Tile = 0x1B6 } : t).ToArray(),
            _ => tiles,
        };

    public void Draw(uint[] img, int W, int H, Palette pal, ISet<int>? skip = null)
    {
        for (int i = 0; i < items.Length; i++)
        {
            if (skip is not null && skip.Contains(i)) continue;   // e.g. sprites being dragged
            var (s, oam) = items[i];
            if (oam is not null && sp is not null) SpriteRender.Draw(img, W, H, oam, sp, pal);
            else if (pixi && s.HasCustomBit && !s.IsScrollCommand) SpriteData.DrawCustomBox(img, W, H, s, vert);
            else SpriteData.DrawBadge(img, W, H, s, vert);
        }
    }

    /// <summary>Level-pixel bounds of one sprite's tiles (null when badge-only).</summary>
    public (int MinX, int MinY, int MaxX, int MaxY)? PixelBounds(int i)
    {
        var (_, oam) = items[i];
        if (oam is null || oam.Count == 0) return null;
        return (oam.Min(o => o.X), oam.Min(o => o.Y),
                oam.Max(o => o.X + (o.Big ? 16 : 8)), oam.Max(o => o.Y + (o.Big ? 16 : 8)));
    }

    /// <summary>Level-pixel rect each drawn sprite covers — badge/box sprites fall back to their
    /// spawn cell — for restoring the pixels under an overlay about to be replaced.</summary>
    public IEnumerable<(int X0, int Y0, int X1, int Y1)> DrawnRects()
    {
        for (int i = 0; i < items.Length; i++)
        {
            if (PixelBounds(i) is { } b) yield return (b.MinX, b.MinY, b.MaxX, b.MaxY);
            else
            {
                var (cx, cy) = items[i].s.Cell(vert);
                yield return (cx * 16, cy * 16, cx * 16 + 16, cy * 16 + 16);
            }
        }
    }

    /// <summary>The overlay after the given sprites moved by (dxPx, dyPx) level pixels: records
    /// swapped for the already-moved list, cached tiles shifted — no re-capture. A capture's OAM
    /// is seeded relative to the spawn cell, so shifting it IS the capture at the new position.</summary>
    public SpriteOverlay Moved(IEnumerable<int> which, int dxPx, int dyPx, SpriteData current)
    {
        var next = ((Sprite s, List<SpriteRender.Oam>? oam)[])items.Clone();
        foreach (int i in which)
        {
            if (i < 0 || i >= next.Length || i >= current.Sprites.Count) continue;
            next[i] = (current.Sprites[i],
                       next[i].oam?.Select(o => o with { X = o.X + dxPx, Y = o.Y + dyPx }).ToList());
        }
        return new SpriteOverlay(next, sp, vert, pixi);
    }
}
