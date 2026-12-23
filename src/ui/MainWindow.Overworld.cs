using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PipeDream.Ui;

// MainWindow — Overworld mode: the world map on one canvas, as Lunar Magic draws it, with the
// drawer's tabs choosing what a click edits there. This file wires the mode, refreshes the
// canvas and drawer for the tab, and dispatches each gesture to the layer the tab edits:
//   MainWindow.Overworld.Layer2.cs   the Tiles tab — the land, 8x8 words, brush and float
//   MainWindow.Overworld.Layer1.cs   the Paths & Levels tab — level tiles and paths, 16x16
//   MainWindow.Overworld.Badges.cs   Lunar Magic's View menu drawn over the map
//   MainWindow.Overworld.Sprites.cs  the Sprites tab — Lunar Magic's custom overworld sprites
// The map itself and the tables behind it come from EditorSession.Overworld.cs; the mode
// switch that shows this pane is OnMode in MainWindow.axaml.cs.
public partial class MainWindow
{
    private ToggleButton modeOverworld = null!;

    private DockPanel owPane = null!, owToolPanel = null!;

    private TilemapView owView = null!, owSheet = null!;

    private TextBlock owNote = null!;

    private TabStrip owTabs = null!;

    private StackPanel owBrushBar = null!;

    private ComboBox owPalRow = null!;

    private Border owPaletteFooter = null!;

    private PaletteGridView owColors = null!;

    private ToggleButton owShowLayer1 = null!;
    private Button owFlipX = null!, owFlipY = null!;

    private ToggleButton owShowPaths = null!, owShowLevelNumbers = null!, owShowEventNumbers = null!, owShowWarps = null!, owShowAreas = null!;

    private StackPanel owViewBar = null!;

    /// <summary>The map is on screen for its colours — the Palette drawer's Overworld tab — so the
    /// brushes, the View toggles, the pictures and the badges stay out of the way, and nothing paints.</summary>
    private bool OwColorsOnly => modePalette.IsChecked == true;

    /// <summary>What a click on the map edits — the drawer's tabs, in order. Tiles is layer 2,
    /// the land, in 8x8s; Paths &amp; Levels is layer 1 in 16x16s — Lunar Magic's Layer 1 16x16
    /// Editor, where level tiles and the invisible path tiles are one layer and move alike; the
    /// other two are layer 1's tables, and Sprites is Lunar Magic's custom sprite list.</summary>
    private enum OwMode { Tiles, Layer1, Events, Transitions, Sprites }

    private OwMode OwModeNow => (OwMode)Math.Max(0, owTabs.SelectedIndex);

    /// <summary>The tilemap the current tab edits — what undo rewinds while the map is on screen.</summary>
    private Services.TilemapEdit? OwEditNow => OwModeNow == OwMode.Layer1 ? session.OwLayer1 : OwModeNow == OwMode.Tiles ? session.OwMap : null;

    /// <summary>Overworld mode: the map canvas, its drawer sheet and the five tabs.</summary>
    private void WireOverworld()
    {
        modeOverworld = this.GetControl<ToggleButton>("ModeOverworld");
        owPane = this.GetControl<DockPanel>("OverworldPane");
        owToolPanel = this.GetControl<DockPanel>("OwToolPanel");
        owNote = this.GetControl<TextBlock>("OwNote");
        owTabs = this.GetControl<TabStrip>("OwTabs");
        owTabs.SelectionChanged += (_, _) => { CancelOwLink(); if (modeOverworld.IsChecked == true) RefreshOverworld(); };
        WireOwBar();
        WireOwSheet();
        WireOwEvents();
        WireOwTransitionPanel();
        WireOwView();
        WireOwSprites();
    }

    /// <summary>The bar over the map: the flips for the selected land, and Lunar Magic's View toggles.</summary>
    private void WireOwBar()
    {
        owBrushBar = this.GetControl<StackPanel>("OwBrushBar");
        owFlipX = this.GetControl<Button>("OwFlipX");
        owFlipY = this.GetControl<Button>("OwFlipY");
        owFlipX.Click += (_, _) => OwFlipSelection(mirror: true);
        owFlipY.Click += (_, _) => OwFlipSelection(mirror: false);

        owViewBar = this.GetControl<StackPanel>("OwViewBar");
        owShowLayer1 = this.GetControl<ToggleButton>("OwShowLayer1");
        owShowPaths = this.GetControl<ToggleButton>("OwShowPaths");
        owShowLevelNumbers = this.GetControl<ToggleButton>("OwShowLevelNumbers");
        owShowEventNumbers = this.GetControl<ToggleButton>("OwShowEventNumbers");
        owShowWarps = this.GetControl<ToggleButton>("OwShowWarps");
        owShowAreas = this.GetControl<ToggleButton>("OwShowAreas");
        // Layer 1 and the paths are pixels in the overlay, so those two recompose the map; the
        // number toggles are chrome, redrawn and never recomposed.
        owShowLayer1.IsCheckedChanged += (_, _) => { if (modeOverworld.IsChecked == true) RefreshOverworld(); };
        owShowPaths.IsCheckedChanged += (_, _) => { if (modeOverworld.IsChecked == true) RefreshOverworld(); };
        foreach (var toggle in new[] { owShowLevelNumbers, owShowEventNumbers, owShowWarps, owShowAreas })
            toggle.IsCheckedChanged += (_, _) => owView.InvalidateVisual();
    }

    /// <summary>The drawer's sheet: a click arms one tile, a lasso a block, for whichever layer
    /// the tab edits.</summary>
    private void WireOwSheet()
    {
        // Under the sheet: the brush's palette row with every colour in it — the row the armed
        // layer 2 tile is stamped with. Tiles already on the map keep theirs.
        owPaletteFooter = this.GetControl<Border>("OwPaletteFooter");
        owPalRow = this.GetControl<ComboBox>("OwPalRow");
        owColors = this.GetControl<PaletteGridView>("OwColors");
        owColors.Rows = 1;
        owColors.Cell = 20;
        owColors.Selectable = false;        // it shows the row; the drawer's tile is what gets stamped
        owColors.ShowHoverIndex = false;
        for (int i = 0; i < 8; i++) owPalRow.Items.Add($"{i}");
        owPalRow.SelectedIndex = 4;
        owPalRow.SelectionChanged += (_, _) => { if (modeOverworld.IsChecked == true) { RefreshOwColors(); owSheet.Invalidate(); } };

        owSheet = this.GetControl<TilemapView>("OwSheet");
        owSheet.Backdrop = 0xFF303030u;     // the sheets' grey for transparent (colour 0), as the Map16 and GFX drawers show it
        owSheet.PickOnLeft = true;
        owSheet.FitWidth = true;            // the sheet is the drawer's width, like every drawer sheet
        owSheet.LassoPicks = true;          // a dragged rectangle is a block brush, as in the level's Tiles drawer
        owSheet.Picked += (_, c) =>
        {
            if (OwModeNow == OwMode.Layer1) { owL1Tile = c.Row * 16 + c.Col; owL1Block = null; owSheet.Selected = owL1Tile; }
            else { owBrushTile = c.Row * 16 + c.Col; owBrushBlock = null; owSheet.Selected = owBrushTile; }
            owView.ClearSelection();
            RefreshOwNote();
        };
        owSheet.BlockPicked += (_, r) =>
        {
            if (OwModeNow == OwMode.Layer1) owL1Block = r;
            else owBrushBlock = r;
            owSheet.Selected = null;        // the block on the sheet is the pick now
            owView.ClearSelection();
            RefreshOwNote();
        };
    }

    /// <summary>The map canvas: every gesture goes to the dispatchers below, which send it to
    /// the layer the tab edits. Wired once, like the background's — RefreshOverworld runs per tab
    /// switch and re-subscribing there would stack a handler per refresh.</summary>
    private void WireOwView()
    {
        owView = this.GetControl<TilemapView>("OwView");
        // The canvas is not a rectangle: the areas leave gaps between them, and a cell no table
        // reaches draws nothing. Clear rather than black, so the desk's checkerboard shows there.
        owView.Backdrop = 0;
        owView.ReanchorOnClick = false;     // a click on a carried block leaves it selected, and floating
        owView.Decorate = DrawOwOverlays;
        owView.HolePixels = OwHolePixels;
        owView.Painted += (_, c) => OwPaint(c.Col, c.Row);
        // The map only picks while a link is armed (MainWindow.Overworld.Transitions.cs), so this
        // is that answer and nothing else.
        owView.Picked += (_, c) =>
        {
            if (OwModeNow == OwMode.Events) OwEventClicked(c);
            else if (OwModeNow == OwMode.Sprites) OwSpritePressed(c);
            else if (owLinkFrom is not null) OwLinkPicked(c);
            else if (OwModeNow == OwMode.Transitions) OwTransitionClicked(c);
        };
        owView.StrokeEnded += (_, _) => OwStrokeEnded();
        owView.SelectionDragged += (_, d) => OwSelectionDragged(d);
        // A selection that leaves the float's rectangle drops the float. Mid-drag the lasso
        // passes through every rectangle in between, so the check waits for the pointer to let go.
        owView.SelectionChanged += (_, _) => { if (!owView.Dragging) DropOwFloatIfLeft(); else OwLayer1DragMoved(); };
        owView.PointerReleased += (_, _) => Dispatcher.UIThread.Post(() => { DropOwFloatIfLeft(); OwLayer1DragMoved(); });
        this.GetControl<ScrollViewer>("OwScroll").PointerPressed += (_, e) =>
        {
            // Clicking the desk beside the map drops the selection, and the float with it.
            if (e.Source is Control src && !ReferenceEquals(src, owView) && src.FindAncestorOfType<ScrollBar>() is null
                && !owView.IsVisualAncestorOf(src)) owView.ClearSelection();
        };
        // The gutter answers "which tile is this", so it follows the cursor.
        owView.PointerMoved += (_, _) => { UpdateReadout(); PlaceOwEditButton(); };
        owView.PointerExited += (_, _) => UpdateReadout();
        // The Edit button sits OVER the map, so reaching for it takes the pointer off the canvas.
        // Hiding it on the canvas's own exit would pull it out from under the hand going to press
        // it — and the flicker that follows swallows the hover entirely. It goes when the pointer
        // leaves the whole map area, which the button is part of.
        this.GetControl<Grid>("OwMapArea").PointerExited += (_, _) => LingerOwEditButton();
        // On the button itself it stays put, however long the pointer rests there.
        var owEdit = this.GetControl<Button>("OwEditBtn");
        owEdit.PointerEntered += (_, _) => KeepOwEditButton();
        owEdit.PointerExited += (_, _) => LingerOwEditButton();
        this.GetControl<ScrollViewer>("OwScroll").ScrollChanged += (_, _) => PlaceOwEditButton();
    }

    /// <summary>Redraw the map and the drawer for the current tab.</summary>
    private void RefreshOverworld()
    {
        if (!session.HasRom)
        {
            owNote.Text = "open a project to see its overworld";
            owView.Reshape(0, 0, 16);
            owSheet.Reshape(0, 0, 16);
            return;
        }
        bool tiles = OwModeNow == OwMode.Tiles, layer1Tab = OwModeNow == OwMode.Layer1 && !OwColorsOnly, colours = OwColorsOnly;
        ShowOwBars(tiles, colours);
        RefreshOwCanvas(tiles, layer1Tab, colours);
        RefreshOwDrawer(tiles, layer1Tab);
        ShowOwEventList(OwModeNow == OwMode.Events);
        RefreshOwEventPanel();                      // shows on the Events tab with an event picked, else not
        RefreshOwTransitionPanel();                 // and this one on the Transitions tab with a tile picked
        RefreshOwSpritePanel();                     // and the sprites' on the Sprites tab
        RefreshOwNote();
    }

    /// <summary>The bars and toggles the current tab has a use for.</summary>
    private void ShowOwBars(bool tiles, bool colours)
    {
        owBrushBar.IsVisible = tiles && !colours;
        owPaletteFooter.IsVisible = tiles && !colours;
        owShowLayer1.IsVisible = tiles;         // the other tabs always show layer 1: it is what they edit
        owViewBar.IsVisible = !colours;
        owShowEventNumbers.IsVisible = OwModeNow == OwMode.Events;      // event numbers belong to the Events tab
        owNewEvent.IsVisible = OwModeNow == OwMode.Events;
    }

    /// <summary>The map: what is drawn over the land, and what a click or a drag on it means, on the current tab.</summary>
    private void RefreshOwCanvas(bool tiles, bool layer1Tab, bool colours)
    {
        // One canvas for every tab: the land in 8x8 cells, laid out as Lunar Magic lays it out
        // (EditorSession.OwMapCell: the lower map rotated two cells right and one down, wrapping),
        // with layer 1 and the path pictures riding in an overlay a
        // lasso never carries — the level tiles stay put while the land under them moves, as in
        // LM's Layer 2 mode. The tabs differ in what a click does and what the drawer holds.
        bool layer1 = colours || !tiles || owShowLayer1.IsChecked == true, paths = !colours && owShowPaths.IsChecked == true;
        owView.CellAt = (c, r) => r * EditorSession.Ow8Cols + c;
        owView.CellPixels = OwCellPixels;
        bool warps = OwModeNow == OwMode.Transitions && !colours, events = OwModeNow == OwMode.Events && !colours;
        bool sprites = OwModeNow == OwMode.Sprites && !colours;
        owView.OverlayPixels = layer1Tab ? (c, r) => OwLayer1Overlay(c, r, paths)
                             : warps ? (c, r) => OwTransitionOverlay(c, r, layer1, paths)
                             : layer1 || paths ? (c, r) => session.Ow8Overlay(c, r, layer1, paths) : null;
        // Nothing on the Transitions tab edits a tile, so the map picks rather than paints: no
        // 8x8 reticle following the pointer, no lasso, and a click means "this one" — which is
        // what the Link pick asks for anyway.
        // The Events tab picks too: a click on a piece selects its event, and the map wears
        // neither the 8x8 reticle nor a lasso, which would promise an edit the tab does not make.
        // The Sprites tab picks as well: a press is a sprite to take hold of or a place for one.
        owView.PickOnLeft = warps || events || sprites;
        // The Paths & Levels tab edits layer 1, the overlay: every gesture snaps to its 16x16
        // tiles (a cell right and down on the lower map), and the drag preview is the overlay's.
        owView.Snap = layer1Tab ? EditorSession.OwLayer1Block : null;
        owView.EditsOverlay = layer1Tab;
        // Whole tiles move; they do not stretch. A grip on a one-tile lasso covered most of it,
        // so a drag from near its edge grew the lasso instead of moving the tile.
        owView.Resizable = !layer1Tab;
        // Only the Tiles tab has the event pieces and the layer 1 definitions beside the maps, as
        // in Lunar Magic; the other tabs edit the maps and show just them. The cell INDEX is the
        // full width either way, so a cell means the same thing on every tab.
        owView.Reshape(tiles ? EditorSession.Ow8Cols : EditorSession.Ow8MapCols,
                       tiles ? session.Ow8VisibleRows : EditorSession.Ow8MapRows, 8);
    }

    /// <summary>The drawer's sheet: 8x8 tiles, layer 1's Map16 tiles, or nothing where the tab has a list.</summary>
    private void RefreshOwDrawer(bool tiles, bool layer1Tab)
    {
        if (tiles)
        {
            // The drawer is the 256 8x8 tiles the two FG files give layer 2, in the brush's palette row.
            owSheet.CellAt = (c, r) => r * 16 + c;
            owSheet.CellPixels = t => session.OwSheetPixels(t, Math.Max(0, owPalRow.SelectedIndex));
            owSheet.Selected = owBrushBlock is null ? owBrushTile : null;
            owSheet.ShowBlock(owBrushBlock);
            RefreshOwColors();
            owSheet.Reshape(16, EditorSession.OwSheetTiles / 16, 8);
        }
        else if (OwModeNow == OwMode.Events)
        {
            // The drawer is the list of events; their pieces are picked in EventPieceWindow.
            DropOwFloat();
            owView.ClearSelection();
        }
        else
        {
            // The drawer is layer 1's Map16 tiles, with the path pictures over them while Paths
            // is on. The Paths & Levels tab stamps them; ponytail: Transitions is read-only until
            // its editor lands.
            DropOwFloat();
            owSheet.CellAt = (c, r) => r * 16 + c;
            owSheet.CellPixels = t => session.Overworld is { } ow && t < ow.Map16Count ? OwSheetTile(ow, t) : null;
            if (layer1Tab) { owSheet.Selected = owL1Block is null ? owL1Tile : null; owSheet.ShowBlock(owL1Block); }
            else { owView.ClearSelection(); owSheet.Selected = null; owSheet.ClearSelection(); }
            owSheet.Reshape(16, ((session.Overworld?.Map16Count ?? 0) + 15) / 16, 16);
        }
    }

    /// <summary>The footer's swatches: the brush's palette row in the main map's colours, colour 0
    /// as the sheet's grey.</summary>
    private void RefreshOwColors()
    {
        int row = Math.Max(0, owPalRow.SelectedIndex);
        var colors = new uint[16];
        if (session.Overworld is { } ow)
            for (int i = 0; i < 16; i++) colors[i] = i == 0 ? 0xFF303030u : ow.PaletteOf(0).Rgba[row * 16 + i];
        owColors.Cols = 16;
        owColors.Colors = colors;
        owColors.InvalidateVisual();
    }

    private void RefreshOwNote()
        => owNote.Text = "main map above, the six submaps below — " + (OwColorsOnly ? "each submap in its own colours; the drawer shows one palette at a time" : OwModeNow switch
        {
            OwMode.Tiles => "layer 2, the land: right-click paints "
                            + (owBrushBlock is { } b ? $"a {b.W}x{b.H} block" : $"tile 0x{owBrushTile:X2}")
                            + (session.OwEdited ? " — edited" : ""),
            OwMode.Layer1 => "layer 1, the level tiles and paths in 16x16s: right-click places "
                             + (owL1Block is { } b ? $"a {b.W}x{b.H} block" : $"tile 0x{owL1Tile:X2}")
                             + ", a dragged lasso moves" + (session.OwLayer1Edited ? " — edited" : ""),
            OwMode.Events => owEventPlacing && owEventPiece is { } e
                                 ? $"event {owEvent:X2}: click where the {e.Size}x{e.Size} piece at 0x{e.Src:X3} should land — Esc calls it off"
                             : owEvent is { } ev ? $"event {ev:X2}: its steps are in the drawer on the right, its pieces ringed — click bare land to let go"
                             : "pick an event in the drawer, or click one of its pieces on the map",
            OwMode.Sprites => $"custom sprites: right-click places sprite {owSpriteArmed:X2}, drag one to move it, Delete removes the picked one",
            _ => owLinkFrom is not null
                 ? "pick the tile this one leads to — Esc, or a click anywhere else, calls it off"
                 : "pipes, star roads and the red exit tiles: hover one to link it, "
                   + "or to unlink the transition it has",
        });

    // ---- gestures, sent to the layer the tab edits ----

    /// <summary>Right-click or right-drag paints the drawer's armed tile or block. A lasso up on
    /// the map is not a brush here: as in the GFX editor, reaching for the paint tool lands any
    /// float and drops the selection, and what lands under the pointer is what the drawer holds.
    /// The Tiles tab paints layer 2 words, the Paths &amp; Levels tab layer 1 tiles; the others
    /// do not paint.</summary>
    private void OwPaint(int col, int row)
    {
        if (OwColorsOnly) return;
        owView.ClearSelection();
        bool changed = OwModeNow switch
        {
            OwMode.Layer1 when session.OwLayer1 is { } l1 => OwStampLayer1(l1, col, row),
            OwMode.Tiles when session.OwMap is { } map => OwPaintLayer2(map, col, row),
            _ => false,
        };
        if (changed) OwInvalidateBrush(col, row);
    }

    /// <summary>
    /// Redraw only what the brush just changed: a full recompose per painted cell made every frame
    /// of a stroke cost a whole map. Land shows as it is painted, so its cells redraw now. Layer 1
    /// only reaches the arrays the canvas draws from when the stroke commits, so its tiles are
    /// remembered for <see cref="OwStrokeEnded"/>. A Map16 definition shows wherever layer 1 uses
    /// it, so painting one still redraws everything, now and on release.
    /// </summary>
    private void OwInvalidateBrush(int col, int row)
    {
        if (OwModeNow == OwMode.Layer1)
        {
            if (!EditorSession.OwLayer1Cell(col, row, out int x0, out int y0)) return;
            for (int j = 0; j < (owL1Block?.H ?? 1); j++)
                for (int i = 0; i < (owL1Block?.W ?? 1); i++) owStrokeL1.Add((x0 + i, y0 + j));
            return;
        }
        int bw = owBrushBlock?.W ?? 1, bh = owBrushBlock?.H ?? 1;
        for (int j = 0; j < bh; j++)
            for (int i = 0; i < bw; i++)
                if (session.OwAreaAt(col + i, row + j, out _) is EditorSession.OwArea.Layer1Defs) owStrokeAll = true;
        if (owStrokeAll) owView.Invalidate();
        else owView.InvalidateRegion((col, row, bw, bh));
    }

    // What the open stroke has to redraw once it commits (OwInvalidateBrush).
    private readonly HashSet<(int X, int Y)> owStrokeL1 = [];
    private bool owStrokeAll;

    /// <summary>A lasso dragged or grown, in canvas cells: the Tiles tab lifts a float or repeats
    /// the land; the Paths &amp; Levels tab moves or repeats layer 1 tiles, as one stroke.</summary>
    private void OwSelectionDragged(TilemapView.SelectionDrag d)
    {
        if (OwColorsOnly) return;
        switch (OwModeNow)
        {
            case OwMode.Layer1 when session.OwLayer1 is { } l1: owL1Drag = null; OwLayer1Dragged(l1, d); break;
            case OwMode.Tiles when session.OwMap is { } map: OwLayer2Dragged(map, d); break;
        }
    }

    /// <summary>Delete or Backspace over a lasso empties what is under it on the layer the tab
    /// edits. One undo either way; the lasso stays, so the same spot can take the next stamp.</summary>
    private void OwDeleteSelection()
    {
        if (OwModeNow == OwMode.Sprites && !OwColorsOnly) { OwDeleteSprite(); return; }
        if (OwColorsOnly || owView.Selection is not { } sel) return;
        bool changed = OwModeNow switch
        {
            OwMode.Layer1 when session.OwLayer1 is { } l1 => OwDeleteLayer1(l1, sel),
            OwMode.Tiles when session.OwMap is { } map => OwDeleteLayer2(map, sel),
            _ => false,
        };
        owView.Invalidate();
        if (!changed) return;
        RefreshOverworld();
        UpdateTitle();
    }

    /// <summary>A stroke let go: it becomes one undo entry, and what it changed is redrawn.</summary>
    private void OwStrokeEnded()
    {
        bool committed = OwEditNow?.EndStroke() == true;
        // Only what the stroke changed, now that it has landed (OwInvalidateBrush). A
        // RefreshOverworld here recomposed the whole map, and the drawer, on every release.
        if (committed && owStrokeAll) owView.Invalidate();
        else if (committed && owStrokeL1.Count > 0)
            owView.InvalidateWhere((c, r) => EditorSession.OwLayer1Cell(c, r, out int x, out int y) && owStrokeL1.Contains((x, y)));
        owStrokeL1.Clear();
        owStrokeAll = false;
        if (!committed) return;
        RefreshOwNote();
        UpdateTitle();
    }

    /// <summary>The gutter: the cell under the pointer in its map's own coordinates (an s marks the
    /// submap map) — an 8x8 word on the Tiles tab, the layer 1 tile on the others.</summary>
    private string OwReadout()
    {
        if (owView.Hover is not { } h || !EditorSession.OwMapCell(h.Col, h.Row, out int cx, out int cy, out bool sub)) return "";
        string map = sub ? "s" : "";
        if (OwModeNow == OwMode.Tiles)
        {
            if (session.OwMap is not { } m) return "";
            int w = m.At(h.Col, h.Row);
            string flags = ((w & 0x4000) != 0 ? " flipX" : "") + ((w & 0x8000) != 0 ? " flipY" : "");
            return $"({cx,2},{cy,2}{map})  tile 0x{w & 0x3FF:X3}  pal {(w >> 10) & 7}{flags}";
        }
        int tile = session.OwLayer1At(h.Col, h.Row);
        if (tile < 0) return "";
        string what = tile == 0 ? "" : tile < 0x56 ? "  path" : tile <= 0x86 ? "  level tile" : "";
        return $"({cx >> 1,2},{cy >> 1,2}{map})  layer 1 tile 0x{tile:X2}{what}";
    }
}
