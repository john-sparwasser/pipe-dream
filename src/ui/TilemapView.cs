using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace PipeDream.Ui;

/// <summary>
/// A grid of tiles, drawn from whatever pixels the session hands back for each cell's VALUE.
///
/// Two uses, one control: the Background tab's canvas (paintable) and the drawer sheet beside it
/// (a picker). They are the same thing — a grid of cells you point at — and the only difference
/// is which button does what, so the picker is a flag rather than a second class.
///
///   LEFT click/drag    lasso a rectangle of cells (canvas), or pick a tile (drawer)
///   LEFT drag INSIDE   move the lassoed block, as the GFX canvas's select tool moves pixels
///   LEFT drag a GRIP   grow or shrink the lasso; growing REPEATS the block into the new space
///   RIGHT click/drag   stamp — a COPY of the lassoed rectangle when there is one, else the
///                      drawer's tile
///
/// The same grammar as the level and Map16 canvases, including the precedence: a selection made
/// HERE outranks the one made in the drawer, exactly as a Map16 lasso outranks its 8x8 brush.
/// A one-cell lasso is therefore also the eyedropper — it carries whatever that cell holds,
/// which on layer 3 is a whole BG3 word, palette group and flips included.
///
/// Cells are composed into one surface rather than drawn one rectangle at a time, so a 64x64
/// layer 3 is a single blit at whatever fractional zoom the viewport lands on.
/// </summary>
public sealed class TilemapView : Control
{
    private readonly PixelBlit blit = new();
    private uint[]? surface, overlaySurface;
    private Avalonia.Media.Imaging.WriteableBitmap? bmp, overlayBmp;
    private bool stale = true;
    private int surfW, surfH;
    private readonly Stroke stroke;
    private (int Col, int Row)? hover;

    public int Cols { get; set; }
    public int Rows { get; set; }
    public int CellPx { get; set; } = 16;
    public double Zoom { get; set; } = 2;

    /// <summary>Take the whole width offered instead of a fixed <see cref="Zoom"/> — what a
    /// drawer sheet wants, where the width is the splitter's to decide and a fixed zoom leaves
    /// dead desk beside the tiles. Zoom then follows the drawer, including a splitter drag,
    /// because measure runs again on every resize.</summary>
    public bool FitWidth { get; set; }

    /// <summary>What shows where a cell has nothing — the level's back-area colour, which is
    /// exactly what the console shows through a transparent tile. Zero leaves those cells clear,
    /// so whatever the view sits on shows through (the overworld's desk between its areas).</summary>
    public uint Backdrop { get; set; } = 0xFF000000;

    /// <summary>(column, row) → the cell's value, or -1 for "nothing here".</summary>
    public Func<int, int, int>? CellAt { get; set; }

    /// <summary>A cell value → its CellPx × CellPx pixels, or null when it draws nothing.</summary>
    public Func<int, uint[]?>? CellPixels { get; set; }

    /// <summary>The grain a lasso, a move or a grow snaps to, as the block of cells a cell belongs
    /// to — a 16x16 tile over an 8x8 canvas, say, whose grid need not line up with the cells'
    /// own (the overworld's lower map is offset by a cell). Null: every cell is its own block.</summary>
    public Func<int, int, (int X, int Y, int W, int H)>? Snap { get; set; }

    /// <summary>The layer being edited is the overlay, not the cells: the drag preview of the
    /// cells is wrong for it, so the owner draws its own (through OverlayPixels) and this draws none.</summary>
    public bool EditsOverlay { get; set; }

    /// <summary>What a click inside the selection that never moves does. On, it re-anchors the
    /// lasso to that one cell — how the layer 3 eyedropper is aimed at a cell inside a block. Off,
    /// the selection stays as it is: a block being carried around must survive a click on it.</summary>
    public bool ReanchorOnClick { get; set; } = true;

    /// <summary>Whether a lasso has grips to grow it by. Off, a press anywhere in the selection
    /// moves it and a press outside starts a new lasso — for a grid of whole tiles, where a grip
    /// would cover most of a small block and every drag near an edge grew it instead of moving it.</summary>
    public bool Resizable { get; set; } = true;

    /// <summary>A second layer drawn over the cells, by (column, row) cell index, transparent
    /// where 0: something to see the map THROUGH — the overworld's level tiles above the land
    /// being painted. It is context only: a lasso, a drag preview and a paint never touch it.</summary>
    public Func<int, int, uint[]?>? OverlayPixels { get; set; }

    /// <summary>Drawer mode: left picks a tile instead of lassoing, and nothing is paintable.</summary>
    public bool PickOnLeft { get; set; }

    /// <summary>A picking map that still repaints as the pointer moves — for chrome that follows
    /// the hover cell (a piece about to be laid). Off, a picking map only repaints on a click.</summary>
    public bool RepaintOnHover { get; set; }

    /// <summary>What a moved block leaves behind in the drag preview, by (column, row): the
    /// map's fill under a block being lifted, the map itself under one already floating — so the
    /// hole reads as what will be there, not as a black gap. Null paints the backdrop.</summary>
    public Func<int, int, uint[]?>? HolePixels { get; set; }

    /// <summary>Chrome drawn over everything each frame, given the on-screen size of one cell:
    /// labels and marks that must read at any zoom and are never part of a stroke.</summary>
    public Action<DrawingContext, double>? Decorate { get; set; }

    /// <summary>With <see cref="Snap"/>: a lasso is exactly the block under the press, and dragging
    /// does not grow it across others — for a sheet of pieces where one pick means one piece.</summary>
    public bool PickWhole { get; set; }

    /// <summary>Drawer mode with a block brush: a left DRAG lassos a rectangle of the sheet and
    /// raises <see cref="BlockPicked"/> — the level's Tiles drawer gesture — while a click still
    /// picks one tile. The lasso stays drawn on the sheet as the armed block.</summary>
    public bool LassoPicks { get; set; }

    /// <summary>The armed cell, drawn as a selection. In drawer mode this is the brush.</summary>
    public int? Selected { get; set; }

    /// <summary>The lassoed rectangle in cells, or null. A stamp copies THIS when it exists —
    /// the canvas outranks the drawer, which is what makes a one-cell lasso an eyedropper.</summary>
    public (int X, int Y, int W, int H)? Selection { get; private set; }

    /// <summary>The footprint a stamp would cover, for the cursor outline: the lasso's size, or
    /// one cell when the drawer's tile is what would land.</summary>
    public (int W, int H) Brush => Selection is { } s ? (s.W, s.H) : (1, 1);

    /// <summary>
    /// A finished selection drag: where the block came from, where it is now, and whether the
    /// source should be left behind. The owner does the writing — this control knows what cells
    /// SHOW, not what they mean, and a layer's idea of "blank" is the layer's business.
    ///
    /// Resize and move are the same event because they are the same write: fill the new
    /// rectangle by repeating the old one. When the sizes match that repeat is a plain copy, so
    /// a move needs no case of its own — only the extra step of clearing what it left.
    /// </summary>
    public readonly record struct SelectionDrag(
        (int X, int Y, int W, int H) From, (int X, int Y, int W, int H) To, bool Move)
    {
        /// <summary>
        /// Which source cell fills destination cell (<paramref name="col"/>, <paramref name="row"/>).
        /// The one place this mapping lives: the drag preview and the write that lands on release
        /// have to agree, and "what you saw is what you got" is the whole point of the preview.
        ///
        /// A move follows the block, so the offset is straight. A grow REPEATS, and the repeat is
        /// phased on the old rectangle's own origin rather than the new one's, so the cells that
        /// were already there do not shift while the space beside them fills in.
        /// </summary>
        public (int Col, int Row) Source(int col, int row)
            => Move ? (From.X + col - To.X, From.Y + row - To.Y)
                    : (From.X + Wrap(col - From.X, From.W), From.Y + Wrap(row - From.Y, From.H));

        /// <summary>Index into a repeating pattern, for offsets that run negative — growing a
        /// selection LEFTWARDS is the case C#'s % gets wrong on its own.</summary>
        private static int Wrap(int i, int n) => n <= 0 ? 0 : (i % n + n) % n;
    }

    public event EventHandler<(int Col, int Row)>? Painted;
    public event EventHandler? StrokeEnded;
    public event EventHandler<(int Col, int Row)>? Picked;
    /// <summary>A block of the sheet was lassoed (see <see cref="LassoPicks"/>).</summary>
    public event EventHandler<(int X, int Y, int W, int H)>? BlockPicked;
    public event EventHandler? SelectionChanged;
    public event EventHandler<SelectionDrag>? SelectionDragged;


    /// <summary>Show this block as the lassoed one, or none: a drawer sheet that stands in for
    /// several sheets puts back the block armed on the one it now shows.</summary>
    public void ShowBlock((int X, int Y, int W, int H)? block) { Selection = block; InvalidateVisual(); }

    /// <summary>Drop the lasso — a drawer pick, or a click on the desk beside the grid.</summary>
    public void ClearSelection()
    {
        if (Selection is null) return;
        Selection = null;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    public TilemapView()
    {
        Overlay.Follow(this);
        Focusable = true;
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        stroke = new(c => Painted?.Invoke(this, c));
    }

    /// <summary>Rebuild the surface on the next render. Called after anything that changes what
    /// a cell shows — a stamp, an undo, a repointed GFX slot, a palette edit.</summary>
    public void Invalidate() { stale = true; InvalidateVisual(); }

    /// <summary>Rebuild only these cells on the next render, into the surface as it stands. What
    /// a block in flight asks for: the few hundred cells it left and landed on, not the seventeen
    /// thousand around them. A full rebuild already pending covers it.</summary>
    public void InvalidateRegion((int X, int Y, int W, int H) r)
    {
        if (stale) return;
        int x0 = Math.Max(0, r.X), y0 = Math.Max(0, r.Y), x1 = Math.Min(Cols, r.X + r.W), y1 = Math.Min(Rows, r.Y + r.H);
        if (x1 <= x0 || y1 <= y0) return;
        dirty.Add((x0, y0, x1 - x0, y1 - y0));
        InvalidateVisual();
    }

    /// <summary>Rebuild the cells <paramref name="changed"/> picks out — the animation tick's few
    /// dozen moving tiles. Runs of a row are gathered into one rectangle so the list stays short.</summary>
    public void InvalidateWhere(Func<int, int, bool> changed)
    {
        if (stale) return;
        for (int row = 0; row < Rows; row++)
        {
            int run = -1;
            for (int col = 0; col <= Cols; col++)
            {
                bool hit = col < Cols && changed(col, row);
                if (hit && run < 0) run = col;
                else if (!hit && run >= 0) { dirty.Add((run, row, col - run, 1)); run = -1; }
            }
        }
        if (dirty.Count > 0) InvalidateVisual();
    }

    private readonly List<(int X, int Y, int W, int H)> dirty = [];

    /// <summary>Grid size changed too, so the control has to re-measure as well.</summary>
    public void Reshape(int cols, int rows, int cellPx)
    {
        Cols = cols; Rows = rows; CellPx = cellPx;
        stale = true;
        InvalidateMeasure();
        InvalidateVisual();
    }

    private double Step => CellPx * Zoom;

    protected override Size MeasureOverride(Size availableSize)
    {
        // Never below 1: a drawer dragged narrower than one tile per cell would otherwise shrink
        // the sheet away rather than scroll it.
        if (FitWidth && Cols > 0 && CellPx > 0 && double.IsFinite(availableSize.Width))
            Zoom = Math.Max(1, availableSize.Width / (Cols * CellPx));
        return new(Cols * Step, Rows * Step);
    }

    /// <summary>The cell under the pointer, or null when it is off the grid — what the gutter
    /// readout asks for.</summary>
    public (int Col, int Row)? Hover => hover;

    /// <summary>Screen point → the cell under it, or null past the grid.</summary>
    public (int Col, int Row)? At(Point p) => Lasso.CellAt(p, Step, Cols, Rows);

    /// <summary>The whole surface from scratch — a reshape, or anything that may have changed
    /// every cell. The bitmaps are kept and written into when the size has not changed: a new
    /// bitmap is a new texture for the compositor to upload, and this used to make two per tick.</summary>
    private void Compose()
    {
        stale = false;
        dirty.Clear();
        surfW = Cols * CellPx; surfH = Rows * CellPx;
        if (surfW <= 0 || surfH <= 0) { surface = null; bmp = null; overlayBmp = null; return; }
        if (surface is null || surface.Length != surfW * surfH)
        {
            surface = new uint[surfW * surfH];
            bmp = null;                                  // size changed: the bitmap follows it
            overlayBmp = null;
        }
        Array.Fill(surface, Backdrop);
        if (CellAt is not null && CellPixels is not null)
            for (int row = 0; row < Rows; row++)
                for (int col = 0; col < Cols; col++) PaintCell(col, row, clear: false);
        bmp = Uploaded(bmp, surface, 0, surfH);

        // The overlay is its own bitmap, drawn AFTER the selection and the drag preview: it is
        // the layer above the one being edited, so a block dragged under it passes beneath, as
        // it will once dropped, instead of covering it and letting it snap back on release.
        if (OverlayPixels is null) { overlaySurface = null; overlayBmp = null; return; }
        overlaySurface = overlaySurface?.Length == surfW * surfH ? overlaySurface : new uint[surfW * surfH];
        Array.Clear(overlaySurface);
        bool any = false;
        for (int row = 0; row < Rows; row++)
            for (int col = 0; col < Cols; col++) any |= PaintOverlay(col, row, clear: false);
        // An overlay with nothing in it is not drawn at all, rather than blitting 4MB of clear.
        overlayBmp = any ? Uploaded(overlayBmp, overlaySurface, 0, surfH) : null;
    }

    /// <summary>Only the dirty rectangles, into the surface as it stands, and only their rows up
    /// to the compositor. Falls back to the whole thing when there is nothing to update in
    /// place — no surface yet, or an overlay that has to come into being.</summary>
    private void ComposeDirty()
    {
        if (surface is null || bmp is null || (OverlayPixels is not null && overlayBmp is null)) { Compose(); return; }
        int rowFrom = surfH, rowTo = 0;
        foreach (var r in dirty)
        {
            for (int row = r.Y; row < r.Y + r.H; row++)
                for (int col = r.X; col < r.X + r.W; col++)
                {
                    PaintCell(col, row, clear: true);
                    if (OverlayPixels is not null) PaintOverlay(col, row, clear: true);
                }
            rowFrom = Math.Min(rowFrom, r.Y * CellPx);
            rowTo = Math.Max(rowTo, (r.Y + r.H) * CellPx);
        }
        dirty.Clear();
        if (rowTo <= rowFrom) return;
        LevelBitmap.Upload(bmp, surface, surfW, rowFrom, rowTo);
        if (overlayBmp is not null && overlaySurface is not null) LevelBitmap.Upload(overlayBmp, overlaySurface, surfW, rowFrom, rowTo);
    }

    /// <summary>One cell's pixels into the surface. <paramref name="clear"/> puts the backdrop
    /// down first — a repaint of a cell that already holds something — where a full compose has
    /// already filled the whole surface with it.</summary>
    private void PaintCell(int col, int row, bool clear)
    {
        int ox = col * CellPx, oy = row * CellPx;
        if (clear)
            for (int y = 0; y < CellPx; y++) Array.Fill(surface!, Backdrop, (oy + y) * surfW + ox, CellPx);
        int v = CellAt!(col, row);
        if (v < 0 || CellPixels!(v) is not { } px) return;
        for (int y = 0; y < CellPx; y++)
            for (int x = 0; x < CellPx; x++)
            {
                uint c = px[y * CellPx + x];
                // Colour 0 is transparent in a BG or layer-3 tile: the backdrop stays, which is
                // what the console shows through it.
                if (c != 0) surface![(oy + y) * surfW + ox + x] = c;
            }
    }

    /// <summary>One cell's overlay pixels; true when it put any down.</summary>
    private bool PaintOverlay(int col, int row, bool clear)
    {
        int ox = col * CellPx, oy = row * CellPx;
        if (clear)
            for (int y = 0; y < CellPx; y++) Array.Clear(overlaySurface!, (oy + y) * surfW + ox, CellPx);
        if (OverlayPixels!(col, row) is not { } px) return false;
        bool any = false;
        for (int y = 0; y < CellPx; y++)
            for (int x = 0; x < CellPx; x++)
            {
                uint c = px[y * CellPx + x];
                if (c != 0) { overlaySurface![(oy + y) * surfW + ox + x] = c; any = true; }
            }
        return any;
    }

    /// <summary>The surface's rows into <paramref name="into"/> when it is the right size, else a
    /// new bitmap of the right size.</summary>
    private Avalonia.Media.Imaging.WriteableBitmap Uploaded(Avalonia.Media.Imaging.WriteableBitmap? into, uint[] px, int rowFrom, int rowTo)
    {
        if (into is null || into.PixelSize.Width != surfW || into.PixelSize.Height != surfH)
            return LevelBitmap.FromPixels(px, surfW, surfH);
        LevelBitmap.Upload(into, px, surfW, rowFrom, rowTo);
        return into;
    }

    /// <summary>What Render does before drawing, for a test that has no frame to render: the
    /// surface brought up to date by whichever path is pending.</summary>
    internal void ComposeForTests() { if (stale) Compose(); else if (dirty.Count > 0) ComposeDirty(); }
    internal uint[]? SurfaceForTests => surface;
    internal uint[]? OverlaySurfaceForTests => overlaySurface;

    public override void Render(DrawingContext ctx)
    {
        if (stale) Compose();
        else if (dirty.Count > 0) ComposeDirty();
        var full = new Rect(0, 0, Cols * Step, Rows * Step);
        if (bmp is null)
        {
            // Nothing composed yet: the backdrop, or nothing at all when it is clear.
            if (Backdrop != 0) ctx.FillRectangle(new SolidColorBrush(Rgba(Backdrop)), full);
            return;
        }
        // Every layer in ONE blit, bottom to top (PixelBlit.Draw): the block being dragged travels
        // UNDER the overlay layer, where it will land.
        var layers = new List<PixelBlit.Layer>(3);
        if (LiveDrag is { } drag && !EditsOverlay) AddDragPreview(layers, drag);
        if (overlayBmp is { } over) layers.Add(new(over, new Rect(0, 0, surfW, surfH), full));
        blit.Draw(this, ctx, bmp, new Rect(0, 0, surfW, surfH), full, VisualRoot?.RenderScaling ?? 1, [.. layers]);
        Decorate?.Invoke(ctx, Step);

        // The armed tile wears the same border as the Map16 and 8x8 drawers' picks.
        if (Selected is { } sel && Cols > 0) Overlay.Selection(ctx, CellRect((sel % Cols, sel / Cols, 1, 1)));
        // Solid while it is dragged out, marching once it is let go.
        if (Selection is { } lasso)
            if (lassoStart is null) Overlay.Selection(ctx, CellRect(lasso)); else Overlay.Band(ctx, CellRect(lasso));
        // The cursor, one cell, and ONLY when there is no lasso. It used to outline the whole
        // stamp footprint instead, which with a lasso up put a second rectangle of exactly the
        // selection's size chasing the pointer around the selection itself — two reticles for
        // one gesture, and the drawn one is the one you can grab.
        if (hover is { } h && !PickOnLeft && Selection is null) Overlay.Hover(ctx, CellRect(Snap?.Invoke(h.Col, h.Row) ?? (h.Col, h.Row, 1, 1)));
        if (Selection is { } grips && !PickOnLeft && Resizable) Grips.Draw(ctx, CellRect(grips));
    }

    private Rect CellRect((int X, int Y, int W, int H) r)
        => new(r.X * Step, r.Y * Step, r.W * Step, r.H * Step);

    /// <summary>The drag as it stands right now, or null between drags — the same value that will
    /// be raised on release, which is what lets the preview and the result be the same thing.</summary>
    public SelectionDrag? LiveDrag
        => dragFrom is { } f && Selection is { } t && t != f
           ? new SelectionDrag(f, t, dragEdge == (0, 0)) : null;

    private Avalonia.Media.Imaging.WriteableBitmap? dragBmp, dragRetired, holeBmp, holeRetired;
    private (int X, int Y, int W, int H)? holeBmpFor;
    private SelectionDrag? dragBmpFor;

    /// <summary>
    /// The tiles under the drag, drawn where they are going while you are still dragging. Without
    /// it the rectangle moves and its contents do not, and a repeat cannot be judged at all until
    /// it has already been written.
    ///
    /// A move also empties where it came from, because that is what it will do: seeing the gap
    /// open is how you tell a move from a copy without letting go first. Both go on the stack
    /// the Render blit draws, rather than being blitted here: see <see cref="PixelBlit.Draw"/>.
    /// </summary>
    private void AddDragPreview(List<PixelBlit.Layer> layers, SelectionDrag d)
    {
        if (CellAt is not { } at || CellPixels is not { } pixels) return;
        if (d.Move)
        {
            // Built once per drag: the hole's rectangle is fixed from the press to the release.
            // The backdrop wherever HolePixels has nothing (or there is no HolePixels at all).
            int hw = d.From.W * CellPx, hh = d.From.H * CellPx;
            if (holeBmp is null || holeBmpFor != d.From)
            {
                var px = new uint[hw * hh];
                Array.Fill(px, Backdrop);
                if (HolePixels is { } under)
                    for (int r = 0; r < d.From.H; r++)
                        for (int c = 0; c < d.From.W; c++)
                        {
                            if (under(d.From.X + c, d.From.Y + r) is not { } cell) continue;
                            for (int y = 0; y < CellPx; y++)
                                for (int x = 0; x < CellPx; x++)
                                    px[(r * CellPx + y) * hw + c * CellPx + x] = cell[y * CellPx + x];
                        }
                holeRetired?.Dispose();
                holeRetired = holeBmp;
                holeBmp = LevelBitmap.FromPixels(px, hw, hh);
                holeBmpFor = d.From;
            }
            layers.Add(new(holeBmp, new Rect(0, 0, hw, hh), new Rect(d.From.X * Step, d.From.Y * Step, d.From.W * Step, d.From.H * Step)));
        }

        int w = d.To.W * CellPx, h = d.To.H * CellPx;
        if (w <= 0 || h <= 0) return;
        // Rebuilt only when the drag actually moves a cell — a repaint at the same rectangle
        // (the tile animation stepping, say) reuses the bitmap.
        if (dragBmp is null || dragBmpFor != d)
        {
            var px = new uint[w * h];               // 0 is transparent: the canvas shows through
            for (int r = 0; r < d.To.H; r++)
                for (int c = 0; c < d.To.W; c++)
                {
                    var (sc, sr) = d.Source(d.To.X + c, d.To.Y + r);
                    int v = at(sc, sr);
                    if (v < 0 || pixels(v) is not { } tile) continue;
                    for (int y = 0; y < CellPx; y++)
                        for (int x = 0; x < CellPx; x++)
                            if (tile[y * CellPx + x] is var col && col != 0)
                                px[(r * CellPx + y) * w + c * CellPx + x] = col;
                }
            // Parked rather than disposed on the spot: the draw that used it was RECORDED this
            // frame and runs later, and freeing it under the compositor is the crash PixelBlit
            // documents. One frame of grace is enough, and one bitmap is the whole backlog.
            dragRetired?.Dispose();
            dragRetired = dragBmp;
            dragBmp = LevelBitmap.FromPixels(px, w, h);
            dragBmpFor = d;
        }
        layers.Add(new(dragBmp, new Rect(0, 0, w, h), new Rect(d.To.X * Step, d.To.Y * Step, d.To.W * Step, d.To.H * Step)));
    }

    /// <summary>Composition packs 0xAABBGGRR, which is not the order Color takes.</summary>
    private static Color Rgba(uint c)
        => Color.FromArgb((byte)(c >> 24), (byte)c, (byte)(c >> 8), (byte)(c >> 16));

    /// <summary>Grip size in screen pixels — a 64x64 layer 3 zoomed out has cells smaller than
    /// a comfortable grab.</summary>
    private const double GripPx = 9;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var p = e.GetPosition(this);
        if (At(p) is not { } cell) return;
        var props = e.GetCurrentPoint(this).Properties;
        if (PickOnLeft)
        {
            if (LassoPicks && props.IsLeftButtonPressed)
            {
                BeginSelection(cell.Col, cell.Row);      // settles on release: one cell picks, more is a block
                e.Pointer.Capture(this);
            }
            else Picked?.Invoke(this, cell);
        }
        else if (props.IsRightButtonPressed)
        {
            stroke.Begin(cell);
            e.Pointer.Capture(this);
        }
        else if (props.IsLeftButtonPressed)
        {
            PressAt(p);
            e.Pointer.Capture(this);
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var at = e.GetPosition(this);
        var cell = At(at);
        // A lasso only grows under a held button. A release this control never saw (the pointer
        // let go elsewhere) must not leave it following the bare pointer around.
        if (lassoStart is not null && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { lassoStart = null; InvalidateVisual(); }
        if (cell != hover) { hover = cell; if (!PickOnLeft || RepaintOnHover) InvalidateVisual(); }
        // The move arrows say the selection is draggable before you press, the same tell the GFX
        // canvas gives; a grip says which way it would grow.
        Cursor = PickOnLeft || stroke.Active || lassoStart is not null ? null
               : dragFrom is not null ? Grips.CursorFor(dragEdge) ?? UiCursors.Move
               : Selection is { } sel && EdgeAt(at, sel) is var edge && edge != (0, 0)
                   ? Grips.CursorFor(edge)
               : GrabAt(at) == Grab.Move ? UiCursors.Move : null;
        if (!stroke.Active) MoveTo(at);
        else if (cell is { } c) stroke.MoveTo(c);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        e.Pointer.Capture(null);
        if (PickOnLeft && LassoPicks && lassoStart is not null && Selection is { } picked)
        {
            lassoStart = null;
            InvalidateVisual();                   // the band settles into a pick
            if (picked is { W: 1, H: 1 }) { ClearSelection(); Picked?.Invoke(this, (picked.X, picked.Y)); }
            else BlockPicked?.Invoke(this, picked);
            return;
        }
        Release();
        if (stroke.End()) StrokeEnded?.Invoke(this, EventArgs.Empty);
    }

    // ---- selection drags ----
    //
    // Three things a left press can start, and which one is decided by WHERE it lands: on one of
    // the selection's grips it resizes, inside the selection it moves the block, anywhere else it
    // starts a fresh lasso. Press/move/release are public because that is the behaviour worth
    // testing, and synthesising pointer events would be testing Avalonia instead.

    public enum Grab { Lasso, Move, Resize }

    private (int Col, int Row)? lassoStart;
    private (int X, int Y, int W, int H)? dragFrom;     // the rect the drag started from
    private (int Col, int Row) dragGrab;                // the cell the pointer grabbed
    private (int DX, int DY) dragEdge;                  // which grip, (0,0) for a move

    /// <summary>A drag is running, which is what suppresses the stamp reticle.</summary>
    public bool Dragging => dragFrom is not null || lassoStart is not null;

    /// <summary>What a press at this point would start.</summary>
    public Grab GrabAt(Point p)
        => Selection is not { } s ? Grab.Lasso
         : EdgeAt(p, s) != (0, 0) ? Grab.Resize
         : At(p) is { } c && Lasso.Contains(s, c) ? Grab.Move : Grab.Lasso;

    private (int DX, int DY) EdgeAt(Point p, (int X, int Y, int W, int H) s)
        => Resizable ? Grips.EdgeAt(p, CellRect(s), GripPx) : (0, 0);

    public void PressAt(Point p)
    {
        if (At(p) is not { } cell) return;
        if (Selection is { } s && GrabAt(p) is var kind && kind != Grab.Lasso)
        {
            dragFrom = s;
            dragGrab = cell;
            dragEdge = kind == Grab.Resize ? EdgeAt(p, s) : (0, 0);
            return;
        }
        // A press starts the lasso and settles it at one cell straight away, so a plain
        // click IS a selection — there is no drag threshold to discover.
        BeginSelection(cell.Col, cell.Row);
    }

    public void MoveTo(Point p)
    {
        if (dragFrom is { } from)
        {
            // Clamped: a fast drag past an edge lands ON the edge rather than stopping dead.
            if (Lasso.Clamped(p, Step, Cols, Rows) is not { } cell) return;
            SetSelection(dragEdge == (0, 0) ? Snapped(Lasso.Moved(from, dragGrab, cell, Cols, Rows), keepSize: true)
                                            : Snapped(Grips.Resized(from, dragEdge, cell)));
            return;
        }
        if (lassoStart is not null && At(p) is { } l) ExtendSelection(l.Col, l.Row);
    }

    public void Release()
    {
        lassoStart = null;
        InvalidateVisual();                       // the band settles into a selection
        if (dragFrom is not { } from) return;
        dragFrom = null;
        dragRetired?.Dispose();
        dragRetired = dragBmp;                     // the preview's job is over; the map has it now
        dragBmp = null; dragBmpFor = null;
        InvalidateVisual();                       // the grips move with it
        if (Selection is not { } to) return;
        // A press inside the selection that never moved is a click, and a click is how you
        // re-anchor a one-cell lasso — the eyedropper has to survive being aimed at a selection.
        // Settled, not begun: the pointer is already up, so nothing may go on extending it.
        if (to == from && dragEdge == (0, 0)) { if (ReanchorOnClick) SetSelection(Snapped((dragGrab.Col, dragGrab.Row, 1, 1))); return; }
        if (to != from) SelectionDragged?.Invoke(this, new SelectionDrag(from, to, dragEdge == (0, 0)));
    }

    /// <summary>
    /// Anchor a lasso at this cell and settle it there — the gesture a left press starts.
    /// Public because it is the behaviour worth testing, and driving it through synthesised
    /// pointer events would be testing Avalonia rather than this.
    /// </summary>
    public void BeginSelection(int col, int row)
    {
        lassoStart = (col, row);
        SetLasso((col, row));
    }

    /// <summary>Grow the lasso to cover the anchor and this cell, in either direction.</summary>
    public void ExtendSelection(int col, int row) => SetLasso((col, row));

    private void SetLasso((int Col, int Row) to)
    {
        if (lassoStart is not { } from) return;
        SetSelection(PickWhole && Snap is not null ? Snapped((from.Col, from.Row, 1, 1)) : Snapped(Lasso.Span(from, to)));
    }

    /// <summary>The rectangle on the snap grid: its corners' blocks, spanned — or, for a move,
    /// the block its corner lands in with the size it had, so a block dragged between the
    /// overworld's two maps lands on the grid of the map it arrives in.</summary>
    private (int X, int Y, int W, int H) Snapped((int X, int Y, int W, int H) r, bool keepSize = false)
    {
        if (Snap is not { } snap) return r;
        var a = snap(r.X, r.Y);
        if (keepSize) return (a.X, a.Y, r.W, r.H);
        var b = snap(r.X + r.W - 1, r.Y + r.H - 1);
        return Lasso.Span((a.X, a.Y), (b.X + b.W - 1, b.Y + b.H - 1));
    }

    private void SetSelection((int X, int Y, int W, int H) next)
    {
        if (Selection == next) return;
        Selection = next;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    /// <summary>The plain wheel scrolls the map (Shift: sideways), at twice the scroll viewer's
    /// own rate like the level and Map16 views. Zooming is Alt/Cmd+wheel, and that is the
    /// window's: its tunnelling handlers take the chord before it gets here — on the map as a
    /// slider step (DeskWheel), on the drawer sheet as a drawer resize (DrawerWheel). The drawer
    /// sheet's plain wheel is its scroll viewer's.</summary>
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (FitWidth || this.FindAncestorOfType<ScrollViewer>() is not { } sv) return;
        var d = new Vector(e.Delta.X, e.Delta.Y) * 100;
        sv.Offset -= e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? new Vector(d.Y, d.X) : d;
        e.Handled = true;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        hover = null;
        InvalidateVisual();
    }
}
