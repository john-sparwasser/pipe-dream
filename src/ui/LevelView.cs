using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace PipeDream.Ui;

/// <summary>
/// The level canvas. Controls are a deliberate match for the ImGui editor's ObjectTool, so
/// muscle memory carries over:
///
///   RIGHT click/drag   place: the armed catalog object, else the drawer's Map16 tile as a
///                      Direct Map16 object. A selection does NOT change what it does —
///                      pick a tile, right-click, it lands there.
///   RIGHT click        with a selection, duplicate it at the cursor — the level's own tiles
///                      outrank the drawer's; deselect to place from the drawer again
///   LEFT click         on a selected object → drag to move it, live under the cursor
///                      elsewhere            → rubber-band select (live, while dragging)
///   LEFT click, still  cycle the overlap stack under the cursor (LM-style: topmost, then
///                      the one beneath, wrapping)
///   CTRL + LEFT drag   grab the covered tiles as the stamp brush instead of selecting
///   ALT + LEFT click   eyedropper: select the CGRAM colour under the pixel
///   DELETE             delete the selection
///   WHEEL              scroll horizontally (SHIFT: vertically). Vertical levels keep the
///                      normal up/down wheel. ALT/CMD + WHEEL zooms (the window's, about the
///                      cursor); CTRL + WHEEL reorders the selection in its stream.
///
/// Painting on the LEFT button was the obvious guess and the wrong one — in this editor the
/// left button belongs to selection, exactly as in Lunar Magic.
///
/// This file is the state, the events and the input. Drawing is in LevelView.Drawing.cs, the
/// exits and entrances overlays in LevelView.Overlays.cs, the camera view in LevelView.Camera.cs.
/// </summary>
public partial class LevelView : Control
{
    public static readonly StyledProperty<double> ZoomProperty =
        AvaloniaProperty.Register<LevelView, double>(nameof(Zoom), 2.0);

    public double Zoom
    {
        get => GetValue(ZoomProperty);
        set => SetValue(ZoomProperty, value);
    }

    /// <summary>Scroll offset in level pixels (not screen pixels). Zero in the app: the control
    /// measures to the WHOLE level and the hosting ScrollViewer does the scrolling, so
    /// control-local coordinates are already level coordinates. ponytail: kept because it makes
    /// hit-testing testable without a ScrollViewer — set it and you are simulating a scroll,
    /// nothing more.</summary>
    public Point Origin { get; set; }

    public LevelBitmap? Source { get; set; }
    public LevelEdit? Edit { get; set; }

    /// <summary>Sprite editing, active in <see cref="EditMode.Sprites"/>. Esc toggles between
    /// the two modes, exactly as in the ImGui editor.</summary>
    public SpriteEdit? Sprites { get; set; }

    public enum EditMode { Objects, Sprites }
    public EditMode Mode { get; set; } = EditMode.Objects;

    /// <summary>Which screen a cell belongs to. Vertical levels stack their screens down the
    /// same 16-cell-wide column, so the axis swaps with the level's mode.</summary>
    public int ScreenOf((int X, int Y) cell) => (Vertical ? cell.Y : cell.X) / 16;

    /// <summary>Sprite number armed from the catalog, or -1. Right-click places it.</summary>
    public int CatalogSprite { get; set; } = -1;

    /// <summary>The armed sprite's extra bits and bytes: a custom sprite's list entry gives them;
    /// (0, null) is SMW's own, sized by the size table.</summary>
    public (int Extra, byte[]? Bytes) CatalogSpriteData { get; set; }

    /// <summary>Object number armed from the Objects catalog, or -1. Right-click places it
    /// INSTEAD of stamping the tile brush; arming one is explicit, so it wins.</summary>
    public int CatalogObject { get; set; } = -1;

    public event EventHandler? SpritesChanged;

    /// <summary>Selected sprites moved by (Dx, Dy) cells during a live drag — the cheap
    /// overlay-shift refresh, not the full sprite-list rebuild SpritesChanged asks for.</summary>
    public event EventHandler<(int Dx, int Dy)>? SpritesMoved;
    public int Phase { get; set; }
    public bool ShowGrid { get; set; } = true;

    /// <summary>A mode's own cursor affordance — the resize grips, the hand over a draggable
    /// object, the move over an entrance marker. Ignored while the camera has the cursor: the
    /// camera is drawn over every mode, so the mode underneath must not paint over the hand that
    /// says the thing under the pointer can be picked up.</summary>
    private Cursor ModeCursor { set { if (!cameraCursor && !overlayCursor) Cursor = value; } }

    /// <summary>Set for the length of one pointer move when an overlay control (an exit badge or
    /// button, an entrance marker) is under the pointer: it is drawn over the layer, so the
    /// layer's cursor must not claim it.</summary>
    private bool overlayCursor;

    /// <summary>The hitbox of the tile at a cell, when the hitbox overlay is on; null turns it
    /// off. The window supplies it because the shape comes from the ROM's tables and the level's
    /// tileset, neither of which this view holds.</summary>
    public Func<int, int, Hitbox>? Hitboxes { get; set; }

    /// <summary>What each block releases when hit, drawn over it, with the tile at a cell to
    /// ask it about; both null turns it off.</summary>
    public SpawnOverlay? Spawns { get; set; }
    public Func<int, int, int>? TileAt { get; set; }
    public bool Vertical { get; set; }

    public (int X, int Y)? HoverCell { get; private set; }
    public (int X, int Y)? LastClickedCell { get; private set; }

    /// <summary>Raised for every cell a RIGHT drag passes through — the paint stroke.</summary>
    public event EventHandler<(int X, int Y)>? CellPainted;
    public event EventHandler? StrokeEnded;
    public event EventHandler<(int X, int Y)>? CellPressed;

    /// <summary>Right-click with a selection: duplicate it here.</summary>
    public event EventHandler<(int X, int Y)>? DuplicateRequested;

    /// <summary>Right-click with a catalog object armed: place it here.</summary>
    public event EventHandler<(int X, int Y)>? PlaceRequested;

    /// <summary>Alt+left-click: sample the CGRAM colour under this LEVEL PIXEL (not cell — a
    /// 16x16 cell holds up to 16 colours, so the pixel is the whole question).</summary>
    public event EventHandler<(int X, int Y)>? SampleRequested;

    /// <summary>Ctrl+drag finished: take these cells as the stamp brush.</summary>
    public event EventHandler<(int X, int Y, int W, int H)>? GrabRequested;

    public event EventHandler? SelectionChanged;
    public event EventHandler? DeleteRequested;

    /// <summary>Wheel scrolling is handled here (horizontal by default) and applied by the
    /// host, which owns the scroll viewer.</summary>
    public event EventHandler<(double Dx, double Dy)>? ScrollRequested;

    static LevelView()
    {
        AffectsRender<LevelView>(ZoomProperty);
        AffectsMeasure<LevelView>(ZoomProperty);
    }

    /// <summary>Centred in whatever hosts it: on an axis where the level is SMALLER than the
    /// viewport it floats in the middle instead of hugging the top-left — a horizontal level
    /// centres vertically, a vertical one horizontally, once the zoom is far enough out for it
    /// to fit. On an axis that overflows this is a no-op: Arrange clamps the size to what is
    /// available, so the scrolling axis still starts at its origin.</summary>
    public LevelView()
    {
        Focusable = true;
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        stroke = new(c => CellPainted?.Invoke(this, c));
        // The exit badges hold to the part of a screen in view, so a scroll moves them.
        EffectiveViewportChanged += (_, _) => { if (ShowExits) InvalidateVisual(); };
    }

    /// <summary>
    /// The whole level at the current zoom. Without this the control reports no desired size,
    /// the hosting ScrollViewer arranges it at exactly the viewport, extent == viewport, and
    /// the level simply cannot be scrolled — everything past the first screenful is
    /// unreachable, which is what the Avalonia port shipped with.
    /// </summary>
    protected override Size MeasureOverride(Size availableSize)
        => Source is { HasImages: true } s ? new Size(s.PxW * Zoom, s.PxH * Zoom) : default;

    /// <summary>Screen point → 16x16 cell, or null when outside the composed level.</summary>
    public (int X, int Y)? CellAt(Point p)
        => Source is { HasImages: true } src && Lasso.CellAt(p + Origin, Zoom, src.PxW, src.PxH) is { } px
           ? (px.X / 16, px.Y / 16) : null;

    // ---- drag state, mirroring the ImGui tool's dragStart/dragEnd/moveDrag/resizeDrag ----
    private (int X, int Y)? bandStart, bandEnd, moveStart;
    /// <summary>The press itself made the selection (nothing was selected, an object was under
    /// the pointer), so a stationary release must not cycle the stack past it.</summary>
    private bool pickedOnPress;
    private bool grabbing, sampling;
    /// <summary>A move drag has already applied at least one step, so the rest coalesce into
    /// the same undo entry and a release is a drag, not a stationary click.</summary>
    private bool moved, dragPending;

    /// <summary>Apply the drag's latest position — a move or an edge resize: the cursor's whole
    /// travel from the press, measured by the editor from where the object started (a step the
    /// edge clamps is not lost). One render per call, however many pointer moves queued up
    /// behind it.</summary>
    private void FlushDrag()
    {
        dragPending = false;
        if (bandEnd is not { } c || Edit is null) return;
        bool did = resizeDrag is { } rd
            ? Edit.ResizeSelection(Grips.Mask(rd.Edge), c.X - rd.Cx, c.Y - rd.Cy, moved)
            : moveStart is { } m && Edit.MoveSelected(c.X - m.X, c.Y - m.Y, moved);
        if (!did) return;
        moved = true;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }
    private double orderWheel;                   // fractional Ctrl+wheel not yet spent
    private readonly Stroke stroke;
    private ((int DX, int DY) Edge, int Cx, int Cy)? resizeDrag;
    // The lasso works in LEVEL PIXELS, not cells — it follows the cursor exactly instead of
    // snapping to the 16px grid. (Sprites are also SELECTED by pixel: a sprite is picked by
    // what it draws, and its drawn area rarely lines up with its spawn cell.)
    private (int X, int Y)? pixelStart, pixelEnd;

    private (int X, int Y) LevelPixel(Point p)
        => ((int)((p.X + Origin.X) / Zoom), (int)((p.Y + Origin.Y) / Zoom));

    /// <summary>The ImGui tool's 6px grip tolerance.</summary>
    private const double GripPx = 6;

    /// <summary>The grip under a screen point on the selection's box — one object, or a block
    /// of Direct Map16 tiles resized as one — on the axes it can resize along; (0, 0) when
    /// there is none.</summary>
    private (int DX, int DY) HandleEdgeAt(Point m)
    {
        if (Edit is not { Selection.Count: > 0 } ed || ed.SelectionBounds() is not { } b) return (0, 0);
        var (wOk, hOk) = ed.CanResizeSelection();
        return Grips.EdgeAt(m, CellRect(b.X, b.Y, b.W, b.H, Zoom), GripPx, wOk, hOk);
    }

    /// <summary>The sprite lasso rectangle, in level pixels.</summary>
    public (int X, int Y, int W, int H)? PixelBand =>
        pixelStart is { } a && pixelEnd is { } b
            ? (Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y))
            : null;

    public (int X, int Y, int W, int H)? Band =>
        bandStart is { } a && bandEnd is { } b ? Lasso.Span(a, b) : null;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();

        // The camera takes a left press before ANYTHING else, the cell lookup and CellPressed
        // included: it is drawn over every mode, and a press that reached the level first would
        // report the cell under the probe to whatever mode is running — dragging the camera
        // across a level would keep disturbing its selection. Without Alt only its frame grabs,
        // so a bare press on the level under the probe still edits it normally.
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            && CameraGrab(e.GetPosition(this), e.KeyModifiers))
        {
            var at = LevelPixel(e.GetPosition(this));
            cameraGrab = (at.X - CameraAt.X, at.Y - CameraAt.Y);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (CellAt(e.GetPosition(this)) is not { } cell) return;
        var props = e.GetCurrentPoint(this).Properties;
        LastClickedCell = cell;
        CellPressed?.Invoke(this, cell);

        // The overlays are drawn over the layer, so a press on one of THEIR controls is theirs;
        // anywhere else falls through to the edit underneath.
        if (props.IsLeftButtonPressed && (PressExit(e) || PressEntrance(e))) return;

        // Alt+left is the eyedropper, in every mode. A modifier rather than an armed tool: a
        // mode you can forget you are in costs more than a key you have to hold.
        if (props.IsLeftButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            sampling = true;
            e.Pointer.Capture(this);
            SampleRequested?.Invoke(this, LevelPixel(e.GetPosition(this)));
            e.Handled = true;
            return;
        }

        if (Mode == EditMode.Sprites && Sprites is { } sp) { PressSprite(e, cell, props, sp); return; }
        PressObject(e, cell, props);
    }

    /// <summary>Sprite mode: right places or duplicates, left selects, toggles or starts a drag.</summary>
    private void PressSprite(PointerPressedEventArgs e, (int X, int Y) cell, PointerPointProperties props, SpriteEdit sp)
    {
        var lp = LevelPixel(e.GetPosition(this));
        if (props.IsRightButtonPressed)
        {
            // Same rule as objects: right-click places, Ctrl+right duplicates.
            bool did = Hotkeys.Command(e.KeyModifiers) && sp.Selection.Count > 0
                     ? sp.DuplicateSelected(cell.X, cell.Y)
                     : CatalogSprite >= 0 && (CatalogSpriteData.Extra >= 2
                         ? sp.Place(CatalogSprite, cell.X, cell.Y, CatalogSpriteData.Extra, CatalogSpriteData.Bytes)
                         : sp.Place(CatalogSprite, cell.X, cell.Y));
            if (did) SpritesChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (props.IsLeftButtonPressed)
        {
            int hit = sp.SpriteAt(lp.X, lp.Y);
            if (Hotkeys.Command(e.KeyModifiers))
            {
                // Ctrl+left toggles one sprite in or out, so a selection can be picked
                // rather than lassoed. No band and no drag: Ctrl is the toggle here, not
                // the grab it is over objects.
                if (hit >= 0 && !sp.Selection.Remove(hit)) sp.Selection.Add(hit);
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
            // Pressing on what a selected sprite DRAWS drags it, like a selected object.
            // The test is by pixel because that is how sprites are selected and drawn.
            else if (sp.SelectionCovers(lp.X, lp.Y)) { moveStart = cell; bandEnd = cell; e.Pointer.Capture(this); }
            else
            {
                // A press picks the sprite under that pixel and nothing when there is
                // nothing there, so clicking empty space clears the selection. The band
                // overwrites this the moment you actually drag.
                sp.Selection.Clear();
                if (hit >= 0) sp.Selection.Add(hit);
                SelectionChanged?.Invoke(this, EventArgs.Empty);
                pixelStart = pixelEnd = lp;
                bandEnd = cell;
                e.Pointer.Capture(this);
            }
        }
        InvalidateVisual();
    }

    /// <summary>Layer editing: right stamps, duplicates or places; left selects, moves, resizes or grabs.</summary>
    private void PressObject(PointerPressedEventArgs e, (int X, int Y) cell, PointerPointProperties props)
    {
        if (props.IsRightButtonPressed)
        {
            // What is selected IN THE LEVEL outranks what is armed in the drawer: with a
            // selection, right-click puts a copy of it here, and the drawer's tile or block only
            // places again once the selection is dropped. One right button, one meaning at a
            // time, decided by what the user most recently took hold of.
            if (Edit is { Selection.Count: > 0 })
                DuplicateRequested?.Invoke(this, cell);
            else if (CatalogObject >= 0) PlaceRequested?.Invoke(this, cell);
            else
            {
                stroke.Begin(cell);
                e.Pointer.Capture(this);
            }
        }
        else if (props.IsLeftButtonPressed)
        {
            grabbing = Hotkeys.Command(e.KeyModifiers);
            var edge = grabbing ? (0, 0) : HandleEdgeAt(e.GetPosition(this));
            if (edge != (0, 0)) resizeDrag = (edge, cell.X, cell.Y);
            // Grabbing always bands, even over a selected object — Ctrl+drag is "take these
            // tiles", not "move this". With nothing selected, pressing on an object takes hold
            // of it: the press selects it and the drag moves it, so a lasso only starts from
            // empty ground or from an object that is not the one under the pointer.
            else if (!grabbing && Edit?.ObjectAt(cell.X, cell.Y) is int hit
                     && (Edit.Selection.Contains(hit) || Edit.Selection.Count == 0))
            {
                if (Edit.Selection.Count == 0)
                {
                    Edit.CycleSelectionAt(cell.X, cell.Y);      // empty selection: picks the top
                    pickedOnPress = true;
                    SelectionChanged?.Invoke(this, EventArgs.Empty);
                }
                moveStart = cell;
            }
            else
            {
                bandStart = cell;
                var lp = LevelPixel(e.GetPosition(this));
                pixelStart = pixelEnd = lp;
            }
            bandEnd = cell;
            e.Pointer.Capture(this);
        }
        InvalidateVisual();
    }

    /// <summary>The hover ends with the pointer: a highlight left painted where the cursor no longer
    /// is claims to be tracking something, and the gutter readout would go stale with it.</summary>
    protected override void OnPointerExited(PointerEventArgs e)
    { base.OnPointerExited(e); HoverCell = null; hoverEntrance = null; InvalidateVisual(); }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (cameraGrab is { } grab)
        {
            Cursor = HandCursors.ClosedHand;          // held, for as long as it is held
            var at = LevelPixel(e.GetPosition(this));
            // Snapped to 8, Lunar Magic's grid: the camera lands on 8x8 boundaries in the game
            // too, and a probe that can sit a pixel off reads as a probe you cannot trust.
            CameraAt = ((at.X - grab.X) & ~7, (at.Y - grab.Y) & ~7);
            InvalidateVisual();
            return;
        }
        // Whatever would grab the camera says so, the way the exit badges say they are links —
        // which is also how holding Alt or Cmd over it announces that the modifier means drag
        // here, not sample or select. An OPEN hand: it closes on the press. Decided first and
        // held through the rest of this handler, which is where each mode sets its own.
        cameraCursor = ShowCamera && CameraGrab(e.GetPosition(this), e.KeyModifiers);
        Cursor = cameraCursor ? HandCursors.OpenHand : Cursor.Default;
        if (dragEntrance is not null) { DragEntrance(e); return; }
        // The overlays' controls claim the cursor over them. Not mid-drag: an object dragged
        // across a marker is still the object being dragged.
        overlayCursor = false;
        if (!cameraCursor && e.Pointer.Captured != this)
            overlayCursor = HoverEntrances(e.GetPosition(this)) || HoverExits(e.GetPosition(this));

        var cell = CellAt(e.GetPosition(this));
        if (cell != HoverCell) { HoverCell = cell; InvalidateVisual(); }
        // Mid-drag the pointer may leave the level image (the pointer is captured, so the events
        // keep coming): the drag continues at the nearest cell inside it rather than freezing at
        // the edge, so an object dragged past the top lands on the top row.
        if (cell is null && (moveStart is not null || bandStart is not null || resizeDrag is not null)
            && Source is { HasImages: true } src
            && Lasso.Clamped(e.GetPosition(this) + Origin, Zoom, src.PxW, src.PxH) is { } px)
            cell = (px.X / 16, px.Y / 16);

        // Dragging the eyedropper reads continuously, so you can sweep it across the artwork and
        // watch the readout rather than clicking once per guess.
        if (sampling) { SampleRequested?.Invoke(this, LevelPixel(e.GetPosition(this))); return; }
        if (cell is not { } c) return;

        if (stroke.Active) { stroke.MoveTo(c); return; }

        if (Mode == EditMode.Sprites && Sprites is { } sp) { MoveSprite(e, c, sp); return; }
        MoveObject(e, c);
    }

    /// <summary>Sprite mode: the live pixel band, the live move, or the hand over a selected sprite.</summary>
    private void MoveSprite(PointerEventArgs e, (int X, int Y) c, SpriteEdit sp)
    {
        if (pixelStart is not null)
        {
            pixelEnd = LevelPixel(e.GetPosition(this));
            // Live selection, in pixels: what the band touches is selected as you drag.
            var (rx, ry, rw, rh) = PixelBand!.Value;
            sp.SelectInPixelRect(rx, ry, rw, rh);
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            InvalidateVisual();
        }
        else if (moveStart is not null)
        {
            // Live: the sprites go where the cursor goes, one step per cell crossed, all
            // coalesced into a single undo entry.
            var prev = bandEnd ?? moveStart!.Value;
            if (c != prev && sp.MoveSelected(c.X - prev.X, c.Y - prev.Y, moved))
            {
                moved = true;
                SpritesMoved?.Invoke(this, (c.X - prev.X, c.Y - prev.Y));
            }
            bandEnd = c;
            InvalidateVisual();
        }
        else
        {
            // Same affordance objects get: the hand says this one is draggable.
            var hp = LevelPixel(e.GetPosition(this));
            ModeCursor = sp.SelectionCovers(hp.X, hp.Y) ? UiCursors.Hand : Cursor.Default;
        }
    }

    /// <summary>Layer editing: the resize/hand cursor when idle, else the live band, move or resize.</summary>
    private void MoveObject(PointerEventArgs e, (int X, int Y) c)
    {
        // Hovering an edge of a lone selection shows the resize cursor, as the ImGui tool does.
        if (resizeDrag is null && bandStart is null && moveStart is null)
            ModeCursor = Grips.CursorFor(HandleEdgeAt(e.GetPosition(this)))
                      ?? (Edit?.ObjectAt(c.X, c.Y) is int ov && Edit.Selection.Contains(ov)
                            ? UiCursors.Hand : Cursor.Default);

        if (resizeDrag is not null || bandStart is not null || moveStart is not null)
        {
            if (moveStart is not null || resizeDrag is not null)
            {
                // Live: the selection goes (or grows) where the cursor goes, all of it one undo
                // entry. Not applied here, though — an edit re-renders the whole level (~10ms),
                // and a fast drag delivers pointer events far faster than that. Applied once per
                // burst instead (FlushDrag), so the objects land under the cursor rather than
                // trailing it through every cell it crossed.
                if (c != bandEnd && !dragPending)
                {
                    dragPending = true;
                    Dispatcher.UIThread.Post(FlushDrag, DispatcherPriority.Background);
                }
            }
            bandEnd = c;
            if (bandStart is not null) pixelEnd = LevelPixel(e.GetPosition(this));
            // Live selection while banding, as the ImGui tool does — you see what you will get
            // before releasing. Ctrl+drag is a grab, so it selects nothing.
            if (bandStart is not null && !grabbing && Band is { } b && bandStart != bandEnd)
            {
                Edit?.SelectInRect(b.X, b.Y, b.W, b.H);
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (dragEntrance is { } drop)
        {
            dragEntrance = null;
            e.Pointer.Capture(null);
            EntranceMoved?.Invoke(this, (drop.E.Kind, drop.E.Index, drop.E.X, drop.E.Y));
            InvalidateVisual();
            return;
        }
        if (cameraGrab is not null)
        {
            cameraGrab = null;
            e.Pointer.Capture(null);
            // Opens again under the pointer that just let go, rather than staying a fist until
            // the next move.
            Cursor = CameraGrab(e.GetPosition(this), e.KeyModifiers) ? HandCursors.OpenHand : Cursor.Default;
            return;
        }
        if (sampling)
        {
            sampling = false;
            e.Pointer.Capture(null);
            return;
        }
        if (stroke.End())
        {
            e.Pointer.Capture(null);
            StrokeEnded?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (Mode == EditMode.Sprites && Sprites is not null)
        {
            // The move already happened, live, on the way here.
            pixelStart = pixelEnd = null;
            moveStart = bandEnd = null;
            moved = false;
            e.Pointer.Capture(null);
            InvalidateVisual();
            return;
        }

        if (resizeDrag is not null)
        {
            FlushDrag();                    // whatever the last burst had not applied yet
            Edit?.EndResize();
        }
        else if (bandStart is { } a && bandEnd is { } b)
        {
            if (a == b) { Edit?.CycleSelectionAt(a.X, a.Y); SelectionChanged?.Invoke(this, EventArgs.Empty); }
            else if (grabbing && Band is { } g) GrabRequested?.Invoke(this, g);
        }
        else if (moveStart is { } m)
        {
            FlushDrag();
            Edit?.EndMove();
            if (!moved && !pickedOnPress)
            {
                // Never dragged anywhere: it was a stationary click, so cycle the stack instead.
                // A press that made the selection has already picked the top; cycling here would
                // step past it to the object beneath on the very first click.
                Edit?.CycleSelectionAt(m.X, m.Y);
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        bandStart = bandEnd = moveStart = null;
        pixelStart = pixelEnd = null;
        resizeDrag = null;
        grabbing = moved = pickedOnPress = false;
        e.Pointer.Capture(null);
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        // Ctrl+wheel steps the selection through its stream: up brings it forward, down sends it
        // back. Ctrl only, not Cmd: Alt/Cmd+wheel is the window's zoom, taken before this runs. A
        // trackpad delivers a notch as many fractional ticks, so they are summed and spent one
        // whole notch at a time.
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            orderWheel += e.Delta.Y;
            for (; Math.Abs(orderWheel) >= 1; orderWheel -= Math.Sign(orderWheel))
            {
                int dir = Math.Sign(orderWheel);
                if (Mode == EditMode.Sprites) { if (Sprites?.ReorderSelected(dir) == true) SpritesChanged?.Invoke(this, EventArgs.Empty); }
                else if (Edit?.ReorderSelected(dir) == true) SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        // Horizontal levels scroll sideways with the wheel (Shift = vertical); vertical levels
        // the other way round. Same rule as the ImGui viewport. Eight tiles a notch: the scroll
        // viewer's own 50px felt sluggish on a 5,000px level.
        double step = e.Delta.Y * 128 * Zoom;
        bool sideways = Vertical == e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        ScrollRequested?.Invoke(this, sideways ? (-step, 0) : (0, -step));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is not (Key.Delete or Key.Back)) return;   // Backspace deletes too: Mac keyboards have no Delete key
        if (Mode == EditMode.Sprites && Sprites is { Selection.Count: > 0 } sp)
        {
            if (sp.DeleteSelected()) SpritesChanged?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
        else if (Edit is { Selection.Count: > 0 })
        {
            DeleteRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
    }
}
