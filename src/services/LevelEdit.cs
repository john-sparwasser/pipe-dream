namespace PipeDream.Services;

/// <summary>
/// Editing a level's layer-1 objects.
///
/// THE OBJECT LIST IS THE LEVEL. Painting a Map16 tile does not write a grid — it appends
/// Direct Map16 objects to the stream, exactly as Lunar Magic does, and the grid is a
/// projection of that stream through the object engine. A grid-only edit renders correctly
/// and then vanishes on save, because the project stores objects.
///
/// So a stroke is optimistic on the way in (cells are painted straight into the image for
/// feedback) and authoritative on the way out (at stroke end the painted cells become DM16
/// objects, the stream is re-rendered, and the image is reconciled against the result).
/// Undo snapshots the object list, which makes one drag exactly one undo.
/// </summary>
public sealed class LevelEdit(Rom rom, LevelScene scene, IReadOnlyList<LevelObject> objects, int layer = 0)
{
    private readonly List<LevelObject> objects = [.. objects];
    private readonly Stack<List<LevelObject>> undo = new();
    private readonly Stack<List<LevelObject>> redo = new();
    private readonly Dictionary<(int X, int Y), int> stroke = [];

    public LevelScene Scene { get; private set; } = scene;
    public IReadOnlyList<LevelObject> Objects => objects;

    /// <summary>Which layer this edits: 0 or 1. Layer 2 is the SAME object stream format, so
    /// everything here works on it unchanged — only the render layer and which of the scene's
    /// grids the result replaces differ.</summary>
    public int Layer { get; } = layer;

    /// <summary>The grid this layer projects into. Layer 2's is null when the level's layer 2 is
    /// a background image, which is also when there is nothing to edit.</summary>
    private Map16Grid? Target => Layer == 0 ? Scene.Grid : Scene.Layer2;
    public int UndoDepth => undo.Count;
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public bool Dirty { get; internal set; }

    /// <summary>Cells whose pixels changed since the last <see cref="TakeDirty"/>.</summary>
    private readonly HashSet<(int X, int Y)> dirty = [];

    public HashSet<(int X, int Y)> TakeDirty()
    {
        var d = new HashSet<(int, int)>(dirty);
        dirty.Clear();
        return d;
    }

    /// <summary>
    /// Why tile placement is unavailable on this base, or null when it works. Placed tiles
    /// ARE Direct Map16 objects, and a ROM without LM's DM16 ASM renders them as nothing —
    /// so without this the paint would appear to work and then vanish on reconcile.
    /// </summary>
    public string? TilePlacementBlocked => rom.HasDm16Hijack
        ? null
        : "this base has no Direct Map16 support — use a prepped project base, "
          + "or open the ROM in Lunar Magic once";

    /// <summary>
    /// Stamp a whole brush with its top-left at (cx, cy). Empty cells are skipped, so a
    /// grabbed brush with holes in it stamps holes rather than a solid block.
    ///
    /// Every stamped cell joins the SAME stroke, so dragging a 2x2 brush along a row still
    /// ends as one undo and one run-merged set of objects.
    /// </summary>
    public bool PaintBrush(int cx, int cy, ReadOnlySpan<ushort> tiles, int w, int h)
    {
        bool any = false;
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                ushort t = tiles[j * w + i];
                if (t == Map16Grid.Empty) continue;
                any |= Paint(cx + i, cy + j, t);
            }
        return any;
    }

    /// <summary>Paint one cell into the current stroke. Optimistic: the pixels change now so
    /// the drag feels immediate, and the object stream catches up at <see cref="EndStroke"/>.
    /// Returns false when nothing visibly changed.</summary>
    public bool Paint(int x, int y, int tile)
    {
        if (TilePlacementBlocked is not null) return false;
        if (Target is not { } grid) return false;
        if (x < 0 || y < 0 || x >= grid.Width || y >= grid.Height) return false;
        if (y >= Scene.VisibleRows) return false;                 // rows the game never draws
        // DM16 objects place FG tiles only (0x29 reaches LM's pages 40-7F); a BG pick (0x8000+)
        // belongs to layer 2, and stamping one here would silently do nothing on save.
        if (tile is < 0 or >= Map16.BgTileBase) return false;
        if (grid.Get(x, y) == tile && !stroke.ContainsKey((x, y))) return false;

        stroke[(x, y)] = tile;
        grid.Set(x, y, tile);
        Scene.RecomposeCell(x, y);
        dirty.Add((x, y));
        return true;
    }

    /// <summary>
    /// Close the stroke: turn its cells into DM16 objects, append them, and re-render. The
    /// whole stroke goes through Dm16Saver.FromBrush in ONE call so its run-merging applies
    /// across the stroke — a 40-cell horizontal drag becomes one wide object, not 40.
    /// </summary>
    public void EndStroke()
    {
        if (stroke.Count == 0) return;
        // COPY before clearing: aliasing the field and then clearing it empties both.
        var painted = new Dictionary<(int X, int Y), int>(stroke);
        stroke.Clear();

        int x0 = painted.Keys.Min(c => c.X), x1 = painted.Keys.Max(c => c.X);
        int y0 = painted.Keys.Min(c => c.Y), y1 = painted.Keys.Max(c => c.Y);
        int bw = x1 - x0 + 1, bh = y1 - y0 + 1;

        // Cells the stroke did not touch are left Empty, which FromBrush skips — so a
        // diagonal drag does not fill in its bounding box.
        var brush = new ushort[bw * bh];
        Array.Fill(brush, Map16Grid.Empty);
        foreach (var (cell, tile) in painted) brush[(cell.Y - y0) * bw + (cell.X - x0)] = (ushort)tile;

        var added = Dm16Saver.FromBrush(brush, bw, bh, x0, y0, Scene.Vertical);
        if (added.Count == 0) { Reconcile(); return; }

        undo.Push([.. objects]);
        redo.Clear();
        objects.AddRange(added);
        Dirty = true;
        Reconcile();
    }

    public bool Undo()
    {
        EndStroke();                              // an open stroke is still undoable
        if (undo.Count == 0) return false;
        redo.Push([.. objects]);
        Replace(undo.Pop());
        return true;
    }

    public bool Redo()
    {
        if (redo.Count == 0) return false;
        undo.Push([.. objects]);
        Replace(redo.Pop());
        return true;
    }

    /// <summary>Run the tracked render without recording an edit. Needed on every level load:
    /// it produces the per-cell object attribution that selection and hit-testing read, and it
    /// puts a project-hydrated level's own objects on screen instead of the ROM's parse.</summary>
    public void Rerender() => Reconcile();

    private void Replace(List<LevelObject> next)
    {
        objects.Clear();
        objects.AddRange(next);
        Dirty = true;
        Reconcile();
    }

    // ---- selection, from the tracked render ----

    /// <summary>Selected object indices.</summary>
    public HashSet<int> Selection { get; } = [];

    private Map16Grid? owners;                                   // per-cell topmost writer, id = index+1
    private Dictionary<int, ushort[]>? stacks;                   // per-cell full writer stack, bottom→top
    private (int x0, int y0, int x1, int y1)?[] bounds = [];

    /// <summary>Footprint bounding box from the tracked render, so a selection hugs what the
    /// object actually drew rather than its declared size.</summary>
    public (int X, int Y, int W, int H)? BBox(int i)
        => i >= 0 && i < bounds.Length && bounds[i] is { } b ? (b.x0, b.y0, b.x1 - b.x0 + 1, b.y1 - b.y0 + 1) : null;

    /// <summary>Topmost object at a cell, or null.</summary>
    public int? ObjectAt(int cx, int cy)
    {
        if (owners is null || cx < 0 || cy < 0 || cx >= owners.Width || cy >= owners.Height) return null;
        int v = owners.Get(cx, cy);
        return v >= 1 && v <= objects.Count ? v - 1 : null;
    }

    /// <summary>Indices stacked under a cell, bottom→top (z = stream order).</summary>
    private int[] StackAt(int cx, int cy)
    {
        if (owners is { } og && cx >= 0 && cx < og.Width && stacks?.TryGetValue(cy * og.Width + cx, out var ids) == true)
            return ids.Where(v => v >= 1 && v <= objects.Count).Select(v => (int)v - 1).ToArray();
        return ObjectAt(cx, cy) is int i ? [i] : [];
    }

    /// <summary>LM-style stationary click on overlapping objects: select the topmost, and
    /// clicking again steps to the one beneath, wrapping. A multi-selection collapses to the
    /// topmost under the cursor.</summary>
    public void CycleSelectionAt(int cx, int cy)
    {
        var stack = StackAt(cx, cy);
        if (stack.Length == 0) { Selection.Clear(); return; }
        int pick = stack[^1];
        if (Selection.Count == 1)
        {
            int pi = Array.IndexOf(stack, Selection.First());
            if (pi >= 0) pick = stack[(pi - 1 + stack.Length) % stack.Length];
        }
        Selection.Clear();
        Selection.Add(pick);
    }

    /// <summary>Select every object whose footprint overlaps a cell rectangle.</summary>
    public void SelectInRect(int rx, int ry, int rw, int rh)
    {
        Selection.Clear();
        for (int i = 0; i < objects.Count; i++)
            if (BBox(i) is { } b && b.X < rx + rw && b.X + b.W > rx && b.Y < ry + rh && b.Y + b.H > ry)
                Selection.Add(i);
    }

    /// <summary>The tiles under a rectangle, as a brush — Ctrl+drag "grab" in the ImGui editor.</summary>
    public (ushort[] Tiles, int W, int H) GrabTiles(int rx, int ry, int rw, int rh)
    {
        var t = new ushort[rw * rh];
        for (int y = 0; y < rh; y++)
            for (int x = 0; x < rw; x++)
            {
                int gx = rx + x, gy = ry + y;
                t[y * rw + x] = Target is { } g && gx >= 0 && gy >= 0 && gx < g.Width && gy < g.Height
                    ? (ushort)g.Get(gx, gy) : Map16Grid.Empty;
            }
        return (t, rw, rh);
    }

    // ---- where an object may sit ----

    private readonly Dictionary<(int Tileset, int Num, int Byte3), (int W, int H)> reachCache = [];

    /// <summary>Cells an object covers right of and below its own, itself included. A Direct Map16
    /// object declares it; the rest are drawn once by the engine, since many are wider than their byte says.</summary>
    private (int W, int H) Reach(LevelObject o)
    {
        if (o.IsDm16) return o.Dm16Size();
        var key = (Scene.Level.Header.Tileset, o.Number, o.Byte3);
        if (reachCache.TryGetValue(key, out var r)) return r;
        return reachCache[key] = ObjectEngine.SoloReach(rom, Scene.Level, o.Number, o.Byte3) ?? (1, 1);
    }

    /// <summary>
    /// The last cell an object can be put at with all of it inside the layer; negative when it is bigger
    /// than the layer. The engine does not stop at the last column: in a tall level, whose columns fill
    /// the tilemap, a tile past it lands in other RAM. Downwards that is only so in a vertical level; a
    /// horizontal one lets the ground run off the bottom.
    /// </summary>
    private (int X, int Y) LastCell(LevelObject o)
    {
        var (w, h) = Reach(o);
        int cols = Target?.Width ?? Scene.Grid.Width, rows = Target?.Height ?? Scene.VisibleRows;
        return (cols - w, Scene.Vertical ? rows - h : rows - 1);
    }

    private bool InLayer(int cx, int cy) => Target is { } g && cx >= 0 && cy >= 0 && cx < g.Width && cy < g.Height;

    /// <summary>The object at a cell, held inside the layer: a cell past an edge would wrap to the
    /// other end of the level through the record's 5-bit screen field.</summary>
    private LevelObject Put(LevelObject o, int cx, int cy, (int X, int Y) last)
        => o.AtCell(Math.Clamp(cx, 0, Math.Max(0, last.X)), Math.Clamp(cy, 0, Math.Max(0, last.Y)), Scene.Vertical);

    /// <summary>Where the selection sat when the current drag began: a coalesced move is measured
    /// from HERE, not from where the last step left things. Measured from the last step, a step
    /// the edge clamped away is never made up — the object falls behind the cursor by that much
    /// and stays there for the rest of the drag. Null between drags.</summary>
    private Dictionary<int, LevelObject>? moveAnchor;

    /// <summary>How many times the grid was re-rendered — what a drag test counts to prove that
    /// a burst of pointer moves was folded into one render.</summary>
    internal int Reconciles { get; private set; }

    /// <summary>
    /// Move the selection by (dx, dy) cells. A plain call is one edit: one undo entry, and the
    /// offset is from where the objects are now. With <paramref name="coalesce"/> the call is a
    /// later step of the same drag: no new undo entry, and the offset is from where the drag
    /// STARTED — the caller hands over the cursor's total travel, and the objects land there no
    /// matter what earlier steps were clamped or skipped.
    /// </summary>
    public bool MoveSelected(int dx, int dy, bool coalesce = false)
    {
        if (Selection.Count == 0) return false;
        if (!coalesce || moveAnchor is null)
        {
            if (dx == 0 && dy == 0) return false;
            undo.Push([.. objects]);
            moveAnchor = Selection.ToDictionary(i => i, i => objects[i]);
        }
        redo.Clear();
        bool any = false;
        foreach (int i in Selection)
        {
            var from = moveAnchor.TryGetValue(i, out var a) ? a : objects[i];
            var (x, y) = from.Cell(Scene.Vertical);
            // One that already hangs over the edge (the ROM's own do) may stay as far out as it is.
            var last = LastCell(from);
            var to = Put(from, x + dx, y + dy, (Math.Max(x, last.X), Math.Max(y, last.Y)));
            if (to.Cell(Scene.Vertical) == objects[i].Cell(Scene.Vertical)) continue;
            objects[i] = to;
            any = true;
        }
        if (!any) return false;
        Dirty = true;
        Reconcile();
        return true;
    }

    /// <summary>The drag is over: the next move measures from wherever things are then.</summary>
    public void EndMove() => moveAnchor = null;

    /// <summary>Step the selection through the stream — one slot later (+1, draws on top of
    /// what it passes) or earlier (-1). Stream order IS z-order, so this is "bring forward /
    /// send backward". A selection moves as a block and stops at the ends; a step that moves
    /// nothing is not an edit.</summary>
    public bool ReorderSelected(int step)
    {
        var before = new List<LevelObject>(objects);
        if (!StreamOrder.Nudge(objects, Selection, step)) return false;
        undo.Push(before);
        redo.Clear();
        Dirty = true;
        Reconcile();
        return true;
    }

    public bool DeleteSelected()
    {
        if (Selection.Count == 0) return false;
        undo.Push([.. objects]);
        redo.Clear();
        foreach (int i in Selection.OrderByDescending(i => i))
            if (i >= 0 && i < objects.Count) objects.RemoveAt(i);
        Selection.Clear();
        Dirty = true;
        Reconcile();
        return true;
    }

    /// <summary>Copy the selection so its top-left lands on (cx,cy) — the ImGui editor's
    /// right-click-with-a-selection. Near an edge the whole copy steps back until it fits, so it
    /// keeps its shape.</summary>
    public bool DuplicateSelected(int cx, int cy)
    {
        if (Selection.Count == 0) return false;
        var picked = Selection.OrderBy(i => i).Where(i => i >= 0 && i < objects.Count).ToList();
        if (picked.Count == 0 || !InLayer(cx, cy)) return false;
        var cells = picked.ToDictionary(i => i, i => objects[i].Cell(Scene.Vertical));
        int ox = picked.Min(i => BBox(i)?.X ?? cells[i].X);
        int oy = picked.Min(i => BBox(i)?.Y ?? cells[i].Y);
        var last = picked.ToDictionary(i => i, i => LastCell(objects[i]));
        if (last.Values.Any(l => l.X < 0 || l.Y < 0)) return false;
        int dx = Math.Min(cx - ox, picked.Min(i => last[i].X - cells[i].X));
        int dy = Math.Min(cy - oy, picked.Min(i => last[i].Y - cells[i].Y));
        var added = picked.Select(i => Put(objects[i], cells[i].X + dx, cells[i].Y + dy, last[i])).ToList();

        undo.Push([.. objects]);
        redo.Clear();
        objects.AddRange(added);
        Selection.Clear();
        for (int k = 0; k < added.Count; k++) Selection.Add(objects.Count - added.Count + k);
        Dirty = true;
        Reconcile();
        return true;
    }

    /// <summary>Default size byte for a catalog placement: 3 wide by 3 tall, as LM uses. Both
    /// nibbles are set because which one an object reads is per-object.</summary>
    private const int CatalogSize = 0x22;

    /// <summary>Place a standard object from the Objects catalog. Unlike a painted tile this is
    /// a real numbered object, so it resizes through byte 3 rather than the DM16 size model. False
    /// outside the layer — layer 2 is half as wide as the canvas — or when the layer is too narrow for it.</summary>
    public bool PlaceObject(int number, int cx, int cy)
    {
        var o = new LevelObject(false, number, 0, 0, 0, CatalogSize, -1);
        if (!InLayer(cx, cy) || LastCell(o) is not { X: >= 0, Y: >= 0 } last) return false;
        undo.Push([.. objects]);
        redo.Clear();
        objects.Add(Put(o, cx, cy, last));
        Dirty = true;
        Reconcile();
        return true;
    }

    /// <summary>The level's screen exits, staged for editing.</summary>
    public List<LevelExit> ReadExits()
        => objects.Where(o => o.IsScreenExit || o.IsLmSecondaryExit).Select(o => new LevelExit
        {
            Source = o,
            LmForm = o.IsLmSecondaryExit,
            Screen = o.ExitScreen,
            Destination = o.ExitDestination,
            Water = o.ExitIsWater,
            Secondary = o.ExitUsesSecondary,
            Extended = o.ExitIsExtended,
        }).ToList();

    /// <summary>
    /// Replace the level's exit objects with a staged table, as ONE undoable edit. Non-exit
    /// objects keep their order; an exit that already existed keeps its stream position, and a
    /// new one is placed on the screen it governs — which is what the vanilla data does in the
    /// common case. Returns false when nothing actually changed.
    /// </summary>
    public bool WriteExits(IReadOnlyList<LevelExit> exits)
    {
        var before = new List<LevelObject>(objects);
        objects.RemoveAll(o => o.IsScreenExit || o.IsLmSecondaryExit);
        foreach (var r in exits)
        {
            int streamScreen = r.Source?.Screen ?? r.Screen;
            bool newScreen = r.Source?.NewScreen ?? false;
            // A destination above $0FF has nowhere to live in the vanilla layout, so it forces
            // the extended one. Below that the row keeps whatever form it arrived in — rewriting
            // every untouched vanilla exit into the extended form would make the whole table a
            // diff against the base for no gain.
            bool extended = r.Extended || r.Destination > 0xFF;
            objects.Add(r.LmForm
                ? new LevelObject(newScreen, 0, streamScreen,
                                  r.Source?.XNibble ?? 0, r.Screen & 0x1F, 0x02,
                                  (r.Destination & 0xFF) | (LmFlags(r, extended) << 8))
                : extended
                ? new LevelObject(newScreen, 0, streamScreen,
                                  4 | (r.Secondary ? 2 : 0) | ((r.Destination >> 8) & 1),
                                  r.Screen & 0x1F, 0x00, r.Destination & 0xFF)
                : new LevelObject(newScreen, 0, streamScreen,
                                  (r.Secondary ? 2 : 0) | (r.Water ? 1 : 0),
                                  r.Screen & 0x1F, 0x00, r.Destination & 0xFF));
        }
        if (objects.SequenceEqual(before)) return false;

        undo.Push(before);
        redo.Clear();
        Dirty = true;
        Reconcile();
        return true;
    }

    /// <summary>
    /// The flags byte for LM's word form, rebuilt from the row. Only the three bits this editor
    /// models are touched — the destination's ninth, the secondary flag and the extended marker;
    /// bits 3-7 (the entrance action, and high bits only an expanded ROM uses) are carried over
    /// from the object as found, so an exit typed by Lunar Magic and not edited here re-encodes
    /// to the same two bytes it arrived as.
    /// </summary>
    private static int LmFlags(LevelExit r, bool extended)
    {
        int keep = (r.Source?.ExitFlags ?? 0) & 0xF8;
        return extended
            ? keep | 4 | (r.Secondary ? 2 : 0) | ((r.Destination >> 8) & 1)
            : keep | (r.Secondary ? 2 : 0) | (r.Water ? 1 : 0);
    }

    // ---- resize ----

    private readonly Dictionary<(int Tileset, int Num), ObjectEngine.ObjResize> resizeCache = [];

    /// <summary>Which axes an object can be resized on. DM16 tiles have their own size model
    /// (nibbles, or LM's extended Form B up to 128x256); standard objects use the probed
    /// byte-3 nibble sources, which is a per-tileset property and worth caching.</summary>
    public ObjectEngine.ObjResize ResizeInfo(LevelObject o)
    {
        const ObjectEngine.SizeSrc N = ObjectEngine.SizeSrc.None;
        var rect = new ObjectEngine.ObjResize(ObjectEngine.SizeSrc.Lo, ObjectEngine.SizeSrc.Hi);
        if (o.Extended || o.IsScreenExit) return new(N, N);
        if (o.IsDm16) return rect;
        var key = (Scene.Level.Header.Tileset, o.Number);
        if (resizeCache.TryGetValue(key, out var r)) return r;
        return resizeCache[key] = ObjectEngine.ProbeResize(rom, Scene.Level, o.Number);
    }

    /// <summary>Whether an object can be resized on each axis. Asked as two plain questions so
    /// the canvas can decide which drag handles to show without knowing that resizability is a
    /// property of a nibble in the object's third byte.</summary>
    public (bool W, bool H) CanResize(int index)
    {
        if (index < 0 || index >= objects.Count) return (false, false);
        var rz = ResizeInfo(objects[index]);
        return (rz.W != ObjectEngine.SizeSrc.None, rz.H != ObjectEngine.SizeSrc.None);
    }

    /// <summary>Declared size in cells: DM16's own model, or the byte-3 nibble sources.</summary>
    private static (int W, int H) DeclaredSize(LevelObject o, ObjectEngine.ObjResize rz)
        => o.IsDm16 ? o.Dm16Size()
                    : (ObjectEngine.SizeOf(o.Byte3, rz.W), ObjectEngine.SizeOf(o.Byte3, rz.H));

    /// <summary>The size a drag would produce, without committing: (x, y, w, h) in cells.
    /// <paramref name="edges"/> is the ImGui bitmask — 1 left, 2 right, 4 top, 8 bottom.</summary>
    public (int X, int Y, int W, int H)? PreviewResize(int index, int edges, int dx, int dy)
    {
        if (index < 0 || index >= objects.Count) return null;
        var o = objects[index];
        var rz = ResizeInfo(o);
        bool dm = o.IsDm16;
        var (w0, h0) = DeclaredSize(o, rz);
        int maxW = dm ? 128 : ObjectEngine.MaxSize(rz.W), maxH = dm ? 256 : ObjectEngine.MaxSize(rz.H);
        var (nx, ny) = o.Cell(Scene.Vertical);
        int nw = w0, nh = h0, cols = Target?.Width ?? Scene.Grid.Width, maxRows = Target?.Height ?? Scene.VisibleRows;
        if ((edges & 2) != 0) nw = Math.Clamp(w0 + dx, 1, maxW);
        if ((edges & 1) != 0) { nw = Math.Clamp(w0 - dx, 1, Math.Min(maxW, nx + w0)); nx = Math.Clamp(nx + (w0 - nw), 0, cols - 1); }
        if ((edges & 8) != 0) nh = Math.Clamp(h0 + dy, 1, maxH);
        if ((edges & 4) != 0) { nh = Math.Clamp(h0 - dy, 1, Math.Min(maxH, ny + h0)); ny = Math.Clamp(ny + (h0 - nh), 0, maxRows - 1); }
        // Clamp at the level's edges (LM parity): the engine will happily write past the last
        // row, bleeding into the next screen's RAM — a drag must not be able to do that.
        nw = Math.Max(1, Math.Min(nw, Math.Max(w0, cols - nx)));
        nh = Math.Max(1, Math.Min(nh, Math.Max(h0, maxRows - ny)));
        return (nx, ny, nw, nh);
    }

    /// <summary>PreviewResize expressed on the rendered footprint, for the canvas's drag box.
    /// An object's declared rect (anchor + byte-3 size) often differs from what it actually
    /// draws, and everything else on screen — selection, handles — hugs the footprint, so a
    /// preview drawn at declared coordinates jumps away from the object being resized.</summary>
    public (int X, int Y, int W, int H)? PreviewResizeBox(int index, int edges, int dx, int dy)
    {
        if (PreviewResize(index, edges, dx, dy) is not { } p) return null;
        // Delta against the ZERO-delta preview, not the declared size: both pass through the
        // same clamps, so the box starts exactly on the footprint and only the drag moves it.
        if (BBox(index) is not { } b || PreviewResize(index, edges, 0, 0) is not { } p0) return p;
        return (b.X + (p.X - p0.X), b.Y + (p.Y - p0.Y),
                Math.Max(1, b.W + (p.W - p0.W)), Math.Max(1, b.H + (p.H - p0.H)));
    }

    /// <summary>The object as it was when the current resize drag began, and its index: a
    /// coalesced step is measured from here, so the drag can be applied live — every step is
    /// "the start plus the cursor's whole travel", not a delta on top of the last step.</summary>
    private (int Index, LevelObject Was)? resizeAnchor;

    /// <summary>
    /// Resize an object by dragging <paramref name="edges"/> (ImGui bitmask: 1 left, 2 right,
    /// 4 top, 8 bottom) by (dx, dy) cells. A plain call is one edit: one undo entry, deltas from
    /// the object as it is. With <paramref name="coalesce"/> it is a later step of the same drag:
    /// no new undo entry, deltas from where the drag STARTED. Returns false when nothing on screen
    /// would change.
    /// </summary>
    public bool Resize(int index, int edges, int dx, int dy, bool coalesce = false)
    {
        if (index < 0 || index >= objects.Count) return false;
        var shown = objects[index];
        bool live = coalesce && resizeAnchor is { } a && a.Index == index;
        if (live) objects[index] = resizeAnchor!.Value.Was;      // measure from the drag's start
        var resized = Resized(index, edges, dx, dy);
        objects[index] = shown;
        if (resized is not { } to || SameBox(to, shown)) return false;

        if (!live)
        {
            undo.Push([.. objects]);
            resizeAnchor = (index, shown);
        }
        redo.Clear();
        objects[index] = to;
        Dirty = true;
        Reconcile();
        return true;
    }

    /// <summary>The drag is over: the next resize measures from wherever the object is then.</summary>
    public void EndResize() { resizeAnchor = null; groupAnchor = null; }

    // ---- block resize: several Direct Map16 objects stretched as one ----

    /// <summary>The selection's footprint: one object's box, or the union of all of them.</summary>
    public (int X, int Y, int W, int H)? SelectionBounds()
    {
        (int x0, int y0, int x1, int y1)? u = null;
        foreach (int i in Selection)
            if (BBox(i) is { } b)
                u = u is { } e ? (Math.Min(e.x0, b.X), Math.Min(e.y0, b.Y),
                                  Math.Max(e.x1, b.X + b.W - 1), Math.Max(e.y1, b.Y + b.H - 1))
                               : (b.X, b.Y, b.X + b.W - 1, b.Y + b.H - 1);
        return u is { } r ? (r.x0, r.y0, r.x1 - r.x0 + 1, r.y1 - r.y0 + 1) : null;
    }

    /// <summary>Which axes the selection resizes on: a lone object by its own rule, a block of
    /// Direct Map16 objects on both as one piece, anything mixed on neither.</summary>
    public (bool W, bool H) CanResizeSelection()
    {
        if (Selection.Count == 1) return CanResize(Selection.First());
        bool block = Selection.Count > 1 && Selection.All(i => i < objects.Count && objects[i].IsDm16);
        return (block, block);
    }

    /// <summary>What a block resize started from: the tiles under the selection, where they
    /// were, every object that was not selected, and where in the stream the block sat.</summary>
    private sealed class BlockAnchor
    {
        public required ushort[] Tiles;
        public required (int X, int Y, int W, int H) Box, Last;
        public required int At;
        public required List<LevelObject> Rest;
    }
    private BlockAnchor? groupAnchor;

    /// <summary>
    /// Resize whatever is selected by dragging <paramref name="edges"/> — <see cref="Resize"/>
    /// for one object, and for a block of Direct Map16 tiles a stretch of the block as a whole:
    /// the tiles under the selection are re-laid to the new box by <see cref="StretchMap"/>,
    /// axis by axis, and the objects are rebuilt from that grid the way a brush stamp is. The
    /// drag's live steps all measure from the block as it was at the press and share one undo
    /// entry, as an object resize does.
    /// </summary>
    public bool ResizeSelection(int edges, int dx, int dy, bool coalesce = false)
    {
        if (Selection.Count == 1) return Resize(Selection.First(), edges, dx, dy, coalesce);
        if (CanResizeSelection() != (true, true) || Target is not { } g) return false;
        if (!(coalesce && groupAnchor is not null))
        {
            if (SelectionBounds() is not { } b) return false;
            var tiles = new ushort[b.W * b.H];
            Array.Fill(tiles, Map16Grid.Empty);
            for (int y = 0; y < b.H; y++)
                for (int x = 0; x < b.W; x++)
                    if (ObjectAt(b.X + x, b.Y + y) is int o && Selection.Contains(o))
                        tiles[y * b.W + x] = (ushort)g.Get(b.X + x, b.Y + y);
            groupAnchor = new BlockAnchor
            {
                Tiles = tiles, Box = b, Last = b, At = Selection.Min(),
                Rest = objects.Where((_, i) => !Selection.Contains(i)).ToList(),
            };
            undo.Push([.. objects]);
            redo.Clear();
        }
        var a = groupAnchor!;
        var (x0, y0, w0, h0) = a.Box;
        // The smallest a run can go: one tile stays one, a pair can collapse to its leading
        // tile, a framed run keeps both edges.
        int minW = w0 >= 3 ? 2 : 1, minH = h0 >= 3 ? 2 : 1;
        int nx = x0, ny = y0, nw = w0, nh = h0;
        if ((edges & 2) != 0) nw = Math.Clamp(w0 + dx, minW, g.Width - x0);
        if ((edges & 1) != 0) { nw = Math.Clamp(w0 - dx, minW, x0 + w0); nx = x0 + w0 - nw; }
        if ((edges & 8) != 0) nh = Math.Clamp(h0 + dy, minH, g.Height - y0);
        if ((edges & 4) != 0) { nh = Math.Clamp(h0 - dy, minH, y0 + h0); ny = y0 + h0 - nh; }
        if ((nx, ny, nw, nh) == a.Last) return false;

        var cols = StretchMap(w0, nw, fromEnd: (edges & 1) == 0);
        var rows = StretchMap(h0, nh, fromEnd: (edges & 4) == 0);
        var grid = new ushort[nw * nh];
        for (int y = 0; y < nh; y++)
            for (int x = 0; x < nw; x++) grid[y * nw + x] = a.Tiles[rows[y] * w0 + cols[x]];
        var added = Dm16Saver.FromBrush(grid, nw, nh, nx, ny, Scene.Vertical);

        objects.Clear();
        objects.AddRange(a.Rest);
        int at = Math.Min(a.At, objects.Count);
        objects.InsertRange(at, added);
        Selection.Clear();
        for (int i = 0; i < added.Count; i++) Selection.Add(at + i);
        a.Last = (nx, ny, nw, nh);
        Dirty = true;
        Reconcile();
        return true;
    }

    /// <summary>
    /// Which source tile fills each slot when a run of <paramref name="n"/> tiles is re-laid
    /// over <paramref name="m"/>, dragged from its far end (<paramref name="fromEnd"/>) or its
    /// near one. One tile repeats. Two: the tile at the dragged edge carries on, so a two-wide
    /// block grows by copying its leading edge. Three or more: both edge tiles stay edges and
    /// the tile just inside the dragged edge fills the gap, so a framed box stays framed;
    /// shrinking drops the interior nearest the dragged edge, down to the two edges.
    /// </summary>
    public static int[] StretchMap(int n, int m, bool fromEnd)
    {
        var map = new int[m];
        for (int i = 0; i < m; i++)
            map[i] = n switch
            {
                1 => 0,
                2 => fromEnd ? (i == 0 ? 0 : 1) : (i == m - 1 ? 1 : 0),
                _ => fromEnd ? (i == m - 1 ? n - 1 : Math.Min(i, n - 2))
                             : (i == 0 ? 0 : Math.Max(1, n - (m - i))),
            };
        return map;
    }

    private bool SameBox(LevelObject a, LevelObject b)
        => a.AbsoluteX == b.AbsoluteX && a.AbsoluteY == b.AbsoluteY
           && DeclaredSize(a, ResizeInfo(a)) == DeclaredSize(b, ResizeInfo(b));

    /// <summary>The object at <paramref name="index"/> as a drag would leave it, or null when the
    /// object cannot be resized that way.</summary>
    private LevelObject? Resized(int index, int edges, int dx, int dy)
    {
        if (PreviewResize(index, edges, dx, dy) is not { } p) return null;
        var o = objects[index];
        var rz = ResizeInfo(o);
        var (w0, h0) = DeclaredSize(o, rz);
        if (o.IsDm16) return o.AtCell(p.X, p.Y, Scene.Vertical).Dm16Resized(p.W, p.H);
        // Same source on both axes (diagonal slopes): one nibble drives both, so apply
        // whichever the drag actually changed.
        bool one = rz.W == rz.H;
        int w = one && p.W == w0 ? p.H : p.W, h = p.H;
        // Some draw more than the size they declare: give back what the drag grew until it fits. What
        // cannot fit even so (a bush is never one wide) is refused.
        var (x0, y0) = o.Cell(Scene.Vertical);
        var had = LastCell(o);
        while (true)
        {
            // A dragged left or top edge follows the size it ends up with, so the far edge stays put.
            int x = (edges & 1) != 0 ? Math.Clamp(x0 - (w - w0), 0, (Target?.Width ?? Scene.Grid.Width) - 1) : x0;
            int y = (edges & 4) != 0 ? Math.Clamp(y0 - (one ? w - w0 : h - h0), 0, (Target?.Height ?? Scene.VisibleRows) - 1) : y0;
            var to = o.AtCell(x, y, Scene.Vertical)
                      .WithByte3(one ? ObjectEngine.WithSize(o.Byte3, rz.W, w)
                                     : ObjectEngine.WithSize(ObjectEngine.WithSize(o.Byte3, rz.W, w), rz.H, h));
            var last = LastCell(to);
            bool wide = x > last.X, deep = y > last.Y;
            bool narrower = w > w0 && (wide || one && deep), shorter = !one && h > h0 && deep;
            if (!narrower && !shorter)
                return x - last.X > Math.Max(0, x0 - had.X) || y - last.Y > Math.Max(0, y0 - had.Y) ? null : to;
            if (narrower) w--; else h--;
        }
    }

    /// <summary>Re-render the object stream and reconcile the image against it. This is what
    /// makes the optimistic paint honest: if the engine renders something different from what
    /// was painted (a clipped object, an overlap), the canvas ends up showing the ENGINE's
    /// answer rather than the guess.</summary>
    private void Reconcile()
    {
        Reconciles++;
        // Encode and run the EMULATED engine, which is what produced the baseline grid and
        // what the ImGui editor re-renders with. PortedObjectEngine is a C# reimplementation
        // and does not agree with it cell-for-cell, so mixing the two makes every edit look
        // like it changed parts of the level nobody touched.
        //
        // The render is TRACKED — every cell remembers which stream record wrote it — because
        // selection has to hug an object's real footprint, not its declared rectangle.
        var prov = new List<int>();
        int rows = rom.LevelHeightRows(Scene.Level.Number);
        var norm = LevelEncoder.NormalizeStream(objects, prov, ObjectEngine.Screens(Scene.Vertical, rows, Layer));
        var offsets = new List<int>();
        byte[] encoded = LevelEncoder.Encode(Scene.Level, norm, offsets);
        var streamOwner = new ushort[encoded.Length];
        for (int i = 0; i < norm.Count; i++)
        {
            if (prov[i] < 0) continue;                      // inserted screen jump: owned by nobody
            int end = i + 1 < norm.Count ? offsets[i + 1] : encoded.Length - 1;   // stop before 0xFF
            for (int b = offsets[i]; b < end; b++) streamOwner[b] = (ushort)(prov[i] + 1);
        }

        Map16Grid next;
        try
        {
            // The level's own height, as the first render used: LM levels can be taller than 27 rows.
            next = ObjectEngine.RenderEmulatedStream(rom, Scene.Level.Header, encoded, Layer,
                                                     streamOwner, out owners, out stacks,
                                                     heightRows: rows);
        }
        catch { return; }                      // emulation failed: keep the optimistic pixels

        // Bounds from the FULL writer stacks, so an object buried under a later one keeps its
        // real extent instead of shrinking to whatever is still visible.
        var b2 = new (int x0, int y0, int x1, int y1)?[objects.Count];
        if (owners is not null && stacks is not null)
            foreach (var (cell, ids) in stacks)
            {
                int x = cell % owners.Width, y = cell / owners.Width;
                foreach (ushort v in ids)
                {
                    if (v < 1 || v > objects.Count) continue;
                    b2[v - 1] = b2[v - 1] is { } e
                        ? (Math.Min(e.x0, x), Math.Min(e.y0, y), Math.Max(e.x1, x), Math.Max(e.y1, y))
                        : (x, y, x, y);
                }
            }
        bounds = b2;

        foreach (var cell in Changed(Target, next)) dirty.Add(cell);
        if (Layer == 0) Scene.ReplaceGrid(next); else Scene.ReplaceLayer2(next);
    }

    private static IEnumerable<(int X, int Y)> Changed(Map16Grid? a, Map16Grid b)
    {
        if (a is null)
        {
            // No previous grid (layer 2 just became an object layer): everything is new.
            for (int y = 0; y < b.Height; y++)
                for (int x = 0; x < b.Width; x++) yield return (x, y);
            yield break;
        }
        int w = Math.Min(a.Width, b.Width), h = Math.Min(a.Height, b.Height);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (a.Get(x, y) != b.Get(x, y)) yield return (x, y);
    }
}

/// <summary>Moving selected entries of an ordered list one slot, keeping the selection on them.
/// Shared by objects and sprites, whose z-order is both simply "later wins".</summary>
internal static class StreamOrder
{
    public static bool Nudge<T>(List<T> list, HashSet<int> selection, int step)
    {
        if (step is not (1 or -1) || selection.Count == 0) return false;
        var picked = new bool[list.Count];
        foreach (int i in selection) if (i >= 0 && i < list.Count) picked[i] = true;

        // Walk from the leading edge so a contiguous block shifts as one and a block already
        // against the end stays put instead of collapsing onto itself.
        bool any = false;
        for (int k = 0; k < list.Count; k++)
        {
            int i = step > 0 ? list.Count - 1 - k : k, j = i + step;
            if (!picked[i] || j < 0 || j >= list.Count || picked[j]) continue;
            (list[i], list[j]) = (list[j], list[i]);
            picked[i] = false; picked[j] = true;
            any = true;
        }
        if (!any) return false;
        selection.Clear();
        for (int i = 0; i < picked.Length; i++) if (picked[i]) selection.Add(i);
        return true;
    }
}
