using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PipeDream.Ui;

/// <summary>
/// Map16 mode: the tile sheet canvas, the 8x8 CHR picker it stamps from, and the tile
/// properties inspector in the canvas header (acts-like, priority, palette). The canvas is
/// <see cref="Map16CanvasView"/>; definitions are edited through the session's Map16Edit.
/// </summary>
public partial class MainWindow
{
    private Map16CanvasView map16Canvas = null!;
    private ChrPaletteView chr = null!;
    private ToggleButton grain16 = null!, grain8 = null!;

    /// <summary>Which CGRAM row the 8x8 picker draws in and stamps with. ponytail: a constant
    /// while the Map16 drawer has no controls — the row picker, and the flip/priority flags that
    /// sat beside it, came off the drawer header pending a new home. The flags are still
    /// reachable on the canvas itself, where X / Y / P toggle them per quadrant.</summary>
    private const int ChrPalRow = 2;
    /// <summary>Map16 definition editing. Owned by the session, because it is rebuilt whenever
    /// the level's tileset changes and the window has no way to know when that happened.</summary>
    private Map16Edit? map16 => session.Map16;

    private TextBlock m16ActsNote = null!, m16Unallocated = null!;
    private StackPanel m16Fields = null!;
    private TextBox m16Acts = null!;
    private Button m16Custom = null!;
    /// <summary>The tiles the acts-as field currently shows — what a commit writes to.</summary>
    private int[] m16ActsFor = [];
    private Border m16ActsTip = null!;

    private TextBlock m16ActsTipText = null!, m16TileTipText = null!, m16TileTipId = null!, m16BlockTipText = null!;
    private ToggleButton m16Priority = null!;
    private ComboBox m16Palette = null!;
    private Border m16PaletteBar = null!;
    private PaletteGridView m16Colors = null!;

    /// <summary>Guard so filling the fields from the selection does not read back as edits.</summary>
    private bool loadingM16Props;

    /// <summary>Map16 mode: the sheet, the 8x8 picker and the tile fields in the canvas header.</summary>
    private void WireMap16()
    {
        WireMap16Canvas();
        FindTileFields();
        WireTileFields();
    }

    /// <summary>The sheet and the 8x8 picker: painting quadrants, moving and copying tiles.</summary>
    private void WireMap16Canvas()
    {
        map16Canvas = this.GetControl<Map16CanvasView>("Map16Canvas");
        chr = this.GetControl<ChrPaletteView>("Chr");
        grain16 = this.GetControl<ToggleButton>("Grain16");
        grain8 = this.GetControl<ToggleButton>("Grain8");
        chr.BrushChanged += (_, _) =>
        {
            AdoptChrBrush();
            // Picking an 8x8 tile IS the 8x8 grain — the pick means nothing at the other one, so
            // taking one switches rather than arming a brush that right-click will ignore.
            SetGrain(quad8: true);
        };
        map16Canvas.QuadPainted += (_, q) =>
        {
            if (map16 is null) return;
            // Painting an empty page CREATES it; the allocation relocates the def region, so
            // it has to happen before the quadrant offset is taken.
            if (map16.EnsurePage(q.Tile) is { } why) return;
            map16.StampQuad(q.Tile, q.Quad, GfxBrushWord(q.Bx, q.By));
        };
        map16Canvas.StrokeEnded += (_, _) => map16?.EndStroke();
        map16Canvas.QuadFlagToggled += (_, f) =>
        {
            if (map16?.ReadDef(f.Tile) is not { } def) return;
            map16.StampQuad(f.Tile, f.Quad, (ushort)(def[f.Quad].Raw ^ f.Bit));
            map16.EndStroke();
        };
        map16Canvas.TilePicked += (_, tile) =>
        {
            selLabel.Text = $"0x{tile:X4}";
            SetBrush(null, 1, 1);
        };
        // A refused move or copy wrote nothing, so there is no stroke to seal — and sealing is
        // what repaints the sheet, so the success path must not skip it.
        map16Canvas.MoveRequested += (_, m) =>
        {
            if (map16?.MoveTiles(map16Canvas.Bank, m.X, m.Y, m.W, m.H, m.Dx, m.Dy) is not null) return;
            map16?.EndStroke();
        };
        map16Canvas.DuplicateRequested += (_, m) =>
        {
            if (map16?.CopyQuads(map16Canvas.Bank, m.X, m.Y, m.W, m.H, m.Dx, m.Dy) is not null) return;
            map16?.EndStroke();
        };
        // Subscribed once, on the session: a committed definition change invalidates the tile
        // caches behind the level, the picker and the sheet alike.
        session.Map16Committed += (_, _) => OnMap16Committed();
    }

    /// <summary>The tile fields in the canvas header, and the tip that names what is under the pointer.</summary>
    private void FindTileFields()
    {
        m16Fields = this.GetControl<StackPanel>("M16Fields");
        m16Unallocated = this.GetControl<TextBlock>("M16Unallocated");
        m16Acts = this.GetControl<TextBox>("M16Acts");
        m16ActsTip = this.GetControl<Border>("M16ActsTip");
        m16ActsTipText = this.GetControl<TextBlock>("M16ActsTipText");
        m16TileTipText = this.GetControl<TextBlock>("M16TileTipText");
        m16TileTipId = this.GetControl<TextBlock>("M16TileTipId");
        m16BlockTipText = this.GetControl<TextBlock>("M16BlockTipText");
        map16Canvas.PointerMoved += (_, e) => ShowActsTip(e.KeyModifiers);
        map16Canvas.PointerExited += (_, _) => m16ActsTip.IsVisible = false;
        m16ActsNote = this.GetControl<TextBlock>("M16ActsNote");
        m16Custom = this.GetControl<Button>("M16Custom");
        m16Priority = this.GetControl<ToggleButton>("M16Priority");
        m16Palette = this.GetControl<ComboBox>("M16Palette");
        for (int i = 0; i < 8; i++) m16Palette.Items.Add($"{i}");
        m16PaletteBar = this.GetControl<Border>("M16PaletteBar");
        m16Colors = this.GetControl<PaletteGridView>("M16Colors");
        m16Colors.Rows = 1;
        m16Colors.Cell = 20;
        m16Colors.Selectable = false;      // it shows the row, it does not choose within it
    }

    /// <summary>The fields follow the selection, and an edit in one writes to every tile selected.</summary>
    private void WireTileFields()
    {
        map16Canvas.SelectionChanged += (_, _) => RefreshMap16Props();
        map16Canvas.TilePicked += (_, _) => RefreshMap16Props();
        // Clicking the desk beside the sheet drops the selection. The canvas is only as wide as
        // the tile column, so a click that misses it never reaches it at all — the miss has to be
        // caught out here. A scrollbar is not a miss.
        this.GetControl<ScrollViewer>("Map16Scroll").PointerPressed += (_, e) =>
        {
            if (e.Source is not Control src || ReferenceEquals(src, map16Canvas)
                || src.FindAncestorOfType<ScrollBar>() is not null) return;
            map16Canvas.ClearSelection();
            chr.ClearSelection();          // one deselect covers both surfaces, at either grain
            AdoptChrBrush();               // ...including the footprint the cursor was drawing
            RefreshMap16Props();
        };
        // Committed the moment a whole value is typed (three hex digits, the width the field
        // shows), and again on Enter or on leaving the field for anything shorter. Half a hex
        // number is still a number, so a per-keystroke commit would write 001 then 013 on the
        // way to 130; waiting for the third digit writes once.
        m16Acts.TextChanged += (_, _) => { if (m16Acts.Text?.Length == 3) CommitM16Acts(); };
        m16Acts.KeyDown += (_, e) => { if (e.Key == Key.Enter) { ApplyM16Acts(); e.Handled = true; } };
        m16Acts.LostFocus += (_, _) => ApplyM16Acts();
        m16Priority.IsCheckedChanged += (_, _) =>
        {
            if (loadingM16Props) return;
            bool on = m16Priority.IsChecked == true;
            map16?.Transform(map16Canvas.SelectedTiles(),
                             w => (ushort)(on ? w.Raw | 0x2000 : w.Raw & ~0x2000));
        };
        m16Palette.SelectionChanged += (_, _) =>
        {
            if (loadingM16Props || m16Palette.SelectedIndex < 0) return;
            int row = m16Palette.SelectedIndex;
            map16?.Transform(map16Canvas.SelectedTiles(),
                             w => (ushort)((w.Raw & ~0x1C00) | (row << 10)));
            RefreshM16Colors(row);
        };

        var m16Pages = this.GetControl<ToggleButton>("M16Pages");
        m16Pages.IsCheckedChanged += (_, _) =>
        {
            map16Canvas.ShowPages = m16Pages.IsChecked == true;
            map16Canvas.InvalidateVisual();
        };
    }

    /// <summary>Which tile is hovered is already in the header, so the gutter spends its width on
    /// the thing nothing else says: what the tile's acts-as code makes it DO. Codes the table has
    /// nothing sourced for read as the bare number — see <see cref="ActsAs"/>.</summary>
    private string Map16Readout()
    {
        if (map16Canvas.HoverQuad is not { } h || map16 is not { } m16) return "";
        if (m16.ReadDef(h.Tile) is null) return "unallocated";
        // Same two reasons the header greys its acts-as box: say which, rather than going blank
        // and leaving the gutter looking broken.
        // The project's assignment first (what the build will insert), else a block already on
        // the ROM (an LM hack that came with GPS's tables).
        string gps = session.BlockFileOf(h.Tile) is { } f ? $"block {f}  "
                   : m16.CustomBlock(h.Tile) is { } b ? $"GPS ${b.Addr:X6}  " : "";
        if (m16.ActsAsResolved(h.Tile) is not { } a)
            return gps + "acts-like: " + NoActsAs(h.Tile);
        string what = ActsAs.Describe(a);
        return gps + (what.Length > 0 ? $"acts 0x{a:X3}  {what}" : $"acts 0x{a:X3}");
    }

    /// <summary>Why a tile has no acts-like to show: BG tiles never do, LM's pages 40-7F need a
    /// second table, everything else needs LM's table at all.</summary>
    private static string NoActsAs(int tile)
        => tile >= Map16Layout.BgBank * Map16Layout.BankTiles ? "n/a for BG tiles"
         : tile >= 0x4000 ? "no LM table for pages 40-7F" : "no LM acts-like table";

    /// <summary>A custom block in one line: where its code is, its header, and the contacts its
    /// code acts on — the acts-like covers the rest.</summary>
    private static string CustomBlockText(GpsBlock b)
    {
        var handled = string.Join(", ", b.HandledContacts);
        return $"GPS block at ${b.Addr:X6} (db ${b.Header:X2}): "
             + (handled.Length > 0 ? $"code on {handled}" : "no code on any contact");
    }

    // ---- the sheet and the 8x8 picker ----

    private void RefreshMap16Sheet()
    {
        if (!session.HasLevel) return;
        var (px, w, h) = session.SheetPhases();
        map16Canvas.SetSheet(px, w, h, session.Map16TileCount);
        map16Canvas.SetPlaceholder(session.PlaceholderPhases());
        var (hiPx, hiW, hiH) = session.SheetPhases(half: 1);
        map16Canvas.SetHiSheet(hiPx, hiW, hiH);
        var (bgPx, bgW, bgH) = session.BgSheetPhases();
        map16Canvas.SetBgSheet(bgPx, bgW, bgH);
        map16Canvas.CustomBlocks = map16 is { HasCustomBlocks: true } m16 ? t => m16.CustomBlock(t) is not null : null;
        map16Canvas.Bank = Math.Max(0, bankBox.SelectedIndex);
        RebuildChrSheet();
    }

    private void RebuildChrSheet()
    {
        var (px, w, h) = session.ChrPhases(ChrPalRow);
        if (px[0] is not null) chr.SetSheet(px, w, h);
    }

    /// <summary>Rebuild everything a committed Map16 edit invalidates: the tile caches feed
    /// both the level canvas and the picker, so a def change has to reach all three.</summary>
    private void OnMap16Committed()
    {
        if (!session.HasLevel) return;
        session.RecomposeAfterMap16();
        AdoptSession();
        RefreshMap16Sheet();
    }

    /// <summary>The Map16 cursor draws the 8x8 brush's footprint, so it follows the picker —
    /// when the pick changes and when it is dropped.</summary>
    private void AdoptChrBrush()
    {
        map16Canvas.BrushW = chr.Brush.W;
        map16Canvas.BrushH = chr.Brush.H;
        map16Canvas.InvalidateVisual();
    }

    /// <summary>Radio behaviour without a group, as the canvas modes do it: exactly one grain.
    /// The canvas is the one that acts on it — this pair is only how it gets said.</summary>
    private void OnGrain(object? sender, RoutedEventArgs e) => SetGrain(ReferenceEquals(sender, grain8));

    private void SetGrain(bool quad8)
    {
        grain8.IsChecked = quad8;
        grain16.IsChecked = !quad8;
        map16Canvas.Grain = quad8 ? Map16CanvasView.TileGrain.Quad8 : Map16CanvasView.TileGrain.Tile16;
        map16Canvas.InvalidateVisual();
    }

    /// <summary>
    /// The Map16 word a brush cell stamps: the 8x8 tile number in the low 10 bits, then the
    /// palette row. This packing IS the Map16 format (CONTRACT §5), which is why the row lives
    /// with the brush rather than being applied afterwards — and why the flip and priority bits
    /// belong here too, once <see cref="ChrPalRow"/>'s controls have somewhere to live again.
    /// </summary>
    private ushort GfxBrushWord(int bx, int by)
        => (ushort)((chr.TileOfBrushCell(bx, by) & 0x3FF) | (ChrPalRow << 10));

    // ---- Map16 properties inspector ----

    /// <summary>
    /// Show the selected tile's properties. The controls reflect the FIRST tile of a selection and
    /// apply to all of it — the ImGui behaviour, and the only sane one when a lasso can cover
    /// tiles that disagree.
    /// </summary>
    private void RefreshMap16Props()
    {
        if (map16 is not { } m16) return;
        // A value still sitting in the acts-as field belongs to the tiles it was loaded for;
        // land it before the row is reloaded for the new selection.
        if (m16Acts.IsFocused) CommitM16Acts();
        var tiles = map16Canvas.SelectedTiles().ToList();
        m16ActsFor = [];

        // Nothing selected: the row stays put, greyed and blanked out. Hiding it would take the
        // bar's height with it, and there is nothing to say about a tile that is not there.
        m16Fields.IsEnabled = tiles.Count > 0;
        if (tiles.Count == 0)
        {
            loadingM16Props = true;
            m16Acts.Text = "-";
            m16ActsNote.Text = "";
            m16Custom.IsVisible = false;
            m16Priority.IsChecked = false;
            m16Palette.SelectedIndex = -1;
            RefreshM16Colors(-1);
            m16Fields.IsVisible = true;
            m16Unallocated.IsVisible = false;
            loadingM16Props = false;
            return;
        }

        int first = tiles[0];
        // A custom block is a project edit on an FG tile of pages 02-7F, as GPS has it.
        m16Custom.IsVisible = session.HasProject && tiles.All(t => t is >= 0x200 and < 0x8000);

        var def = m16.ReadDef(first);
        m16Fields.IsVisible = def is not null;
        m16Unallocated.IsVisible = def is null;
        if (def is null) return;

        loadingM16Props = true;
        // Acts-like is an FG concept and needs LM's table; say which is missing rather than
        // showing a box that does nothing.
        bool acts = m16.ActsAs(first) is not null;
        m16ActsFor = acts ? tiles.ToArray() : [];
        m16Acts.IsEnabled = acts;
        m16Acts.Text = m16.ActsAs(first) is { } a ? $"{a:X3}" : "";
        m16ActsNote.Text = acts ? "" : NoActsAs(first);
        m16Priority.IsChecked = def[0].Priority;
        m16Palette.SelectedIndex = def[0].Palette;
        RefreshM16Colors(def[0].Palette);
        loadingM16Props = false;
    }

    /// <summary>The Custom button: pick a block file for the selected tiles, or none. The tiles
    /// are taken before the modal opens, for the same reason the acts-as field remembers its own:
    /// the selection can change under a dialog.</summary>
    private async void OnM16Custom(object? sender, RoutedEventArgs e)
    {
        var tiles = map16Canvas.SelectedTiles().Where(t => t is >= 0x200 and < 0x8000).ToList();
        if (tiles.Count == 0 || !session.HasProject) return;
        var dlg = new BlockPickerWindow(session, session.BlockFileOf(tiles[0]));
        await dlg.ShowDialog(this);
        if (dlg.Picked is not { } file) return;
        foreach (int t in tiles) session.AssignBlock(t, file);
        RefreshMap16Props();
        UpdateTitle();
    }

    /// <summary>Commit the acts-as field, or put the ROM's value back if it does not parse.</summary>
    private void ApplyM16Acts()
    {
        if (!CommitM16Acts()) RefreshMap16Props();
    }

    /// <summary>Write the field's value to the tiles the field was LOADED for, not the current
    /// selection: clicking another tile changes the selection and refreshes this row before the
    /// field ever loses focus, and the value typed for the old tile must land on the old tile.
    /// False when the text is not a hex number; a value the table already holds is a no-op.</summary>
    private bool CommitM16Acts()
    {
        if (loadingM16Props || map16 is not { } m16 || m16ActsFor.Length == 0) return true;
        if (!int.TryParse(m16Acts.Text, System.Globalization.NumberStyles.HexNumber, null, out int v)
            || m16.ActsAs(v) is null) return false;
        m16.SetActsAs(m16ActsFor, v);
        return true;
    }

    private void OnFlipX(object? sender, RoutedEventArgs e) => FlipM16(vertical: false);
    private void OnFlipY(object? sender, RoutedEventArgs e) => FlipM16(vertical: true);

    private void FlipM16(bool vertical)
    {
        map16?.Flip(map16Canvas.SelectedTiles(), vertical);
        RefreshMap16Props();
    }

    /// <summary>The sixteen colours a palette row draws with, in the Map16 gutter. Index 0 keeps
    /// the sheet's grey convention — in a tile it means transparent, and a black swatch would read
    /// as black. A row of -1 (nothing selected) leaves the strip empty rather than showing row 0's
    /// colours as if they were the selection's.</summary>
    private void RefreshM16Colors(int row)
    {
        var colors = new uint[16];
        if (row >= 0 && session.PaletteRgba is { } pal && pal.Length >= (row + 1) * 16)
            for (int i = 0; i < 16; i++)
                colors[i] = i == 0 ? 0xFF303030u : pal[row * 16 + i];
        m16Colors.Cols = 16;
        m16Colors.Colors = colors;
        m16Colors.InvalidateVisual();
    }

    /// <summary>The hovered tile: what it is in this level's tileset, when the table knows; what it
    /// acts as, "ID - description", when there is an acts-like table; its number; and its custom
    /// block. A custom tile has no sentence of its own, so it borrows the one for the tile it acts
    /// as — a block set to act as 130 reads as the cement block. Nothing off the sheet.
    ///
    /// The card sits in the canvas's lower-right corner, out of the way; with Alt or Cmd held it
    /// moves up and to the right of the hovered tile instead, to be read while sweeping tiles.
    /// </summary>
    private void ShowActsTip(KeyModifiers mods)
    {
        m16ActsTip.IsVisible = map16 is not null && map16Canvas.HoverQuad is not null;
        if (map16 is not { } m16 || map16Canvas.HoverQuad is not { } h) return;
        int tile = h.Tile;
        int? acts = m16.ActsAsResolved(tile);
        m16TileTipId.Text = $"Tile 0x{tile:X4}";
        string name = Map16Tiles.Describe(tile, session.Tileset);
        if (name.Length == 0 && acts is { } borrowed && borrowed != tile) name = Map16Tiles.Describe(borrowed, session.Tileset);
        m16TileTipText.Text = name;
        m16TileTipText.IsVisible = name.Length > 0;
        m16ActsTipText.IsVisible = acts is not null;
        if (acts is { } a)
            m16ActsTipText.Text = ActsAs.Describe(a) is { Length: > 0 } what ? $"{a:X3} - {what}" : $"{a:X3}";
        // The project's block names its library entry; one already on the ROM (a hack that came
        // with GPS's tables) is only known by its code.
        string? block = session.BlockFileOf(tile) is { } assigned ? $"Custom block: {assigned}"
            : m16.CustomBlock(tile) is { } onRom ? CustomBlockText(onRom) : null;
        m16BlockTipText.Text = block;
        m16BlockTipText.IsVisible = block is not null;
        PlaceActsTip(tile, ZoomChord(mods));
    }

    /// <summary>Where the card goes: the corner, or beside the tile when <paramref name="byTile"/>.
    /// Beside means its left edge just right of the tile and its bottom edge just above it,
    /// anchored by margins so no measurement of the card is needed; it is kept inside the desk
    /// so a tile at the right edge does not push it off screen.</summary>
    private void PlaceActsTip(int tile, bool byTile)
    {
        var desk = this.GetControl<Panel>("Map16Desk");
        if (!byTile)
        {
            m16ActsTip.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
            m16ActsTip.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom;
            m16ActsTip.Margin = new Thickness(14);
            return;
        }
        int idx = tile % Map16Layout.BankTiles;
        double ts = 16 * map16Canvas.Zoom;
        var corner = new Point((idx % Map16Layout.Cols + 1) * ts - map16Canvas.Origin.X, idx / Map16Layout.Cols * ts - map16Canvas.Origin.Y);
        var at = map16Canvas.TranslatePoint(corner, desk) ?? corner;
        const double gap = 6;
        double left = Math.Max(0, Math.Min(at.X + gap, desk.Bounds.Width - m16ActsTip.Bounds.Width));
        double bottom = Math.Max(0, desk.Bounds.Height - at.Y + gap);
        m16ActsTip.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        m16ActsTip.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom;
        m16ActsTip.Margin = new Thickness(left, 0, 0, bottom);
    }
}
