using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Xunit;
using Xunit.Abstractions;

namespace PipeDream.Ui.Tests;

/// <summary>
/// The overworld reader and the Overworld canvas mode: the map comes out of the ROM's own
/// tables the size the engine addresses it, Mario's front door is a level tile, the animated
/// tiles are filled in from GFX14, and the window shows it all on one canvas with the
/// overworld's graphics listed in the Graphics drawer.
/// </summary>
public class OverworldTests(ITestOutputHelper log)
{
    private static Overworld? Open() => PreppedRom.Path is { } p ? new Overworld(Rom.Load(p)) : null;

    [Fact]
    public void the_two_layers_decode_to_the_engines_sizes()
    {
        if (Open() is not { } ow) { log.WriteLine("SKIP: no ROM"); return; }
        Assert.Equal(0x800, ow.Layer1.Length);              // two 32x32 maps of 16x16 cells
        Assert.Equal(0x2000, ow.Layer2.Length);             // two 64x64 maps of 8x8 cells
        // The RLE streams end exactly on the buffer: a short or long decode means the format
        // (or its address) is wrong, and the land would be shifted or truncated.
        Assert.Contains(ow.Layer2, w => (w & 0xFF) != 0);
        Assert.Contains(ow.Layer2.Skip(0x1000), w => (w & 0xFF) != 0);   // the submap map has land too
    }

    /// <summary>What a layer 1 tile does underfoot, from the engine's own tables: the pose byte at
    /// $049FEB (bit 3 swims, bit 4 climbs) and the exit-tile list at $049426 — as Lunar Magic
    /// colours them.</summary>
    [Fact]
    public void path_tiles_are_classified_from_the_engines_tables()
    {
        if (Open() is not { } ow) { log.WriteLine("SKIP: no ROM"); return; }
        Assert.Equal(Overworld.PathKind.None, ow.KindOf(0x00));
        Assert.Equal(Overworld.PathKind.Walk, ow.KindOf(0x01));       // front-facing walk, still a walk
        Assert.Equal(Overworld.PathKind.Walk, ow.KindOf(0x08));
        Assert.Equal(Overworld.PathKind.Swim, ow.KindOf(0x28));
        Assert.Equal(Overworld.PathKind.Swim, ow.KindOf(0x50));
        Assert.Equal(Overworld.PathKind.Climb, ow.KindOf(0x3F));      // the ladder tiles are 3F-41
        Assert.Equal(Overworld.PathKind.Exit, ow.KindOf(0x40));       // the ladder that leaves the map: exit wins
        Assert.Equal(Overworld.PathKind.Exit, ow.KindOf(0x44));
        Assert.Equal(Overworld.PathKind.Level, ow.KindOf(0x56));
        Assert.Equal(Overworld.PathKind.Level, ow.KindOf(0x82));
        Assert.Equal(Overworld.PathKind.Stop, ow.KindOf(0x83));
        Assert.Equal(Overworld.PathKind.None, ow.KindOf(0x87));
    }

    /// <summary>Lunar Magic's path pictures ship with the editor: a straight walk is green, an exit
    /// red, a ladder carries black rungs; level tiles and the tiles LM only tints have none.</summary>
    [Fact]
    public void path_pictures_are_lunar_magics_own()
    {
        var walk = Overworld.PathGlyph(0x01);
        Assert.NotNull(walk);
        Assert.Contains(walk!, p => p == 0xFF00FF00);                  // green, RGBA little-endian
        Assert.Contains(Overworld.PathGlyph(0x25)!, p => p == 0xFF0000FF);   // red
        Assert.Contains(Overworld.PathGlyph(0x3F)!, p => p == 0xFF000000);   // rungs
        Assert.Contains(Overworld.PathGlyph(0x28)!, p => p == 0xFFFF0000);   // blue swim
        Assert.Null(Overworld.PathGlyph(0x00));
        Assert.Contains(Overworld.PathGlyph(0x56)!, p => p == 0xFF00FF00);   // a level tile's green octagon
        Assert.Contains(Overworld.PathGlyph(0x6A)!, p => p == 0xFFFF0000);   // and the blue one
        Assert.Contains(Overworld.PathGlyph(0x4D)!, p => p == 0xFF0000FF);   // the exit LM only tinted with future tiles on
        Assert.Null(Overworld.PathGlyph(0x52));                        // unused; LM draws nothing opaque
    }

    /// <summary>Vanilla numbers level tiles by scanning layer 1 ($04D7F2); Yoshi's House, under
    /// Mario's start, is translevel 0x28 and so level 104 ($05D8A2).</summary>
    [Fact]
    public void level_numbers_follow_the_translevel_table()
    {
        if (Open() is not { } ow) { log.WriteLine("SKIP: no ROM"); return; }
        Assert.Equal(0x104, Overworld.LevelOf(ow.TranslevelAt(6, 7, submapMap: true)));
        Assert.Equal(0x24, Overworld.LevelOf(0x24));
        Assert.Equal(0x101, Overworld.LevelOf(0x25));
        Assert.Equal(0, Overworld.LevelOf(0));
        Assert.Contains(Enumerable.Range(1, 0x5F), tl => ow.BaseEventOf(tl) >= 0);
        Assert.Equal(-1, ow.BaseEventOf(0));                          // $05D608[0] is $FF
    }

    /// <summary>Layer 2 event steps decode to cells of the land: passing Yoshi's Island 1 (event 1)
    /// lays 2x2 pieces up the path from (6,15) on the submap map, as the game does.</summary>
    [Fact]
    public void event_steps_decode_to_land_cells()
    {
        if (Open() is not { } ow) { log.WriteLine("SKIP: no ROM"); return; }
        Assert.Equal(371, ow.EventSteps.Count);
        var first = ow.EventSteps[0];
        Assert.Equal((1, 0x900, 6, 15, true, 2), (first.Event, first.Piece, first.Cx, first.Cy, first.SubmapMap, first.Size));
        Assert.Contains(ow.EventSteps, s => s.Size == 6);
        Assert.All(ow.EventSteps, s => { Assert.InRange(s.Cx, 0, 63); Assert.InRange(s.Cy, 0, 63); });
    }

    /// <summary>The warp tables read in the engine's units and pair up: vanilla's pipes link both
    /// ways, so destinations resolve to the entry that comes back.</summary>
    [Fact]
    public void warps_and_exit_paths_link_to_their_destinations()
    {
        if (Open() is not { } ow) { log.WriteLine("SKIP: no ROM"); return; }
        Assert.Equal(27, ow.WarpCount);
        foreach (var w in ow.Warps) log.WriteLine(w.ToString());
        Assert.NotEmpty(ow.Warps);
        Assert.Contains(ow.Warps, w => w.DestIndex >= 0);
        Assert.All(ow.Warps, w => { Assert.InRange(w.X, 0, 31); Assert.InRange(w.Y, 0, 31); Assert.InRange(w.Submap, 0, 6); });
        foreach (var e in ow.ExitPaths) log.WriteLine(e.ToString());
        Assert.NotEmpty(ow.ExitPaths);
        Assert.Contains(ow.ExitPaths, e => e.DestIndex >= 0);
        Assert.Equal(3, ow.KoopaTeleports.Count);
    }

    /// <summary>The engine's index rules ($049885 for layer 1, the SNES 64x64 tilemap for layer 2):
    /// four screens each, top-left top-right bottom-left bottom-right.</summary>
    [Fact]
    public void cells_are_addressed_in_screen_order()
    {
        Assert.Equal(0x000, Overworld.Layer1Index(0, 0, false));
        Assert.Equal(0x10F, Overworld.Layer1Index(31, 0, false));       // top-right screen, last column
        Assert.Equal(0x2F0, Overworld.Layer1Index(0, 31, false));       // bottom-left screen, last row
        Assert.Equal(0x3FF, Overworld.Layer1Index(31, 31, false));
        Assert.Equal(0x400, Overworld.Layer1Index(0, 0, true));
        Assert.Equal(0x000, Overworld.Layer2Index(0, 0, false));
        Assert.Equal(0x41F, Overworld.Layer2Index(63, 0, false));       // top-right screen
        Assert.Equal(0xFFF, Overworld.Layer2Index(63, 63, false));
        Assert.Equal(0x1000, Overworld.Layer2Index(0, 0, true));
    }

    /// <summary>A new game puts Mario on Yoshi's Island at tile (6, 7) ($009EF0): a level tile
    /// has to be there, and the main map's first level tile is Yoshi's House's neighbour too.</summary>
    [Fact]
    public void marios_start_is_a_level_tile()
    {
        if (Open() is not { } ow) { log.WriteLine("SKIP: no ROM"); return; }
        int tile = ow.Layer1At(6, 7, submapMap: true);
        log.WriteLine($"tile under Mario's start: 0x{tile:X2}");
        Assert.InRange(tile, 0x56, 0x86);
        Assert.Equal(1, Overworld.SubmapAt(6, 7, true));                 // Yoshi's Island, top-left
        Assert.Equal(5, Overworld.SubmapAt(20, 15, true));               // Special World, right-middle
        Assert.Equal(0, Overworld.SubmapAt(20, 15, false));              // the main map is submap 0
    }

    /// <summary>The overworld's castles, level stars and signs come from GFX1E, which vanilla's
    /// uploader gave a fourth plane (the OR of the other three): every drawn pixel lands in
    /// colours 8-F of its row. Read as a plain 3bpp file, the Star World's stars came out red
    /// (row 6 colour 5) where the game and Lunar Magic paint them yellow (colour D). From prep
    /// v25 the plane is in the files, Lunar Magic's way — all of GFX1E, and the 24 GFX08 tiles the
    /// overworld draws (tile 0x37 is one; tile 0x00 is not, and a level's GFX08 stays as it is).</summary>
    [Fact]
    public void gfx1e_and_gfx08_pixels_land_in_colours_8_to_f_on_the_overworld()
    {
        if (Open() is not { } ow) { log.WriteLine("SKIP: no ROM"); return; }
        var fg = Gfx.FgTiles.Load(ow.Rom, Overworld.Tileset, levelAnimation: false);
        Assert.All(fg.Fetch(0x1C8).Where(p => p != 0), p => Assert.True(p >= 8));   // a star quarter: GFX1E tile 0x48
        Assert.All(fg.Fetch(0x137).Where(p => p != 0), p => Assert.True(p >= 8));   // GFX08 tile 0x37 on the overworld
        Assert.Contains(fg.Fetch(0x000), p => p is > 0 and < 8);                    // GFX1C is left alone
        var level = Gfx.FgTiles.Load(ow.Rom, 0, levelAnimation: false);
        Assert.Contains(level.Fetch(0x100), p => p is > 0 and < 8);                 // a level's third file is not filtered
        var pal6 = ow.PaletteOf(6).Rgba; var star = ow.Map16Pixels(0x5F, 6);
        Assert.Contains(pal6[6 * 16 + 0xD], star);                                  // the yellow the game paints
        Assert.DoesNotContain(pal6[6 * 16 + 5], star);                              // not the red a 3bpp read gave
        // The letters of SPECIAL are animated tile 0x7C on layer 2, shown on its second frame as
        // Lunar Magic shows it: GFX14 tile 0x61, an X of colour 2 on colour 1.
        int bpp14 = Gfx.FileBpp(ow.Rom, 0x14);
        var frame1 = Gfx.DecodeTile(Gfx.Cached(ow.Rom, 0x14)!, 0x61 * Gfx.TileBytes(bpp14), bpp14);
        var pal5 = ow.PaletteOf(5).Rgba;
        Assert.Equal(frame1.Select(i => pal5[5 * 16 + i]), ow.TilePixels(0x147C, 5));
        // Animating runs the game's cycle: eight frames on, slots 2-7 show their third picture,
        // while the waterfall slots (counter bits 4-6) are still on their first; parking on
        // Lunar Magic's counter brings the letters back.
        ow.Animate(16);
        var frame2 = Gfx.DecodeTile(Gfx.Cached(ow.Rom, 0x14)!, 0x62 * Gfx.TileBytes(bpp14), bpp14);
        var slot1 = Gfx.DecodeTile(Gfx.Cached(ow.Rom, 0x14)!, 0x49 * Gfx.TileBytes(bpp14), bpp14);    // slot 1 at counter 16: its frame 1
        Assert.Equal(frame2.Select(i => pal5[5 * 16 + i]), ow.TilePixels(0x147C, 5));
        Assert.Equal(slot1.Select(i => i == 0 ? pal5[0] : pal5[5 * 16 + i]), ow.TilePixels(0x1479, 5));
        ow.Animate(Overworld.LunarMagicCounter);
        Assert.Equal(frame1.Select(i => pal5[5 * 16 + i]), ow.TilePixels(0x147C, 5));
        // The water scrolls a pixel a tick instead: tile 0x75's top rows slide left and its bottom
        // rows right, 0x76 slides down, 0x77 left and down. At rest it is the file, as LM draws it.
        var still = (ow.TilePixels(0x1475, 5), ow.TilePixels(0x1476, 5), ow.TilePixels(0x1477, 5));
        ow.Animate(Overworld.LunarMagicCounter + 8);
        var moved = (ow.TilePixels(0x1475, 5), ow.TilePixels(0x1476, 5), ow.TilePixels(0x1477, 5));
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
            {
                Assert.Equal(still.Item1[y * 8 + ((x + (y < 4 ? 1 : 7)) & 7)], moved.Item1[y * 8 + x]);
                Assert.Equal(still.Item2[((y + 7) & 7) * 8 + x], moved.Item2[y * 8 + x]);
                Assert.Equal(still.Item3[((y + 7) & 7) * 8 + ((x + 1) & 7)], moved.Item3[y * 8 + x]);
            }
        ow.Animate(Overworld.LunarMagicCounter);
    }

    /// <summary>The water the main map floats on is VRAM tiles 0x75-0x7F, which the game builds
    /// from GFX14 every frame: without that copy they draw as whatever the FG file has there.</summary>
    [Fact]
    public void animated_water_tiles_are_filled_from_gfx14()
    {
        if (Open() is not { } ow) { log.WriteLine("SKIP: no ROM"); return; }
        // Cell (0,0) of the main map is open sea in vanilla; every pixel is a water colour.
        var px = ow.CellPixels(0, 0, false);
        Assert.Equal(256, px.Length);
        Assert.DoesNotContain(0u, px);                      // layer 2 is opaque land or water
        Assert.True(px.Distinct().Count() <= 8, "sea uses a few colours, not a whole garbage tile");
        var sheet = ow.Map16Pixels(0x56, 0);                // a level tile has art
        Assert.Contains(sheet, c => c != 0);
    }

    /// <summary>The cliff caps at (5,5) on the main map are 8x8 tiles 0x50-0x55 of GFX1C. The level
    /// engine's tile animation overwrites those VRAM slots, and the overworld never runs it: a
    /// loader that applied it drew every cliff top as a black block.</summary>
    [Fact]
    public void cliff_tiles_are_not_blanked_by_the_level_animation_overlay()
    {
        if (Open() is not { } ow) { log.WriteLine("SKIP: no ROM"); return; }
        var px = ow.CellPixels(5, 5, false);
        // Outlines may use colour 0, but no 8x8 quadrant is colour 0 throughout.
        for (int q = 0; q < 4; q++)
        {
            int ox = (q & 1) * 8, oy = (q >> 1) * 8;
            Assert.Contains(Enumerable.Range(0, 64), i => px[(oy + i / 8) * 16 + ox + i % 8] != 0xFF000000u);
        }
    }

    [AvaloniaFact]
    public void the_overworld_mode_shows_the_whole_map_on_one_canvas()
    {
        if (PreppedRom.Path is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        Program.RomPath = p;
        var w = new MainWindow();
        w.Show();
        Dispatcher.UIThread.RunJobs();
        w.GetControl<ToggleButton>("ModeOverworld").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        Assert.True(w.GetControl<DockPanel>("OverworldPane").IsVisible);
        Assert.False(w.GetControl<DockPanel>("LevelPane").IsVisible);
        // The canvas is the land at its own grain, 8x8 cells, laid out as Lunar Magic lays it out:
        // the main map, then the submap map rotated two cells right and one down, its last
        // columns and row wrapping to its left and top; the Tiles tab's drawer is the 0x200 8x8
        // tiles the four FG files give it — the land's and layer 1's.
        var view = w.GetControl<TilemapView>("OwView");
        // The Tiles tab is wider than the two maps: Lunar Magic's own Layer 2 8x8 mode keeps the
        // event pieces to their right and layer 1's Map16 tiles below them, and so does this.
        // The maps, then the event pieces' 48-wide strip beside them; 154 rows for two Map16 pages.
        Assert.Equal((112, 154, 8), (view.Cols, view.Rows, view.CellPx));
        Assert.Equal(0u, view.Backdrop);              // the gaps between the areas show the desk, not black
        Assert.True(Services.EditorSession.OwMapCell(0, 0, out _, out _, out bool sub0) && !sub0);
        Assert.False(Services.EditorSession.OwMapCell(64, 0, out _, out _, out _));                // off the canvas
        Assert.True(Services.EditorSession.OwMapCell(2, 65, out int cx0, out int cy0, out bool sub1) && sub1 && cx0 == 0 && cy0 == 0);
        Assert.True(Services.EditorSession.OwMapCell(0, 64, out int cx1, out int cy1, out _) && cx1 == 62 && cy1 == 63);   // the wrapped corner
        Assert.False(Services.EditorSession.OwHasLayer1(0, 64));                                      // land only there
        Assert.True(Services.EditorSession.OwHasLayer1(2, 65));
        var sheet = w.GetControl<TilemapView>("OwSheet");
        Assert.Equal((16, 32, 8), (sheet.Cols, sheet.Rows, sheet.CellPx));      // all four FG files: the land's and layer 1's
        Assert.True(w.GetControl<DockPanel>("OwToolPanel").IsVisible);
        Assert.True(w.GetControl<StackPanel>("OwBrushBar").IsVisible);

        // The five sub-modes (Sprites the last) are the drawer's tabs, as the Level drawer's are. The layer 1 tabs
        // keep the same canvas and show layer 1's Map16 tiles in the drawer.
        var tabs = w.GetControl<TabStrip>("OwTabs");
        Assert.Equal(5, tabs.ItemCount);
        // One sheet stands in for both tabs' drawers: it marks the block armed on the tab it shows.
        Point Cell(int c, int r) => sheet.TranslatePoint(new Point((c + 0.5) * 8 * sheet.Zoom, (r + 0.5) * 8 * sheet.Zoom), w)!.Value;
        w.MouseDown(Cell(3, 2), MouseButton.Left); w.MouseMove(Cell(4, 3), RawInputModifiers.LeftMouseButton); w.MouseUp(Cell(4, 3), MouseButton.Left);
        Assert.Equal((3, 2, 2, 2), sheet.Selection);
        tabs.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.Null(sheet.Selection);
        Assert.NotNull(sheet.Selected);
        tabs.SelectedIndex = 3;
        Dispatcher.UIThread.RunJobs();
        tabs.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((3, 2, 2, 2), sheet.Selection);
        Assert.Null(sheet.Selected);
        tabs.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("layer 1", w.GetControl<TextBlock>("OwNote").Text);
        Assert.Equal((64, 128, 8), (view.Cols, view.Rows, view.CellPx));
        Assert.Equal((Overworld.VanillaMap16Count + 15) / 16, sheet.Rows);
        Assert.False(w.GetControl<StackPanel>("OwBrushBar").IsVisible);

        // The drawer's layer 1 tiles wear LM's path pictures too, so a path tile can be told from a blank one.
        Assert.Contains(sheet.CellPixels!(0x01)!, p => p == 0xFF00FF00);
        w.GetControl<ToggleButton>("OwShowPaths").IsChecked = false;
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(sheet.CellPixels!(0x01)!, p => p == 0xFF00FF00);

        // Lunar Magic's View menu rides in the bar on every tab; each toggle only redraws.
        Assert.True(w.GetControl<StackPanel>("OwViewBar").IsVisible);
        foreach (var name in new[] { "OwShowPaths", "OwShowLevelNumbers", "OwShowWarps" })
        {
            w.GetControl<ToggleButton>(name).IsChecked = true;
            Dispatcher.UIThread.RunJobs();
        }
        Assert.NotNull(view.Decorate);
        // Event numbers are the Events tab's business: the toggle only shows there, and so does New event.
        Assert.False(w.GetControl<ToggleButton>("OwShowEventNumbers").IsVisible);
        Assert.False(w.GetControl<Button>("OwNewEvent").IsVisible);
        tabs.SelectedIndex = 2;
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.GetControl<ToggleButton>("OwShowEventNumbers").IsVisible);
        Assert.True(w.GetControl<Button>("OwNewEvent").IsVisible);
    }

    /// <summary>
    /// The event pieces and the layer 1 definitions take a stamp THROUGH THE WINDOW, not only
    /// through the session: the one gate every write on the Tiles tab passes used to admit the
    /// two maps alone, so a tile painted on either side area drew, was refused, and snapped
    /// back. The desk between the areas still refuses — its cells share one spare slot.
    /// </summary>
    [AvaloniaFact]
    public void the_tiles_tab_paints_the_event_pieces_and_the_definitions_too()
    {
        if (PreppedRom.Path is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        Program.RomPath = p;
        var w = new MainWindow();
        w.Show();
        Dispatcher.UIThread.RunJobs();
        w.GetControl<ToggleButton>("ModeOverworld").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var session = (Services.EditorSession)typeof(MainWindow)
            .GetField("session", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;
        w.GetControl<TabStrip>("OwTabs").SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        var view = w.GetControl<TilemapView>("OwView");
        var sheet = w.GetControl<TilemapView>("OwSheet");
        var map = session.OwMap!;
        var ow = session.Overworld!;
        view.Zoom = 1;
        Dispatcher.UIThread.RunJobs();

        // Pick 8x8 tile 0x25 from the sheet (row 2, column 5).
        var pick = sheet.TranslatePoint(new Point(5 * 8 * sheet.Zoom + 2, 2 * 8 * sheet.Zoom + 2), w)!.Value;
        w.MouseDown(pick, MouseButton.Left); w.MouseUp(pick, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        int word = 0x25 | Math.Max(0, w.GetControl<ComboBox>("OwPalRow").SelectedIndex) << 10;

        // Canvas (65, 1) is event piece byte 7; the byte has to change, and the word has to be
        // the one the drawer armed, in the reader's own array where the canvas draws from.
        Assert.Equal(Services.EditorSession.OwArea.EventPieces, session.OwAreaAt(65, 1, out int piece));
        Assert.Equal(7, piece);
        Assert.NotEqual(word, map.At(65, 1));
        var at = view.TranslatePoint(new Point(65 * 8 * view.Zoom + 2, 1 * 8 * view.Zoom + 2), w)!.Value;
        w.MouseDown(at, MouseButton.Right); w.MouseUp(at, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(word, map.At(65, 1));
        Assert.Equal(word, ow.EventPieces[7]);

        // The canvas is taller than the window: bring a row to the top of the viewport before
        // aiming at it, or the click lands on the desk below the window and nothing hears it.
        var scroller = view.FindAncestorOfType<ScrollViewer>()!;
        void Reveal(int row) { scroller.Offset = new Vector(0, row * 8 * view.Zoom - 8); Dispatcher.UIThread.RunJobs(); }

        // A definition cell takes it the same way...
        Assert.Equal(Services.EditorSession.OwArea.Layer1Defs, session.OwAreaAt(2, 130, out _));
        Reveal(130);
        var def = view.TranslatePoint(new Point(2 * 8 * view.Zoom + 2, 130 * 8 * view.Zoom + 2), w)!.Value;
        w.MouseDown(def, MouseButton.Right); w.MouseUp(def, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(word, map.At(2, 130));

        // ...and a cell on no area does not: the last, short band of 2x2s leaves cells that belong
        // to nothing, and the desk is not a table.
        int deskCol = Services.EditorSession.OwEventCol + 40, deskRow = Overworld.EventArea.Rows - 1;
        Assert.Equal(Services.EditorSession.OwArea.None, session.OwAreaAt(deskCol, deskRow, out _));
        int spare = map.At(deskCol, deskRow);
        Reveal(deskRow);
        var desk = view.TranslatePoint(new Point(deskCol * 8 * view.Zoom + 2, deskRow * 8 * view.Zoom + 2), w)!.Value;
        w.MouseDown(desk, MouseButton.Right); w.MouseUp(desk, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(spare, map.At(deskCol, deskRow));
    }

    /// <summary>
    /// A stroke redraws only the cells it painted, not the whole map — and what it leaves on
    /// screen once it is let go is exactly what a full recompose would draw: land on either map
    /// (the lower one's wrapped strip too), and a layer 1 tile on the lower map, which only lands
    /// in the arrays the canvas draws from when the stroke commits.
    /// </summary>
    [AvaloniaFact]
    public void a_painted_cell_redraws_only_itself_and_matches_a_full_redraw()
    {
        if (PreppedRom.Path is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        Program.RomPath = p;
        var w = new MainWindow();
        w.Show();
        Dispatcher.UIThread.RunJobs();
        w.GetControl<ToggleButton>("ModeOverworld").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var paint = typeof(MainWindow).GetMethod("OwPaint", flags)!;
        var strokeEnded = typeof(MainWindow).GetMethod("OwStrokeEnded", flags)!;
        var tabs = w.GetControl<TabStrip>("OwTabs");
        var view = w.GetControl<TilemapView>("OwView");

        void PaintMatchesFull(int tab, string brush, int value, params (int C, int R)[] cells)
        {
            tabs.SelectedIndex = tab;
            Dispatcher.UIThread.RunJobs();
            typeof(MainWindow).GetField(brush, flags)!.SetValue(w, value);
            view.ComposeForTests();
            var before = (uint[])view.SurfaceForTests!.Clone();
            var beforeOver = (uint[])view.OverlaySurfaceForTests!.Clone();
            foreach (var (c, r) in cells) paint.Invoke(w, [c, r]);
            strokeEnded.Invoke(w, null);                    // the release: layer 1 lands in the map here
            view.ComposeForTests();
            var partial = (uint[])view.SurfaceForTests!.Clone();
            var partialOver = (uint[])view.OverlaySurfaceForTests!.Clone();
            Assert.True(!partial.SequenceEqual(before) || !partialOver.SequenceEqual(beforeOver));   // the paint showed
            view.Invalidate();
            view.ComposeForTests();
            Assert.Equal(view.SurfaceForTests, partial);
            Assert.Equal(view.OverlaySurfaceForTests, partialOver);
        }

        // Land: the main map, the lower map, and the lower map's wrapped left strip.
        PaintMatchesFull(0, "owBrushTile", 0x25, (10, 10), (20, 90), (0, 70));
        // Layer 1: a 16x16 tile on the lower map, two cells right and one down of its grid.
        PaintMatchesFull(1, "owL1Tile", 0x66, (21, 91));
    }

    /// <summary>
    /// Add and Replace pick their piece in EventPieceWindow: the pieces area, and a pick there is one
    /// whole piece — six cells square in the upper band, two in the lower, whichever the pointer is
    /// over — never a corner of two, and never grown by dragging. A pick on a piece is the choice:
    /// the window closes with it. The cells the short last band leaves belong to no piece, and a
    /// click there takes nothing and leaves the window up. Replace's current piece is lit.
    /// </summary>
    [AvaloniaFact]
    public void the_event_piece_picker_takes_whole_pieces_of_either_size()
    {
        if (PreppedRom.Path is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        Program.RomPath = p;
        var w = new MainWindow();
        w.Show();
        Dispatcher.UIThread.RunJobs();
        w.GetControl<ToggleButton>("ModeOverworld").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var session = (Services.EditorSession)typeof(MainWindow)
            .GetField("session", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;

        // Open a picker, press at one cell and let go at another, and say what it chose.
        (int Src, int Size)? Choose((int C, int R) down, (int C, int R) up, out bool open)
        {
            var dlg = new EventPieceWindow(session, "Replace event step", "Pick a piece", 0x024);
            dlg.Show();
            Dispatcher.UIThread.RunJobs();
            var sheet = dlg.GetControl<TilemapView>("Sheet");
            sheet.FindAncestorOfType<ScrollViewer>()!.Offset = new Vector(0, Math.Max(0, Math.Min(down.R, up.R) * 8 * sheet.Zoom - 40));
            Dispatcher.UIThread.RunJobs();
            Point At((int C, int R) c) => sheet.TranslatePoint(new Point(c.C * 8 * sheet.Zoom + 2, c.R * 8 * sheet.Zoom + 2), dlg)!.Value;
            dlg.MouseDown(At(down), MouseButton.Left);
            if (up != down) dlg.MouseMove(At(up), RawInputModifiers.LeftMouseButton);
            dlg.MouseUp(At(up), MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            open = dlg.IsVisible;
            if (open) dlg.Close();
            return dlg.Result;
        }

        // The sheet is the pieces area as the Tiles canvas lays it out, drawn the same way, with
        // the step's own piece lit, and no OK to press: a pick is the choice.
        var look = new EventPieceWindow(session, "Replace event step", "Pick a piece", 0x024);
        var sheet0 = look.GetControl<TilemapView>("Sheet");
        Assert.Equal((Overworld.EventArea.Cols, Overworld.EventArea.Rows, 8), (sheet0.Cols, sheet0.Rows, sheet0.CellPx));
        Assert.Equal(1, sheet0.CellAt!(1, 0));                         // piece 0, its second byte
        Assert.Equal(36 + 1, sheet0.CellAt!(7, 0));                    // piece 1 starts six cells over
        Assert.Equal(session.OwEventPiecePixels(37), sheet0.CellPixels!(37));
        Assert.Equal(0u, sheet0.Backdrop);
        Assert.NotNull(sheet0.Decorate);
        Assert.Null(look.FindControl<Button>("Ok"));
        Assert.True(sheet0.RepaintOnHover);                            // the reticle follows the pointer

        // A click anywhere in piece 1's six-by-six takes the whole piece, and closes.
        Assert.Equal((0x024, 6), Choose((7, 2), (7, 2), out bool open));   // piece 1 = 36 bytes in
        Assert.False(open);

        // Dragging from one piece into the next takes the one it started on, not a span of both.
        Assert.Equal((0x000, 6), Choose((1, 1), (20, 8), out _));

        // In the lower band a click takes a two-by-two, named from 0x900 as an event step names it.
        int r2 = Overworld.Event2Row;
        Assert.Equal((0x904, 2), Choose((3, r2 + 1), (3, r2 + 1), out _));

        // The short last band leaves cells on no piece: a click there takes nothing and stays open.
        int deskX = 40, deskY = Overworld.EventArea.Rows - 1;
        Assert.Null(Overworld.EventPieceAt(deskX, deskY));
        Assert.Null(Choose((deskX, deskY), (deskX, deskY), out open));
        Assert.True(open);
    }

    /// <summary>
    /// The Events tab's left drawer lists every event that lays something, by number, each with
    /// the first pieces it lays — an event with none is not shown. A click on a row opens that event in the right drawer and
    /// frames the row; a pick on the map frames its row too. An edit rebuilds only the rows whose
    /// steps it changed.
    /// </summary>
    [AvaloniaFact]
    public void the_events_drawer_lists_every_event_and_opens_the_one_clicked()
    {
        if (PreppedRom.Path is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        Program.RomPath = p;
        var w = new MainWindow();
        w.Show();
        Dispatcher.UIThread.RunJobs();
        w.GetControl<ToggleButton>("ModeOverworld").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var session = (Services.EditorSession)typeof(MainWindow)
            .GetField("session", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;
        var list = w.GetControl<StackPanel>("OwEventList");
        Assert.False(w.GetControl<ScrollViewer>("OwEventListScroll").IsVisible);
        w.GetControl<TabStrip>("OwTabs").SelectedIndex = 2;
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.GetControl<ScrollViewer>("OwEventListScroll").IsVisible);
        Assert.False(w.GetControl<ScrollViewer>("OwSheetScroll").IsVisible);
        var ow = session.Overworld!;
        string Text(Control row) => string.Join(" ", row.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

        // The events that lay something, in number order, each with its preview strip; the
        // ones that lay nothing are not shown.
        Assert.Equal(Overworld.EventCount, list.Children.Count);
        for (int ev = 0; ev < Overworld.EventCount; ev++)
        {
            var row = (Control)list.Children[ev];
            bool lays = ow.EventSteps.Any(s => s.Event == ev);
            Assert.Equal(lays, row.IsVisible);
            if (!lays) continue;
            Assert.Contains($"Event {ev:X2}", Text(row));
            Assert.Single(row.GetVisualDescendants().OfType<PixelImage>());
        }
        Assert.Contains(Enumerable.Range(0, Overworld.EventCount), ev => !((Control)list.Children[ev]).IsVisible);
        var strip = session.OwEventPreview(1, 6)!.Value;
        Assert.Equal(Math.Min(6, ow.EventSteps.Count(s => s.Event == 1)) * 52 - 4, strip.W);

        // A click on a row opens its event on the right and frames the row.
        int first = ow.EventSteps[0].Event;
        var target = (Border)list.Children[first];
        target.BringIntoView();
        Dispatcher.UIThread.RunJobs();
        var at = target.TranslatePoint(new Point(4, 4), w)!.Value;
        w.MouseDown(at, MouseButton.Left); w.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.GetControl<Border>("OwEventPanel").IsVisible);
        Assert.Contains($"Event {first:X2}", w.GetControl<TextBlock>("OwEventTitle").Text);
        Assert.NotEqual(Avalonia.Media.Brushes.Transparent, target.BorderBrush);

        // Replace on a step opens the picker with the step's own piece lit, and a pick swaps it in,
        // same spot — and the list's row follows, since its first piece changed.
        var step0 = ow.EventSteps.First(s => s.Event == first);
        int swap = step0.Piece == 0x904 ? 0x908 : 0x904;
        var replace = w.GetControl<StackPanel>("OwEventSteps").Children[0].GetVisualDescendants().OfType<Button>().First(b => (string?)b.Content == "Replace");
        replace.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var dlg = w.OwnedWindows.OfType<EventPieceWindow>().Single();
        Assert.NotNull(dlg.GetControl<TilemapView>("Sheet").Decorate);
        var sheet = dlg.GetControl<TilemapView>("Sheet");
        var (sx, sy) = Overworld.EventCellOf(swap);
        sheet.FindAncestorOfType<ScrollViewer>()!.Offset = new Vector(0, sy * 8 * sheet.Zoom - 40);
        Dispatcher.UIThread.RunJobs();
        var sp = sheet.TranslatePoint(new Point(sx * 8 * sheet.Zoom + 2, sy * 8 * sheet.Zoom + 2), dlg)!.Value;
        var rowBefore = list.Children[first];
        dlg.MouseDown(sp, MouseButton.Left); dlg.MouseUp(sp, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        var now = ow.EventSteps.First(s => s.Event == first);
        Assert.Equal(step0 with { Piece = swap, Size = 2 }, now);
        Assert.NotSame(rowBefore, list.Children[first]);

        // Clearing it rebuilds its row alone, and it goes from the list: it lays nothing now. Every
        // other row is the same control.
        var before = list.Children.ToList();
        w.GetControl<Button>("OwEventClear").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.False(((Control)list.Children[first]).IsVisible);
        Assert.NotSame(before[first], list.Children[first]);
        Assert.All(Enumerable.Range(0, Overworld.EventCount).Where(ev => ev != first), ev => Assert.Same(before[ev], list.Children[ev]));
    }

    /// <summary>
    /// On the Events tab the map picks rather than paints: no reticle, no lasso, and a click on
    /// an event's piece selects the event — its pieces ringed, its steps listed in a drawer on
    /// the right, each with the piece as it lands and where. A click on bare land lets go, and
    /// the drawer goes with it.
    /// </summary>
    [AvaloniaFact]
    public void the_events_tab_picks_an_event_and_lists_its_steps()
    {
        if (PreppedRom.Path is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        Program.RomPath = p;
        var w = new MainWindow();
        w.Show();
        Dispatcher.UIThread.RunJobs();
        w.GetControl<ToggleButton>("ModeOverworld").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var session = (Services.EditorSession)typeof(MainWindow)
            .GetField("session", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;
        w.GetControl<TabStrip>("OwTabs").SelectedIndex = 2;
        Dispatcher.UIThread.RunJobs();
        var view = w.GetControl<TilemapView>("OwView");
        var panel = w.GetControl<Border>("OwEventPanel");
        var ow = session.Overworld!;
        view.Zoom = 1;
        Dispatcher.UIThread.RunJobs();

        // A picking map: no reticle to follow the pointer, no lasso to start.
        Assert.True(view.PickOnLeft);
        Assert.False(panel.IsVisible);

        // Click the first step's first cell: its event is picked and its steps are listed.
        var first = ow.EventSteps[0];
        var foot = Services.EditorSession.OwEventFoot(first);
        Assert.Equal(first.Event, session.OwEventAt(foot.X, foot.Y));
        var scroller = view.FindAncestorOfType<ScrollViewer>()!;
        scroller.Offset = new Vector(Math.Max(0, foot.X * 8 * view.Zoom - 40), Math.Max(0, foot.Y * 8 * view.Zoom - 40));
        Dispatcher.UIThread.RunJobs();
        var at = view.TranslatePoint(new Point(foot.X * 8 * view.Zoom + 2, foot.Y * 8 * view.Zoom + 2), w)!.Value;
        w.MouseDown(at, MouseButton.Left); w.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.True(panel.IsVisible);
        int count = ow.EventSteps.Count(s => s.Event == first.Event);
        Assert.Contains($"Event {first.Event:X2}", w.GetControl<TextBlock>("OwEventTitle").Text);
        Assert.Equal(count, w.GetControl<StackPanel>("OwEventSteps").Children.Count);
        Assert.Contains($"event {first.Event:X2}", w.GetControl<TextBlock>("OwNote").Text);

        // New event offers only events that lay nothing — never one with pieces on the map.
        var empty = session.OwEmptyEvents().ToList();
        Assert.NotEmpty(empty);
        Assert.DoesNotContain(first.Event, empty);
        Assert.All(empty, ev => Assert.Empty(session.OwEventSteps(ev)));

        // Each row carries the piece's picture at the size it lands, and names the step's piece.
        var img = session.OwEventStepImage(first);
        Assert.Equal(first.Size * 8 * first.Size * 8, img.Length);
        Assert.Contains(img, px => px != 0);
        Assert.Contains($"0x{first.Piece:X3}", w.GetControl<StackPanel>("OwEventSteps").Children[0]
            .GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).First(t => t?.Contains("piece") == true));

        // A press on a row picks that step: the row is framed, and a second press lets go.
        Border Row0() => (Border)w.GetControl<StackPanel>("OwEventSteps").Children[0];
        var pickStep = Row0().TranslatePoint(new Point(4, 4), w)!.Value;
        w.MouseDown(pickStep, MouseButton.Left); w.MouseUp(pickStep, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.NotEqual(Avalonia.Media.Brushes.Transparent, Row0().BorderBrush);
        w.MouseDown(pickStep, MouseButton.Left); w.MouseUp(pickStep, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Avalonia.Media.Brushes.Transparent, Row0().BorderBrush);

        // Bare land: no event there, so the pick lets go and the drawer closes.
        var bare = Enumerable.Range(0, Services.EditorSession.Ow8MapRows)
            .SelectMany(r => Enumerable.Range(0, Services.EditorSession.Ow8MapCols).Select(c => (c, r)))
            .First(cr => session.OwEventAt(cr.c, cr.r) < 0 && Services.EditorSession.OwMapCell(cr.c, cr.r, out _, out _, out _));
        scroller.Offset = new Vector(Math.Max(0, bare.c * 8 * view.Zoom - 40), Math.Max(0, bare.r * 8 * view.Zoom - 40));
        Dispatcher.UIThread.RunJobs();
        var off = view.TranslatePoint(new Point(bare.c * 8 * view.Zoom + 2, bare.r * 8 * view.Zoom + 2), w)!.Value;
        w.MouseDown(off, MouseButton.Left); w.MouseUp(off, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.False(panel.IsVisible);

        // Leaving the tab with an event picked puts the drawer away too.
        w.MouseDown(at, MouseButton.Left); w.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        w.GetControl<TabStrip>("OwTabs").SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        Assert.False(panel.IsVisible);
    }

    /// <summary>
    /// The step table can be written back: a step added to an event lands as that event's last,
    /// the table stays grouped by event, the cumulative ends count from the reader's own start
    /// word, and a reload reads back exactly what was written. The destination encode is the
    /// decode's inverse on every step the ROM has, and the table refuses to grow past its room.
    /// </summary>
    [Fact]
    public void event_steps_write_back_and_round_trip()
    {
        if (Open() is not { } ow) { log.WriteLine("SKIP: no ROM"); return; }
        var rom = ow.Rom;
        var before = ow.EventSteps.ToList();
        Assert.NotEmpty(before);

        // Encode is the inverse of decode for every step the ROM carries.
        foreach (var s in before)
        {
            int dst = Overworld.EncodeEventDst(s.Cx, s.Cy, s.SubmapMap);
            var back = Overworld.UnpackEventSteps(Overworld.PackEventSteps([s]))[0];
            Assert.Equal(s, back);
            Assert.Equal(s.SubmapMap, (dst >> 1) >= 0x1000);
        }

        // A step added to event 5 is its last, and the list stays grouped by event.
        int ev = 5, had = before.Count(s => s.Event == ev);
        ow.AddEventStep(new Overworld.EventStep(ev, 0x900 + 4 * 7, 10, 12, false, 2));
        var mine = ow.EventSteps.Where(s => s.Event == ev).ToList();
        Assert.Equal(had + 1, mine.Count);
        Assert.Equal((0x900 + 28, 10, 12, false, 2), (mine[^1].Piece, mine[^1].Cx, mine[^1].Cy, mine[^1].SubmapMap, mine[^1].Size));
        Assert.Equal(ow.EventSteps.Select(s => s.Event).OrderBy(e => e), ow.EventSteps.Select(s => s.Event));

        // Vanilla's table is FULL — 371 steps in the 371 slots between it and the ends table — so
        // the 372nd moves the table: into a RATS block, with both reads repointed at it, the
        // destination read two bytes on. Read back from a file, ends included, it says the same.
        int room = Overworld.EventStepCapacity(rom);
        Assert.Equal((0x04E359 - 0x04DD8D) / 4, room);
        Assert.Equal(room, before.Count);
        Assert.Equal(0x04DD8D, rom.ReadValue(0x04E49F, 3));
        Assert.Null(Overworld.WriteEventSteps(rom, ow.EventSteps));
        int moved = rom.ReadValue(0x04E49F, 3);
        Assert.NotEqual(0x04DD8D, moved);
        Assert.Equal(moved + 2, rom.ReadValue(0x04E4A4, 3));
        Assert.True(Overworld.EventStepCapacity(rom) >= ow.EventSteps.Count);
        string p = Path.Combine(Path.GetTempPath(), $"pd-events-{Guid.NewGuid():N}.smc");
        File.WriteAllBytes(p, rom.Data);
        try { Assert.Equal(ow.EventSteps, new Overworld(Rom.Load(p)).EventSteps); }
        finally { File.Delete(p); }

        // Every step's piece is found on the drawer's sheet where the drawer would pick it, which is
        // where a picked step lights it.
        foreach (var s in before)
        {
            var (x, y) = Overworld.EventCellOf(s.Piece);
            Assert.Equal((s.Piece, x, y, s.Size), Overworld.EventPieceAt(x, y));
        }

        // One step moves, is replaced, and goes, and only within its event.
        var others = ow.EventSteps.Where(s => s.Event != ev).ToList();
        var two = ow.EventSteps.Where(s => s.Event == ev).Take(2).ToList();
        ow.SwapEventSteps(ev, 0, 1);
        Assert.Equal([two[1], two[0]], ow.EventSteps.Where(s => s.Event == ev).Take(2));
        ow.SetEventStep(ev, 0, two[1] with { Piece = 0x904 });
        Assert.Equal(0x904, ow.EventSteps.First(s => s.Event == ev).Piece);
        ow.RemoveEventStep(ev, 0);
        Assert.Equal(two[0], ow.EventSteps.First(s => s.Event == ev));
        Assert.Equal(others, ow.EventSteps.Where(s => s.Event != ev));
        had--;

        // Clearing an event takes only its steps.
        int total = ow.EventSteps.Count;
        Assert.Equal(had + 1, ow.ClearEvent(ev));
        Assert.Equal(total - had - 1, ow.EventSteps.Count);
        Assert.DoesNotContain(ow.EventSteps, s => s.Event == ev);
    }

    /// <summary>
    /// The right drawer's header edits the event: Add picks a piece in EventPieceWindow and arms a
    /// placement, and the next click on the map lays that piece as the event's last step, where it
    /// was clicked; Clear is offered only when there is something to clear.
    /// </summary>
    [AvaloniaFact]
    public void the_events_drawer_adds_a_step_where_the_map_is_clicked()
    {
        if (PreppedRom.Path is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        Program.RomPath = p;
        var w = new MainWindow();
        w.Show();
        Dispatcher.UIThread.RunJobs();
        w.GetControl<ToggleButton>("ModeOverworld").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var session = (Services.EditorSession)typeof(MainWindow)
            .GetField("session", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;
        w.GetControl<TabStrip>("OwTabs").SelectedIndex = 2;
        Dispatcher.UIThread.RunJobs();
        var view = w.GetControl<TilemapView>("OwView");
        var add = w.GetControl<ToggleButton>("OwEventAdd");
        var clear = w.GetControl<Button>("OwEventClear");
        var ow = session.Overworld!;
        view.Zoom = 1;
        Dispatcher.UIThread.RunJobs();
        var scroller = view.FindAncestorOfType<ScrollViewer>()!;
        Point MapAt(int c, int r)
        {
            scroller.Offset = new Vector(Math.Max(0, c * 8 * view.Zoom - 40), Math.Max(0, r * 8 * view.Zoom - 40));
            Dispatcher.UIThread.RunJobs();
            return view.TranslatePoint(new Point(c * 8 * view.Zoom + 2, r * 8 * view.Zoom + 2), w)!.Value;
        }

        // Pick an event by its first step.
        var first = ow.EventSteps[0];
        var foot = Services.EditorSession.OwEventFoot(first);
        var at = MapAt(foot.X, foot.Y);
        w.MouseDown(at, MouseButton.Left); w.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        int ev = first.Event, had = ow.EventSteps.Count(s => s.Event == ev);
        Assert.True(clear.IsEnabled);
        Assert.True(add.IsEnabled);

        // Add opens the piece picker, and nothing is armed until a piece is chosen there: a 2x2.
        add.IsChecked = true;                                     // what a real click does before Click fires
        add.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.NotEqual(true, add.IsChecked);
        var dlg = w.OwnedWindows.OfType<EventPieceWindow>().Single();
        var sheet = dlg.GetControl<TilemapView>("Sheet");
        var sheetScroll = sheet.FindAncestorOfType<ScrollViewer>()!;
        sheetScroll.Offset = new Vector(0, Overworld.Event2Row * 8 * sheet.Zoom - 40);
        Dispatcher.UIThread.RunJobs();
        var pick = sheet.TranslatePoint(new Point(3 * 8 * sheet.Zoom + 2, (Overworld.Event2Row + 1) * 8 * sheet.Zoom + 2), dlg)!.Value;
        dlg.MouseDown(pick, MouseButton.Left); dlg.MouseUp(pick, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.False(dlg.IsVisible);                              // the pick closed it

        // Armed, then click bare land well inside the main map: the step lands there, last.
        Assert.Equal(true, add.IsChecked);
        Assert.Contains("piece at 0x904 should land", w.GetControl<TextBlock>("OwNote").Text);
        Assert.True(view.RepaintOnHover);
        var bare = Enumerable.Range(4, 40).SelectMany(r => Enumerable.Range(4, 40).Select(c => (c, r)))
            .First(cr => session.OwEventAt(cr.c, cr.r) < 0);
        var land = MapAt(bare.c, bare.r);
        w.MouseDown(land, MouseButton.Left); w.MouseUp(land, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        var mine = ow.EventSteps.Where(s => s.Event == ev).ToList();
        Assert.Equal(had + 1, mine.Count);
        Assert.Equal((0x904, bare.c, bare.r, false, 2), (mine[^1].Piece, mine[^1].Cx, mine[^1].Cy, mine[^1].SubmapMap, mine[^1].Size));
        Assert.Equal(had + 1, w.GetControl<StackPanel>("OwEventSteps").Children.Count);
        Assert.False(view.RepaintOnHover);                        // one placement per Add
        Assert.NotEqual(true, add.IsChecked);
        // ...and the new piece now picks its event too.
        Assert.Equal(ev, session.OwEventAt(bare.c, bare.r));

        // Clear asks nothing and takes every step; Ctrl+Z brings them back, Ctrl+Y takes them
        // again, and one more Ctrl+Z pair walks back past the Add as well.
        clear.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(ow.EventSteps, s => s.Event == ev);
        Assert.Empty(w.GetControl<StackPanel>("OwEventSteps").Children);
        Assert.False(clear.IsEnabled);
        w.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(had + 1, ow.EventSteps.Count(s => s.Event == ev));
        Assert.Equal(had + 1, w.GetControl<StackPanel>("OwEventSteps").Children.Count);
        w.KeyPressQwerty(PhysicalKey.Y, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(ow.EventSteps, s => s.Event == ev);
        w.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
        w.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(had, ow.EventSteps.Count(s => s.Event == ev));
        Assert.NotEqual(ev, session.OwEventAt(bare.c, bare.r));   // the added piece is gone from the map too
    }

    /// <summary>The Paths &amp; Levels tab is Lunar Magic's Layer 1 16x16 Editor: the drawer's
    /// Map16 tile is placed by right-click on the 16x16 cell under the pointer, a lasso snaps to
    /// those cells — a cell right and down on the lower map, where LM draws them — and dragging
    /// it moves the tiles, leaving empty ones behind. Edits land in the reader's array, so the
    /// map redraws from them, and in the project for the build.</summary>
    [AvaloniaFact]
    public void the_paths_and_levels_tab_places_and_moves_layer_1_tiles_in_16x16s()
    {
        if (PreppedRom.Path is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        Program.RomPath = p;
        var w = new MainWindow();
        w.Show();
        Dispatcher.UIThread.RunJobs();
        w.GetControl<ToggleButton>("ModeOverworld").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var session = (Services.EditorSession)typeof(MainWindow)
            .GetField("session", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;
        w.GetControl<TabStrip>("OwTabs").SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        var view = w.GetControl<TilemapView>("OwView");
        var sheet = w.GetControl<TilemapView>("OwSheet");
        var l1 = session.OwLayer1!;
        view.Zoom = 4;                      // a 16x16 block at 100% is all grips; zoomed in it has a middle to grab
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((32, 64, 16), (l1.Cols, l1.Rows, l1.CellPx));
        Assert.NotNull(view.Snap);
        Assert.True(view.EditsOverlay);

        // The snap: a 16x16 tile is a 2x2 block of canvas cells, on the main map's even grid and
        // the lower map's shifted one; the wrapped strips carry no layer 1 and snap to nothing.
        Assert.Equal((10, 10, 2, 2), Services.EditorSession.OwLayer1Block(11, 11));
        Assert.Equal((2, 65, 2, 2), Services.EditorSession.OwLayer1Block(3, 66));
        Assert.Equal((0, 64, 1, 1), Services.EditorSession.OwLayer1Block(0, 64));
        view.BeginSelection(11, 11);
        view.Release();
        Assert.Equal((10, 10, 2, 2), view.Selection);
        view.ClearSelection();

        // Pick tile 0x56, the first level tile (row 5, column 6 of the 16px sheet), and place it
        // by right-click on canvas cell (11, 11) — layer 1 cell (5, 5) of the main map.
        var pick = sheet.TranslatePoint(new Point(6 * 16 * sheet.Zoom + 2, 5 * 16 * sheet.Zoom + 2), w)!.Value;
        w.MouseDown(pick, MouseButton.Left); w.MouseUp(pick, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        int before = l1.At(5, 5);
        var at = view.TranslatePoint(new Point(11 * 8 * view.Zoom + 2, 11 * 8 * view.Zoom + 2), w)!.Value;
        w.MouseDown(at, MouseButton.Right); w.MouseUp(at, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        Assert.NotEqual(0x56, before);
        Assert.Equal(0x56, l1.At(5, 5));
        Assert.Equal(0x56, session.Overworld!.Layer1At(5, 5, false));
        Assert.Equal(0x56, session.OwLayer1At(10, 11));           // every quarter of the cell shows it
        Assert.Equal(1, l1.UndoDepth);

        // Lasso the tile and drag it two cells right and down: the block lands on the grid at
        // (7, 7) and its old cell is empty. One undo puts it back.
        double step = 8 * view.Zoom;
        Point Mid(int c, int r) => new((c + 0.5) * step, (r + 0.5) * step);
        view.BeginSelection(10, 10);
        view.Release();
        view.PressAt(Mid(10, 10));
        view.MoveTo(Mid(14, 15));
        view.Release();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0x56, l1.At(7, 7));
        Assert.Equal(0, l1.At(5, 5));
        Assert.Equal((14, 14, 2, 2), view.Selection);
        Assert.Equal(2, l1.UndoDepth);
        Assert.True(l1.Undo());
        Assert.Equal(0x56, l1.At(5, 5));
        Assert.Equal(before, l1.At(7, 7));

        // Delete empties the lassoed tiles (Backspace too, for keyboards without a Delete key).
        view.BeginSelection(10, 10);
        view.Release();
        w.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, l1.At(5, 5));
        Assert.Equal(2, l1.UndoDepth);                            // the undo above took one entry back; the delete adds one
    }

    /// <summary>The Paths &amp; Levels tab grows an Edit button on whichever level tile the pointer
    /// is over — Lunar Magic's Alt-right click, made visible — and hides it over anything else.</summary>
    [AvaloniaFact]
    public void hovering_a_level_tile_offers_its_settings_button()
    {
        if (PreppedRom.Path is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        Program.RomPath = p;
        var w = new MainWindow();
        w.Show();
        Dispatcher.UIThread.RunJobs();
        w.GetControl<ToggleButton>("ModeOverworld").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        w.GetControl<TabStrip>("OwTabs").SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        var session = (Services.EditorSession)typeof(MainWindow)
            .GetField("session", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;
        var view = w.GetControl<TilemapView>("OwView");
        var btn = w.GetControl<Button>("OwEditBtn");
        Assert.False(btn.IsVisible);

        // A level tile on the main map, and a cell of open sea, in canvas cells.
        var lvl = Enumerable.Range(0, 2 * Overworld.Rows)
            .SelectMany(y => Enumerable.Range(0, Overworld.Cols).Select(x => (x, y)))
            .First(c => session.OwLevelTileAt(c.x, c.y) is not null);
        var (lc, lr) = Services.EditorSession.OwLayer1Origin(lvl.x, lvl.y);

        double step = view.CellPx * view.Zoom;
        void Hover(int c, int r) { Place(w, (c, r)); Dispatcher.UIThread.RunJobs(); }
        Hover(lc, lr);
        Assert.True(btn.IsVisible, "no Edit button on a level tile");
        // It sits clear of the tile, up and to its right, in the viewport's coordinates — the
        // map's own margin included, so it lands beside the tile rather than 16px up and left.
        Assert.Equal(view.Margin.Left + (lc + 2) * step + 2, btn.Margin.Left, 1);
        Assert.InRange(btn.Margin.Top, view.Margin.Top, view.Margin.Top + lr * step);

        // Off the tile it LINGERS: the pointer has to cross a strip of map to reach it, and a
        // button that goes on the way is a button you cannot press. It goes when its clock runs out.
        Assert.Null(session.OwLevelTileAt(0, 0));
        Hover(0, 0);
        Assert.True(btn.IsVisible, "the button went the moment the pointer left the tile");
        Invoke(w, "HideOwEditButton");
        Dispatcher.UIThread.RunJobs();
        Assert.False(btn.IsVisible);

        // Leaving starts the clock, and arriving back on a level tile calls it off rather than
        // leaving one running to hide a button that is wanted again.
        Hover(lc, lr);
        Assert.True(btn.IsVisible);
        Hover(0, 0);
        Assert.NotNull(Field(w, "owEditLinger"));
        Hover(lc, lr);
        Assert.Null(Field(w, "owEditLinger"));
        Assert.True(btn.IsVisible);

        // And the button is the Tiles tab's business no more than the Palette drawer's.
        w.GetControl<TabStrip>("OwTabs").SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        Hover(lc, lr);
        Invoke(w, "HideOwEditButton");
        Dispatcher.UIThread.RunJobs();
        Assert.False(btn.IsVisible);
    }

    /// <summary>The Transitions tab wears the same button: Unlink over a tile that has a warp,
    /// Link over a star or pipe that has none, and pressing Link lights every tile the other end
    /// could be while the next click answers.</summary>
    [AvaloniaFact]
    public void the_transitions_tab_links_a_warp_from_the_tile_itself()
    {
        if (PreppedRom.Fork() is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        Program.RomPath = p;
        var w = new MainWindow();
        w.Show();
        Dispatcher.UIThread.RunJobs();
        w.GetControl<ToggleButton>("ModeOverworld").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        w.GetControl<TabStrip>("OwTabs").SelectedIndex = 3;                  // Transitions
        Dispatcher.UIThread.RunJobs();
        var session = (Services.EditorSession)typeof(MainWindow)
            .GetField("session", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;
        var ow = session.Overworld!;
        var btn = w.GetControl<Button>("OwEditBtn");
        // Nothing here edits a tile, so the map picks rather than paints: no 8x8 reticle under
        // the pointer and no lasso.
        Assert.True(w.GetControl<TilemapView>("OwView").PickOnLeft);

        var a = ow.Warps[0];
        var b = ow.Warps.First(x => x.Index == a.DestIndex);
        int ay = a.Y + (a.Submap != 0 ? Overworld.Rows : 0), by = b.Y + (b.Submap != 0 ? Overworld.Rows : 0);
        void Hover(int x, int y) { var (c, r) = Services.EditorSession.OwLayer1Origin(x, y); Place(w, (c, r)); Dispatcher.UIThread.RunJobs(); }

        Hover(a.X, ay);
        Assert.Equal("Unlink", btn.Content);                                 // it has a warp already
        Hover(0, 0);
        Invoke(w, "HideOwEditButton");
        Dispatcher.UIThread.RunJobs();
        Assert.False(btn.IsVisible);                                         // the sea is not a warp tile

        // Freed of its warp, the same tile offers to make a new one.
        Assert.Null(session.UnlinkOwTransition(a.X, ay));
        Hover(a.X, ay);
        Assert.Equal("Link", btn.Content);

        // Pressing it arms the pick: the button goes, the map lights the other ends, and the
        // partner's tile is one of them.
        Invoke(w, "ArmOwLink", a.X, ay);
        Dispatcher.UIThread.RunJobs();
        Assert.False(btn.IsVisible);
        var targets = (List<(int X, int Y)>)Field(w, "owLinkTargets")!;
        Assert.Contains((b.X, by), targets);
        Assert.DoesNotContain((a.X, ay), targets);                           // not back onto itself
        Assert.True(w.GetControl<TilemapView>("OwView").PickOnLeft);

        // The tab paints its subject red: SMW draws stars and pipes the same green as every path
        // and level tile around them, and nothing else on this map is red.
        var (ac, ar) = Services.EditorSession.OwLayer1Origin(a.X, ay);
        var plain = session.Ow8Overlay(ac, ar, true, false)!;
        var red = (uint[])typeof(MainWindow)
            .GetMethod("OwTransitionOverlay", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(w, [ac, ar, true, false])!;
        Assert.NotEqual(plain, red);
        int lit = Enumerable.Range(0, red.Length).First(i => (red[i] >> 24) != 0 && (red[i] & 0xFFFFFF) != 0);
        Assert.True((red[lit] & 0xFF) > (red[lit] >> 8 & 0xFF), "a pipe's pixel is no redder than it was green");

        // Escape calls it off, and the tile is still unlinked.
        w.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(Field(w, "owLinkFrom"));
        Assert.Null(session.OwTransitionAt(a.X, ay));

        // Armed again, a click on a lit tile makes the pair.
        Invoke(w, "ArmOwLink", a.X, ay);
        var (bc, br) = Services.EditorSession.OwLayer1Origin(b.X, by);
        Invoke(w, "OwLinkPicked", (bc, br));
        Dispatcher.UIThread.RunJobs();
        Assert.Null(Field(w, "owLinkFrom"));
        Assert.Equal(b.X, session.OwTransitionAt(a.X, ay)!.Value.DestX);
        Assert.Equal(a.X, session.OwTransitionAt(b.X, by)!.Value.DestX);
    }

    private static void Invoke(MainWindow w, string method, params object?[]? args) => typeof(MainWindow)
        .GetMethod(method, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
        .Invoke(w, args);

    private static object? Field(MainWindow w, string name) => typeof(MainWindow)
        .GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
        .GetValue(w);

    /// <summary>Drive the window's own placement seam: a headless pointer only moves once it has
    /// been pressed, and the button is deliberately hidden while a drag is running.</summary>
    private static void Place(MainWindow w, (int Col, int Row)? hover)
        => typeof(MainWindow).GetMethod("PlaceOwEditButtonAt", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                             .Invoke(w, [hover]);

    /// <summary>
    /// The Transitions tab's link and unlink: a warp is a pair of table slots pointing at each
    /// other, unlinking frees both, and linking writes them back with the destination on the
    /// tile's centre, where every one of vanilla's own sits. Vanilla fills all 27 slots, so a
    /// link with none free is refused with the reason rather than half-written.
    /// </summary>
    [Fact]
    public void warps_link_and_unlink_in_pairs_and_a_full_table_says_so()
    {
        if (PreppedRom.Fork() is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        var s = new Services.EditorSession();
        Assert.True(s.OpenRom(p));
        var ow = s.Overworld!;

        // Vanilla's first warp and the one that comes back: a two-way pipe.
        var a = ow.Warps[0];
        Assert.True(a.DestIndex >= 0);
        var b = ow.Warps.First(w => w.Index == a.DestIndex);
        int ay = a.Y + (a.Submap != 0 ? Overworld.Rows : 0), by = b.Y + (b.Submap != 0 ? Overworld.Rows : 0);
        Assert.False(s.OwLinkableAt(a.X, ay));            // linkable, and not the exit kind
        Assert.Equal(a.Index, s.OwTransitionAt(a.X, ay)!.Value.Slot);
        Assert.Equal(b.Index, s.OwTransitionAt(a.X, ay)!.Value.Partner);

        // Every slot is taken on a vanilla base, so a link needing two of them is refused whole.
        Assert.Equal(-1, ow.FreeWarpSlot());
        var (one, two) = (ow.Warps[2], ow.Warps[3]);
        int oneY = one.Y + (one.Submap != 0 ? Overworld.Rows : 0), twoY = two.Y + (two.Submap != 0 ? Overworld.Rows : 0);
        ow.ClearWarp(one.Index);
        ow.ClearWarp(two.Index);
        ow.SetWarp(two.Index, 0, 31, 31, 0, 0, 0);                  // parked elsewhere: one slot left, two tiles wanting one each
        Assert.Contains("unlink", s.LinkOwTransitions(one.X, oneY, two.X, twoY)!);
        Assert.Null(s.OwTransitionAt(one.X, oneY));                       // and nothing was written on the way
        Assert.Null(s.OwTransitionAt(two.X, twoY));

        // Unlinking takes the pair away together: a pipe with one end left is a one-way trip.
        Assert.Null(s.UnlinkOwTransition(a.X, ay));
        Assert.Null(s.OwTransitionAt(a.X, ay));
        Assert.Null(s.OwTransitionAt(b.X, by));

        // And linking them again points each at the other, on the tile's centre in pixels.
        Assert.Null(s.LinkOwTransitions(a.X, ay, b.X, by));
        var back = s.OwTransitionAt(a.X, ay)!.Value;
        Assert.Equal(b.X, back.DestX);
        Assert.Equal(b.Y, back.DestY);
        Assert.Equal(s.OwTransitionAt(b.X, by)!.Value.Slot, back.Partner);
        Assert.Equal((b.X * 16 + 8) & 0x1FF, ow.Warps.First(w => w.Index == back.Slot).DestX);

        // Written where the game reads it, not only into the editor's copy.
        var rom = s.Rom!;
        int at = rom.FileOffset(Overworld.WarpSources) + 2 * back.Slot;
        Assert.Equal(Overworld.SubmapAt(a.X, a.Y, a.Submap != 0) << 8 | a.X, rom.Data[at] | rom.Data[at + 1] << 8);
    }

    /// <summary>
    /// Lunar Magic's link settings, on the session: a one-way link sends the first tile to the
    /// second and leaves the second alone; one end can be cleared ("No Setting") without touching
    /// the tile it led to; and a tile knows what leads to it. A warp that lands on itself is a
    /// location teleport, and a star or pipe in the submaps' first column is one the game cannot read.
    /// </summary>
    [Fact]
    public void warp_settings_one_way_links_clearing_one_end_and_what_leads_in()
    {
        if (PreppedRom.Fork() is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        var s = new Services.EditorSession();
        Assert.True(s.OpenRom(p));
        var ow = s.Overworld!;
        var a = ow.Warps[0];
        var b = ow.Warps.First(w => w.Index == a.DestIndex);
        int ay = a.Y + (a.Submap != 0 ? Overworld.Rows : 0), by = b.Y + (b.Submap != 0 ? Overworld.Rows : 0);

        // A vanilla pair: each is what leads into the other.
        Assert.Contains(s.OwTransitionsInto(b.X, by), t => (t.X, t.Y) == (a.X, a.Y));
        Assert.Contains(s.OwTransitionsInto(a.X, ay), t => (t.X, t.Y) == (b.X, b.Y));
        Assert.Equal(-1, ow.FreeWarpSlot());                                // vanilla fills all 27

        // One-way: the pair unlinked, a one-way link takes one slot and leaves the far end bare.
        Assert.Null(s.UnlinkOwTransition(a.X, ay));
        Assert.Null(s.LinkOwTransitions(a.X, ay, b.X, by, twoWay: false));
        var one = s.OwTransitionAt(a.X, ay)!.Value;
        Assert.Equal((b.X, b.Y), (one.DestX, one.DestY));
        Assert.Null(s.OwTransitionAt(b.X, by));                             // the far end keeps what it had: nothing
        Assert.True(ow.FreeWarpSlot() >= 0);

        // "No Setting" clears this tile's entry only: link two-way first, then clear one end.
        Assert.Null(s.LinkOwTransitions(a.X, ay, b.X, by));
        Assert.Null(s.ClearOwTransition(a.X, ay));
        Assert.Null(s.OwTransitionAt(a.X, ay));
        Assert.Equal((a.X, a.Y), (s.OwTransitionAt(b.X, by)!.Value.DestX, s.OwTransitionAt(b.X, by)!.Value.DestY));
        Assert.Contains("no transition", s.ClearOwTransition(a.X, ay)!);

        // A warp onto its own tile is a location teleport.
        int slot = ow.FreeWarpSlot();
        ow.SetWarp(slot, Overworld.SubmapAt(a.X, a.Y, a.Submap != 0), a.X, a.Y, Overworld.SubmapAt(a.X, a.Y, a.Submap != 0), a.X, a.Y);
        Assert.True(s.OwTransitionAt(a.X, ay)!.Value.Location);

        Assert.True(Services.EditorSession.OwWarpCellBroken(0, Overworld.Rows));
        Assert.False(Services.EditorSession.OwWarpCellBroken(1, Overworld.Rows));
        Assert.False(Services.EditorSession.OwWarpCellBroken(0, 0));
    }

    /// <summary>The way through an exit tile is a setting: set by hand it rewrites the entry with
    /// the same destination, and a link can be told it where the map's reading would not do. One
    /// way, the far tile keeps what it had.</summary>
    [Fact]
    public void an_exit_tiles_way_through_can_be_set_and_a_link_can_be_one_way()
    {
        if (PreppedRom.Fork() is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        var s = new Services.EditorSession();
        Assert.True(s.OpenRom(p));
        var ow = s.Overworld!;
        var a = ow.ExitPaths.First(e => e.Index == 0);
        var b = ow.ExitPaths.First(e => e.Index == a.DestIndex);
        int ay = a.Y + (a.Submap != 0 ? Overworld.Rows : 0), by = b.Y + (b.Submap != 0 ? Overworld.Rows : 0);

        int turned = a.Dir ^ 1;
        Assert.Null(s.SetOwExitDir(a.X, ay, turned));
        var now = s.OwTransitionAt(a.X, ay)!.Value;
        Assert.Equal(turned, now.Dir);
        Assert.Equal((b.X, b.Y), (now.DestX, now.DestY));
        Assert.Contains("direction", s.SetOwExitDir(a.X, ay, 7)!);

        // Unlinked, then linked one way with the way given: a goes to b; b has nothing.
        Assert.Null(s.UnlinkOwTransition(a.X, ay));
        Assert.Null(s.LinkOwTransitions(a.X, ay, b.X, by, twoWay: false, dirA: a.Dir));
        Assert.Equal(a.Dir, s.OwTransitionAt(a.X, ay)!.Value.Dir);
        Assert.Null(s.OwTransitionAt(b.X, by));
    }

    /// <summary>
    /// The Transitions tab's right drawer: a click on a star or pipe opens it on that tile — where
    /// it leads and whether it comes back, what leads to it, its index read off — and the map rings
    /// it and haloes where it goes. Pick destination arms the link with the drawer's settings, so
    /// one-way off the checkbox lands as one-way; Clear this end leaves the far tile alone; Go there
    /// picks the far tile; bare land lets go.
    /// </summary>
    [AvaloniaFact]
    public void the_transitions_drawer_shows_where_a_tile_leads_and_relinks_it()
    {
        if (PreppedRom.Fork() is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        Program.RomPath = p;
        var w = new MainWindow();
        w.Show();
        Dispatcher.UIThread.RunJobs();
        w.GetControl<ToggleButton>("ModeOverworld").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        w.GetControl<TabStrip>("OwTabs").SelectedIndex = 3;                  // Transitions
        Dispatcher.UIThread.RunJobs();
        var session = (Services.EditorSession)Field(w, "session")!;
        var ow = session.Overworld!;
        var panel = w.GetControl<Border>("OwTransitionPanel");
        Assert.False(panel.IsVisible);

        var a = ow.Warps[0];
        var b = ow.Warps.First(x => x.Index == a.DestIndex);
        var c = ow.Warps.First(x => x.Index != a.Index && x.Index != b.Index && x.DestIndex >= 0);
        int ay = a.Y + (a.Submap != 0 ? Overworld.Rows : 0), by = b.Y + (b.Submap != 0 ? Overworld.Rows : 0), cy = c.Y + (c.Submap != 0 ? Overworld.Rows : 0);
        void Click(int x, int y) { Invoke(w, "OwTransitionClicked", Services.EditorSession.OwLayer1Origin(x, y)); Dispatcher.UIThread.RunJobs(); }

        // Picked: the drawer names it, says where it goes and that it comes back, and who comes in.
        Click(a.X, ay);
        Assert.True(panel.IsVisible);
        Assert.Contains($"({a.X:X2},{a.Y:X2})", w.GetControl<TextBlock>("OwTransitionTitle").Text);
        var dest = w.GetControl<TextBlock>("OwTransitionDest").Text!;
        Assert.Contains($"({b.X:X2},{b.Y:X2})", dest);
        Assert.Contains("and back", dest);
        Assert.Contains($"({b.X:X2},{b.Y:X2})", w.GetControl<TextBlock>("OwTransitionFrom").Text);
        Assert.Contains($"index {a.Index:X2}", w.GetControl<TextBlock>("OwTransitionIndex").Text);
        Assert.False(w.GetControl<DockPanel>("OwTransitionDirRow").IsVisible);   // a pipe has no way through
        Assert.Equal((a.X, ay), Field(w, "owTransition"));

        // One-way to c, through the drawer: c keeps leading where it did.
        var cWas = session.OwTransitionAt(c.X, cy)!.Value;
        w.GetControl<CheckBox>("OwTransitionTwoWay").IsChecked = false;
        var pick = w.GetControl<ToggleButton>("OwTransitionPick");
        pick.IsChecked = true;
        pick.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((a.X, ay), Field(w, "owLinkFrom"));
        Invoke(w, "OwLinkPicked", Services.EditorSession.OwLayer1Origin(c.X, cy));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((c.X, c.Y), (session.OwTransitionAt(a.X, ay)!.Value.DestX, session.OwTransitionAt(a.X, ay)!.Value.DestY));
        Assert.Equal(cWas, session.OwTransitionAt(c.X, cy));
        Assert.Contains("one-way", w.GetControl<TextBlock>("OwTransitionDest").Text);
        Assert.NotEqual(true, pick.IsChecked);

        // Clear this end on c leaves the tile c led to alone, and the drawer says c leads nowhere.
        Click(c.X, cy);
        var cDest = session.OwTransitionAt(c.X, cy)!.Value;
        int cdy = cDest.DestY + (cDest.DestSubmapMap ? Overworld.Rows : 0);
        var farWas = session.OwTransitionAt(cDest.DestX, cdy);
        w.GetControl<Button>("OwTransitionClear").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Null(session.OwTransitionAt(c.X, cy));
        // Where the far tile leads is untouched; only its Partner, worked out from the table, sees c gone.
        Assert.Equal(farWas!.Value with { Partner = -1 }, session.OwTransitionAt(cDest.DestX, cdy));
        Assert.Contains("Nowhere yet", w.GetControl<TextBlock>("OwTransitionDest").Text);
        Assert.False(w.GetControl<Button>("OwTransitionClear").IsEnabled);

        // Go there picks the far tile.
        Click(a.X, ay);
        w.GetControl<Button>("OwTransitionGo").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((c.X, cy), Field(w, "owTransition"));

        // The sea lets go, and the drawer goes with it.
        Click(0, 0);
        Assert.False(panel.IsVisible);
    }

    /// <summary>
    /// The Tiles tab's canvas carries the two areas Lunar Magic keeps beside the maps in its
    /// Layer 2 8x8 mode: the event pieces to the right, layer 1's Map16 definitions below. Both
    /// are 8x8 words like the land, edited by the same brush and written back to their own tables.
    /// The cells are where LM puts them — measured off its status bar on a vanilla ROM 2026-09-08:
    /// canvas (65,1) is the 6x6 pieces' byte 7, and (2,130) is Map16 tile 0x11's top-left word.
    /// </summary>
    [Fact]
    public void the_tiles_canvas_carries_lunar_magics_two_extra_areas()
    {
        if (PreppedRom.Fork() is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        var s = new Services.EditorSession();
        Assert.True(s.OpenRom(p));
        var ow = s.Overworld!;
        var rom = s.Rom!;

        Assert.Equal(Services.EditorSession.OwArea.Map, s.OwAreaAt(10, 10, out _));
        Assert.Equal(Services.EditorSession.OwArea.EventPieces, s.OwAreaAt(65, 1, out int ev));
        Assert.Equal(7, ev);                                                   // piece 0, its own (1,1)
        Assert.Equal(rom.Data[rom.FileOffset(Overworld.EventTiles) + 7], (byte)ow.EventPieces[7]);
        Assert.Equal(Services.EditorSession.OwArea.Layer1Defs, s.OwAreaAt(2, 130, out int def));
        Assert.Equal(4 * 0x11, def);                                           // Map16 tile 0x11, top-left word
        Assert.Equal(0x1D9, ow.Layer1Defs[def] & 0x3FF);
        Assert.Equal(Services.EditorSession.OwArea.None, s.OwAreaAt(64, 130, out _));   // nothing beside the tiles

        // A cell no table reaches draws nothing at all: the desk shows through, which is what the
        // cell is. The filler picture is kept for the event area's own blanks, and comes from the
        // FILE's graphics — 0x7A is one of the cycling animated slots, so the map's copy of it is
        // whatever frame is up, and a cross that flickers is worse than no marker at all.
        Assert.Null(s.Ow8CellPixels(130 * Services.EditorSession.Ow8Cols + 64));
        Assert.Equal(0x7A, Overworld.FillerWord & 0x3FF);
        Assert.NotEqual(ow.FillerPixels(), ow.TilePixels(Overworld.FillerWord, 0));

        // The 2x2 pieces sit UNDER the 6x6s, not in a column beside them.
        Assert.Equal(48, Overworld.Event2Row);
        Assert.Equal((0, 0), Overworld.EventCellOf(0));
        Assert.Equal((0, Overworld.Event2Row), Overworld.EventCellOf(Overworld.Event6Bytes));
        Assert.Equal(Overworld.Event2Across * Overworld.Event2Size, Overworld.EventArea.Cols);
        // 256 pieces twenty-four across leaves the last band short, and those cells belong to nothing.
        Assert.Equal(Services.EditorSession.OwArea.EventPieces,
                     s.OwAreaAt(Services.EditorSession.OwEventCol + 40, Overworld.Event2Row + 1, out _));
        Assert.Equal(Services.EditorSession.OwArea.None,
                     s.OwAreaAt(Services.EditorSession.OwEventCol + 40, Overworld.EventArea.Rows - 1, out _));

        // Every piece byte has a cell and every cell its byte, both ways round.
        for (int i = 0; i < Overworld.EventCells; i++)
        {
            var (x, y) = Overworld.EventCellOf(i);
            Assert.Equal(i, Overworld.EventIndexOf(x, y));
        }

        // The one brush paints all three areas, and a commit takes each word home.
        var map = s.OwMap!;
        Assert.True(map.Stamp(65, 1, 0x123));
        Assert.True(map.Stamp(2, 130, 0x1C4));
        Assert.True(map.Stamp(10, 10, 0x055));
        Assert.True(map.EndStroke());
        Assert.Equal(0x123, ow.EventPieces[7]);
        Assert.Equal(0x1C4, ow.Layer1Defs[def]);
        Assert.Equal(0x055, ow.Layer2[Overworld.Layer2Index(10, 10, false)]);

        // And both tables write back where the game reads them.
        Assert.Null(Overworld.WriteEventPieces(rom, ow.EventPieces));
        Assert.Equal(0x23, rom.Data[rom.FileOffset(Overworld.EventTiles) + 7]);
        Overworld.WriteLayer1Defs(rom, ow.Layer1Defs);
        int at = rom.FileOffset(ow.At.Map16Defs) + 8 * 0x11;
        Assert.Equal(0x1C4, (rom.Data[at] | rom.Data[at + 1] << 8) & 0x3FF);
        // Every piece word round-trips, property byte and all: the tiles are plain bytes but the
        // properties are an RLE stream, and a re-pack that lost one would show up here.
        File.WriteAllBytes(p, rom.Data);
        Assert.Equal(ow.EventPieces, new Overworld(Rom.Load(p)).EventPieces);
    }

    /// <summary>The event area's blank cells — vanilla's meaningless grey tile 0x0BA in row 3 —
    /// draw as the X that says "nothing here", the same picture the canvas puts outside every
    /// area, at rest and while a block carrying one is dragged. A cell a piece really draws with
    /// keeps its own tile.</summary>
    [Fact]
    public void a_blank_event_cell_draws_as_the_x()
    {
        if (PreppedRom.Fork() is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        var s = new Services.EditorSession();
        Assert.True(s.OpenRom(p));
        var ow = s.Overworld!;
        var x = ow.FillerPixels();

        int blank = Array.IndexOf(ow.EventPieces, (ushort)Overworld.BlankEventWord);
        int used = Enumerable.Range(0, Overworld.EventCells)
                             .First(i => ow.EventPieces[i] != Overworld.BlankEventWord && (ow.EventPieces[i] & 0x3FF) != 0);
        Assert.True(blank >= 0, "vanilla leaves blank event cells");
        log.WriteLine($"blank at piece byte {blank:X3}, a used one at {used:X3} (word {ow.EventPieces[used]:X4})");

        int Cell(int index)
        {
            var (cx, cy) = Overworld.EventCellOf(index);
            return cy * Services.EditorSession.Ow8Cols + Services.EditorSession.OwEventCol + cx;
        }
        Assert.Equal(x, s.Ow8CellPixels(Cell(blank)));
        Assert.NotEqual(x, s.Ow8CellPixels(Cell(used)));
        Assert.Equal(ow.TilePixels(ow.EventPieces[used], 0), s.Ow8CellPixels(Cell(used)));

        // ...and in flight, so a dragged block does not turn grey on the way.
        var (bx, by) = Overworld.EventCellOf(blank);
        int col = Services.EditorSession.OwEventCol + bx;
        Assert.Equal(x, s.Ow8WordPixels(Overworld.BlankEventWord, col, by));
        Assert.Equal(ow.TilePixels(ow.EventPieces[used], 0), s.Ow8WordPixels(ow.EventPieces[used], col, by));
    }

    /// <summary>
    /// The other half of the Transitions tab: the exit tiles the player WALKS between maps on.
    /// An entry is a tile and the way he is travelling through it, which the table keeps as his
    /// pixel position; the map says which way that is, because an exit tile is the end of a path.
    /// Unlinking a vanilla pair and linking it again reproduces the ROM's own bytes exactly —
    /// the encoding is right or those twelve bytes an entry differ.
    /// </summary>
    [Fact]
    public void exit_paths_link_from_the_tile_and_the_way_the_path_runs_into_it()
    {
        if (PreppedRom.Fork() is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        var s = new Services.EditorSession();
        Assert.True(s.OpenRom(p));
        var ow = s.Overworld!;

        // Vanilla's first exit pair: a tile on the main map and the one it walks onto.
        var a = ow.ExitPaths.First(e => e.Index == 0);
        var b = ow.ExitPaths.First(e => e.Index == a.DestIndex);
        int ay = a.Y + (a.Submap != 0 ? Overworld.Rows : 0), by = b.Y + (b.Submap != 0 ? Overworld.Rows : 0);
        // Both entries decode onto real exit tiles, travelling opposite ways — and the map alone
        // says which way, which is what makes linking them possible without asking.
        foreach (var (e, ey) in new[] { (a, ay), (b, by) })
        {
            Assert.Equal(Overworld.PathKind.Exit, ow.KindOf(ow.Layer1At(e.X, e.Y, e.Submap != 0)));
            Assert.Equal(e.Dir, ow.TravelDirOf(e.X, e.Y, e.Submap != 0));
            Assert.True(s.OwLinkableAt(e.X, ey));                    // the exit kind, not a star or pipe
            Assert.True(s.OwTransitionAt(e.X, ey)!.Value.Exit);
        }
        Assert.Equal(a.Dir ^ 1, b.Dir);
        Assert.Equal((b.X, b.Y), (a.DestX, a.DestY));

        // A pipe and an exit tile are different tables, and neither leads to the other.
        var pipe = ow.Warps[0];
        Assert.Contains("exit tile", s.LinkOwTransitions(a.X, ay, pipe.X, pipe.Y + (pipe.Submap != 0 ? Overworld.Rows : 0))!);

        byte[] Entry(int slot) => [.. Enumerable.Range(0, 5).Select(k => ow.ExitTable[5 * slot + k]),
                                   .. Enumerable.Range(0, 5).Select(k => ow.ExitTable[5 * Overworld.ExitCount + 5 * slot + k]),
                                   .. Enumerable.Range(0, 2).Select(k => ow.ExitTable[10 * Overworld.ExitCount + 2 * slot + k])];
        var (wasA, wasB) = (Entry(a.Index), Entry(b.Index));

        Assert.Null(s.UnlinkOwTransition(a.X, ay));
        Assert.Null(s.OwTransitionAt(a.X, ay));
        Assert.Null(s.OwTransitionAt(b.X, by));

        // And back again, byte for byte — including the arrival tile in the third table.
        Assert.Null(s.LinkOwTransitions(a.X, ay, b.X, by));
        Assert.Equal(wasA, Entry(a.Index));
        Assert.Equal(wasB, Entry(b.Index));
        Assert.Equal(b.Index, s.OwTransitionAt(a.X, ay)!.Value.Partner);

        // Written where the game reads it, not only into the editor's copy.
        var rom = s.Rom!;
        Assert.Equal(wasA[0], rom.Data[rom.FileOffset(Overworld.ExitSources) + 5 * a.Index]);
        Assert.Equal(wasA[10], rom.Data[rom.FileOffset(Overworld.ExitDestTiles) + 2 * a.Index]);
    }

    /// <summary>
    /// Lunar Magic's Modify Level Tile Settings, per level tile: what it enters, the event
    /// passing it fires, and the direction each of its four exits opens. The two tables are per
    /// TRANSLEVEL and live in place, so an edit shows on the badges and survives a build; a tile
    /// that is not a level tile has no settings at all.
    /// </summary>
    [Fact]
    public void a_level_tiles_settings_read_and_write_the_two_per_translevel_tables()
    {
        if (PreppedRom.Fork() is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        var s = new Services.EditorSession();
        Assert.True(s.OpenRom(p));
        var ow = s.Overworld!;

        // Yoshi's House on the main map is a level tile; the sea beside it is not.
        var found = Enumerable.Range(0, 2 * Overworld.Rows)
            .SelectMany(y => Enumerable.Range(0, Overworld.Cols).Select(x => (x, y)))
            .Select(c => s.OwLevelTileAt(c.x, c.y))
            .First(t => t is { Translevel: > 0 });
        var tile = found!.Value;
        Assert.Equal(Overworld.LevelOf(tile.Translevel), tile.Level);
        Assert.Equal(4, tile.ExitDirs.Length);
        // A base of ours numbers by scan order and keeps the vanilla direction table: the two
        // are never both editable, and this is the half that is.
        Assert.False(tile.LevelEditable);
        Assert.True(tile.DirsEditable);
        Assert.Null(s.OwLevelTileAt(0, 0));                       // the sea at the corner

        Assert.True(s.SetOwLevelTile(tile, level: tile.Level, baseEvent: 0x21, exitDirs: [3, 2, 1, 0]), s.Status);
        Assert.Equal(0x21, ow.BaseEventOf(tile.Translevel));
        Assert.Equal([3, 2, 1, 0], Enumerable.Range(0, 4).Select(e => ow.ExitDirOf(tile.Translevel, e)));
        // Packed as the game reads them: 7-6 normal, then the three secret exits.
        Assert.Equal(0xE4, ow.ExitDirTable[tile.Translevel]);

        // And written where the GAME looks, not only into the editor's copy.
        var rom = s.Rom!;
        Assert.Equal(0x21, rom.Data[rom.FileOffset(Overworld.BaseEvents) + (tile.Translevel & 0x7F)]);
        Assert.Equal(0xE4, rom.Data[rom.FileOffset(Overworld.ExitDirs) + tile.Translevel]);

        // "No event" round-trips as $FF, and the settings read back through the tile.
        Assert.True(s.SetOwLevelTile(tile, level: tile.Level, baseEvent: -1, exitDirs: tile.ExitDirs), s.Status);
        Assert.Equal(-1, s.OwLevelTileAt(tile.X, tile.Y + (tile.SubmapMap ? Overworld.Rows : 0))!.Value.BaseEvent);
    }

    /// <summary>
    /// The dialog's initial flags are the ROM's: vanilla's new-game list of eight (translevel,
    /// flags) pairs at $009EE0 — Yoshi's House (translevel 0x28, level 104) starts with left and
    /// right open — and nothing for a level the list leaves out. A ROM whose new-game loop is not
    /// vanilla's, with no Lunar Magic table to fall back on, has no flags to show rather than wrong ones.
    /// </summary>
    [AvaloniaFact]
    public void a_level_tiles_initial_flags_come_from_the_rom()
    {
        if (PreppedRom.Fork() is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        var s = new Services.EditorSession();
        Assert.True(s.OpenRom(p));
        var ow = s.Overworld!;
        Assert.Equal(0x03, ow.InitialFlagsOf(0x28));                    // left, right
        Assert.Equal(0x08, ow.InitialFlagsOf(0x5B));                    // up
        Assert.Equal(0x04, ow.InitialFlagsOf(0x57));                    // down
        Assert.Equal(0x02, ow.InitialFlagsOf(0x5C));                    // left
        Assert.Equal(0, ow.InitialFlagsOf(0x01));                       // not in the list

        // Through the tile and into the dialog's boxes.
        var yoshi = Enumerable.Range(0, 2 * Overworld.Rows)
            .SelectMany(y => Enumerable.Range(0, Overworld.Cols).Select(x => (x, y)))
            .Select(c => s.OwLevelTileAt(c.x, c.y))
            .First(t => t is { Translevel: 0x28 })!.Value;
        Assert.Equal(0x104, yoshi.Level);
        Assert.Equal(0x03, yoshi.InitialFlags);
        var dlg = new OwLevelTileWindow(yoshi);
        var boxes = dlg.GetControl<StackPanel>("Flags").Children.OfType<CheckBox>().ToDictionary(b => (string)b.Content!, b => b.IsChecked == true);
        Assert.True(boxes["Enable left"] && boxes["Enable right"]);
        Assert.False(boxes["Enable up"] || boxes["Enable down"] || boxes["Level has been passed"] || boxes["Save prompt"]);

        // A loop that is not vanilla's, and no table of Lunar Magic's: nothing to read.
        var rom = s.Rom!;
        rom.Data[rom.FileOffset(0x009F0E)] = 0x22;
        Assert.Null(ow.InitialFlagsOf(0x28));
    }

    /// <summary>Layer 1 writes back where the game reads it: the low bytes in place, and the
    /// edited map reads back from a ROM built with it. A tile from page 1 has nowhere to go on a
    /// vanilla ROM, and the writer says so rather than dropping its high byte silently.</summary>
    [Fact]
    public void layer_1_writes_in_place_and_reads_back()
    {
        if (PreppedRom.Path is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        var rom = Rom.Load(p);
        var ow = new Overworld(rom);
        var words = (ushort[])ow.Layer1.Clone();
        words[Overworld.Layer1Index(5, 5, false)] = 0x56;
        words[Overworld.Layer1Index(3, 4, true)] = 0x01;
        Assert.Null(Overworld.WriteLayer1(rom, words));
        var built = Rom.Load(p);                                 // a fresh ROM with the written bytes: what a build hands the game
        Array.Copy(rom.Data, built.Data, rom.Data.Length);
        var read = new Overworld(built);
        Assert.Equal(0x56, read.Layer1At(5, 5, false));
        Assert.Equal(0x01, read.Layer1At(3, 4, true));
        words[Overworld.Layer1Index(0, 0, false)] = 0x100;
        Assert.Contains("0x100", Overworld.WriteLayer1(rom, words));
    }

    /// <summary>The Palette drawer's Overworld tab shows a submap's colours and puts the map, not
    /// the level, beside them; the Level tab puts the level back.</summary>
    [AvaloniaFact]
    public void the_palette_drawer_has_an_overworld_tab_that_shows_the_map()
    {
        if (PreppedRom.Path is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        Program.RomPath = p;
        var w = new MainWindow();
        w.Show();
        Dispatcher.UIThread.RunJobs();
        w.GetControl<ToggleButton>("ModePalette").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var session = (Services.EditorSession)typeof(MainWindow)
            .GetField("session", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;
        var tabs = w.GetControl<TabStrip>("PalScopeTabs");
        var grid = w.GetControl<PaletteGridView>("PaletteGrid");
        Assert.Equal(2, tabs.ItemCount);
        Assert.True(w.GetControl<DockPanel>("LevelPane").IsVisible);
        Assert.False(w.GetControl<DockPanel>("OverworldPane").IsVisible);
        Assert.Equal(session.PaletteRgba, grid.Colors);

        tabs.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.False(w.GetControl<DockPanel>("LevelPane").IsVisible);
        Assert.True(w.GetControl<DockPanel>("OverworldPane").IsVisible);
        Assert.True(w.GetControl<StackPanel>("PalSubmapRow").IsVisible);
        Assert.False(w.GetControl<StackPanel>("PaletteBgRow").IsVisible);   // the back-area colour is the level header's
        Assert.Equal(session.Overworld!.PaletteOf(0).Rgba, grid.Colors);
        // Colours only: no brushes, no View toggles, layer 1 on, the path pictures off.
        Assert.False(w.GetControl<StackPanel>("OwBrushBar").IsVisible);
        Assert.False(w.GetControl<StackPanel>("OwViewBar").IsVisible);
        var owView = w.GetControl<TilemapView>("OwView");
        Assert.NotNull(owView.OverlayPixels);
        Assert.DoesNotContain(owView.OverlayPixels!(2 * 11, 2 * 3) ?? [], c => c == 0xFF00FF00);   // main map (11,3) is a walk tile: blank art, and no green picture over it
        // The zoom slider drives the map while it is the canvas showing: the overworld's half-steps.
        var zoom = w.GetControl<Slider>("ZoomSlider");
        Assert.Equal(50, zoom.TickFrequency);
        zoom.Value = 300;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, w.GetControl<TilemapView>("OwView").Zoom);
        w.GetControl<ComboBox>("PalSubmap").SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(session.Overworld!.PaletteOf(1).Rgba, grid.Colors);
        Assert.Equal("", w.GetControl<TextBlock>("PaletteNote").Text);      // nothing edited, nothing to say
        // Prep v32 gives every submap all 256 of its colours, as Lunar Magic does: the rows the
        // level loader fills on vanilla are editable, and so is colour 0.
        Assert.All(Enumerable.Range(0, 256), i => Assert.False(grid.IsDisabled!(i)));

        tabs.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.GetControl<DockPanel>("LevelPane").IsVisible);
        Assert.False(w.GetControl<DockPanel>("OverworldPane").IsVisible);
        Assert.Equal(session.PaletteRgba, grid.Colors);
        Assert.True(w.GetControl<StackPanel>("PaletteBgRow").IsVisible);
        Assert.Equal(10, zoom.TickFrequency);                // and back to the level's steps
    }

    /// <summary>
    /// An overworld colour is a word in one of the overworld's tables, and editing it edits that
    /// word: a colour from a shared table changes every submap, one from a submap's own set
    /// changes only the submaps that load that set (Vanilla Dome and Valley of Bowser share one),
    /// and a colour the level loader leaves behind is not the overworld's to edit at all. One
    /// undo takes an edit back, and putting the ROM's own colour back removes it. That is a base
    /// still on the vanilla tables — prep v31 or older, or a ROM Lunar Magic has not saved an
    /// overworld palette into; from v32 every colour is its submap's own.
    /// </summary>
    [Fact]
    public void an_overworld_colour_edits_the_word_every_submap_that_loads_it_shares()
    {
        if (!File.Exists(ReferenceRoms.Vanilla)) { log.WriteLine("SKIP: no ROM"); return; }
        string p = Path.Combine(Path.GetTempPath(), $"pd-v31-{Guid.NewGuid():N}.smc");
        File.Copy(ReferenceRoms.Vanilla, p);
        Assert.Null(RomPrep.PrepInPlace(p, version: 31));
        var s = new Services.EditorSession();
        Assert.True(s.OpenRom(p));
        var ow = s.Overworld!;

        Assert.Null(s.OwPaletteSource(0, 0x11));                     // rows 0-3 colours 1-7: level C7's
        Assert.Equal(Overworld.Submaps, s.OwPaletteSharers(0, 0x29).Length);   // $00B528: everyone's
        Assert.Equal([2, 4], s.OwPaletteSharers(2, 0x41));           // Vanilla Dome's set is Valley of Bowser's too

        // A shared colour, edited from Yoshi's Island, shows on the main map.
        ushort was = ow.PaletteOf(0).Bgr[0x29], now = (ushort)(was ^ 0x1F);
        Assert.True(s.SetOwPaletteColor(1, 0x29, now));
        Assert.Equal(now, ow.PaletteOf(0).Bgr[0x29]);
        Assert.True(s.IsOwPaletteEdited(6, 0x29));
        Assert.Equal(1, s.OwPaletteEditCount);

        // A submap's own colour stays its own.
        ushort other = ow.PaletteOf(3).Bgr[0x41];
        Assert.True(s.SetOwPaletteColor(2, 0x41, (ushort)(ow.PaletteOf(2).Bgr[0x41] ^ 0x3E0)));
        Assert.Equal(ow.PaletteOf(2).Bgr[0x41], ow.PaletteOf(4).Bgr[0x41]);
        Assert.Equal(other, ow.PaletteOf(3).Bgr[0x41]);

        Assert.False(s.SetOwPaletteColor(0, 0x11, 0x7FFF));          // refused: nothing to write it to

        Assert.True(s.PaletteUndo());
        Assert.True(s.PaletteUndo());
        Assert.Equal(was, ow.PaletteOf(0).Bgr[0x29]);
        Assert.Equal(0, s.OwPaletteEditCount);

        Assert.True(s.SetOwPaletteColor(0, 0x29, now));
        Assert.True(s.SetOwPaletteColor(0, 0x29, was));              // back to the ROM's: no edit left
        Assert.Equal(0, s.OwPaletteEditCount);
    }

    /// <summary>Each submap has a second palette, the one loaded once the special world is
    /// passed: the second half of Lunar Magic's table. Showing it is a view state of the map, and
    /// while it is on, a swatch is that palette's word — an edit there leaves the first palette
    /// alone, and the build takes its address as an overworld colour.</summary>
    [Fact]
    public void the_special_world_passed_palettes_are_the_tables_second_half()
    {
        if (PreppedRom.Fork() is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        var s = new Services.EditorSession();
        Assert.True(s.OpenRom(p));
        var ow = s.Overworld!;
        int table = s.Rom!.LmOwPaletteTable;
        var before = ow.PaletteOf(0).Bgr.ToArray();

        ow.SpecialPassed = true;
        Assert.NotEqual(before, ow.PaletteOf(0).Bgr);                    // vanilla's autumn main map
        Assert.Equal(Palette.LoadOverworld(s.Rom!, 0, specialPassed: true).Bgr, ow.PaletteOf(0).Bgr);
        int at = table + (1 + Overworld.Submaps) * 0x200 + 0x41 * 2;
        Assert.Equal(at, s.OwPaletteSource(1, 0x41));
        Assert.True(Palette.IsOverworldColor(s.Rom!, at));

        ushort now = (ushort)(ow.PaletteOf(1).Bgr[0x41] ^ 0x1F);
        Assert.True(s.SetOwPaletteColor(1, 0x41, now));
        Assert.Equal(now, ow.PaletteOf(1).Bgr[0x41]);
        ow.SpecialPassed = false;
        Assert.NotEqual(now, ow.PaletteOf(1).Bgr[0x41]);                 // the first palette is untouched
        Assert.Equal(table + 1 * 0x200 + 0x41 * 2, s.OwPaletteSource(1, 0x41));
    }

    /// <summary>The Overworld tab's "Special world passed" shows each submap's second palette,
    /// beside the map drawn in it; leaving the tab puts the map back as a new game sees it, and
    /// coming back finds the box still ticked.</summary>
    [AvaloniaFact]
    public void the_palette_drawer_shows_the_special_world_passed_palette_while_ticked()
    {
        if (PreppedRom.Path is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        Program.RomPath = p;
        var w = new MainWindow();
        w.Show();
        Dispatcher.UIThread.RunJobs();
        w.GetControl<ToggleButton>("ModePalette").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var session = (Services.EditorSession)typeof(MainWindow)
            .GetField("session", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;
        var tabs = w.GetControl<TabStrip>("PalScopeTabs");
        var grid = w.GetControl<PaletteGridView>("PaletteGrid");
        var passed = w.GetControl<CheckBox>("PalSpecialPassed");
        tabs.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.True(passed.IsVisible);
        var first = session.Overworld!.PaletteOf(0).Rgba.ToArray();

        passed.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.True(session.Overworld!.SpecialPassed);
        Assert.Equal(Palette.LoadOverworld(session.Rom!, 0, specialPassed: true).Rgba, grid.Colors);
        Assert.NotEqual(first, grid.Colors);

        tabs.SelectedIndex = 0;                                          // the Level tab: the map is put back
        Dispatcher.UIThread.RunJobs();
        Assert.False(session.Overworld!.SpecialPassed);
        tabs.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.True(passed.IsChecked);
        Assert.True(session.Overworld!.SpecialPassed);

        w.GetControl<ToggleButton>("ModeOverworld").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.False(session.Overworld!.SpecialPassed);                  // and so does leaving the mode
    }

    /// <summary>The layer 2 streams round-trip through the encoder, and the vanilla map re-packs
    /// into the room the ROM gives it — the writer refuses a map that would not.</summary>
    [Fact]
    public void layer_2_round_trips_and_the_vanilla_map_fits_its_own_space()
    {
        if (PreppedRom.Fork() is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        var rom = Rom.Load(p);
        var words = Overworld.DecodeLayer2(rom, out int lowEnd, out int highEnd);
        var (lo, hi) = Overworld.EncodeLayer2(words);
        log.WriteLine($"vanilla streams {rom.FileOffset(Overworld.Layer2High) - rom.FileOffset(Overworld.Layer2Low)}+{highEnd - rom.FileOffset(Overworld.Layer2High)} bytes; re-encoded {lo.Length}+{hi.Length}");
        // Decode what we encode: the exact inverse, plane by plane.
        var back = new ushort[words.Length];
        int o = 0, i = 0;
        while (o < back.Length) { int n = lo[i++]; if ((n & 0x80) == 0) for (int k = 0; k <= n; k++) back[o++] = lo[i++]; else { byte v = lo[i++]; for (int k = 0; k <= (n & 0x7F); k++) back[o++] = v; } }
        o = 0; i = 0;
        while (o < back.Length) { int n = hi[i++]; if ((n & 0x80) == 0) for (int k = 0; k <= n; k++) back[o++] |= (ushort)(hi[i++] << 8); else { byte v = hi[i++]; for (int k = 0; k <= (n & 0x7F); k++) back[o++] |= (ushort)(v << 8); } }
        Assert.Equal(words, back);

        // An edit that changes one word writes back and reads back through the ROM's own decoder.
        words[Overworld.Layer2Index(10, 10, false)] ^= 0x0001;
        Assert.Null(Overworld.WriteLayer2(rom, words));
        Assert.Equal(words, Overworld.DecodeLayer2(rom));
        // A map of all-different words cannot pack: the writer says so instead of overflowing.
        var noise = new ushort[words.Length];
        for (int k = 0; k < noise.Length; k++) noise[k] = (ushort)(k * 7919);
        Assert.Contains("room", Overworld.WriteLayer2(rom, noise));
    }

    /// <summary>Painting the Tiles tab writes layer 2 words with undo, lands them in the ROM's edited
    /// copy the map draws from, and stashes them in the project.</summary>
    [AvaloniaFact]
    public void right_click_paints_layer_2_and_the_edit_is_kept()
    {
        if (PreppedRom.Fork() is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        Program.RomPath = p;
        var w = new MainWindow();
        w.Show();
        Dispatcher.UIThread.RunJobs();
        w.GetControl<ToggleButton>("ModeOverworld").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var session = (Services.EditorSession)typeof(MainWindow)
            .GetField("session", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;
        var map = session.OwMap!;
        var view = w.GetControl<TilemapView>("OwView");
        var sheet = w.GetControl<TilemapView>("OwSheet");

        // Pick tile 0x23 (row 2, column 3) in the drawer, palette row 5 from the bar.
        var pick = sheet.TranslatePoint(new Point(3 * 8 * sheet.Zoom + 2, 2 * 8 * sheet.Zoom + 2), w)!.Value;
        w.MouseDown(pick, MouseButton.Left); w.MouseUp(pick, MouseButton.Left);
        w.GetControl<ComboBox>("OwPalRow").SelectedIndex = 5;
        Dispatcher.UIThread.RunJobs();

        int before = map.At(20, 20), depth = map.UndoDepth;
        var at = view.TranslatePoint(new Point(20 * 8 * view.Zoom + 2, 20 * 8 * view.Zoom + 2), w)!.Value;
        w.MouseDown(at, MouseButton.Right); w.MouseUp(at, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(0x23 | 5 << 10, map.At(20, 20));
        // Delete over a lasso puts the region's fill back — the main map's sea — as one undo.
        view.BeginSelection(20, 20);
        view.Release();
        w.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(map.At(0, 0), map.At(20, 20));
        Assert.True(map.Undo());
        Assert.Equal(0x23 | 5 << 10, map.At(20, 20));
        // What the Tiles tab paints and moves is layer 2 alone: a cell under Yoshi's House (the
        // submap map's (6,7), 8x8 (12,14), which the canvas shows at (14, 79) — two right and
        // one down of the map's corner, as LM lays it out) draws the land word, and the level
        // tile comes from the overlay, which a lasso never carries. The wrapped strip at the lower
        // map's top is land from its last row, with no layer 1 over it.
        int cell = 79 * Services.EditorSession.Ow8Cols + 14;
        Assert.Equal(session.Overworld!.TilePixels(map.At(14, 79), 1), session.Ow8CellPixels(cell));
        Assert.Contains(session.Ow8OverlayPixels(14, 79)!, c => c != 0);
        Assert.Equal(session.Overworld!.Layer2[Overworld.Layer2Index(62, 63, true)], map.At(0, 64));
        Assert.Null(session.Ow8OverlayPixels(0, 64));
        Assert.NotNull(view.OverlayPixels);
        // Layer 1 off leaves Lunar Magic's path pictures in the overlay; Paths off too leaves nothing.
        w.GetControl<ToggleButton>("OwShowLayer1").IsChecked = false;
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(view.OverlayPixels);
        w.GetControl<ToggleButton>("OwShowPaths").IsChecked = false;
        Dispatcher.UIThread.RunJobs();
        Assert.Null(view.OverlayPixels);
        Assert.Equal(depth + 1, map.UndoDepth);
        Assert.Equal(0x23 | 5 << 10, session.Overworld!.Layer2[Overworld.Layer2Index(20, 20, false)]);   // the map draws from it
        Assert.Equal(map.At(20, 20), session.Rom!.OwLayer2![Overworld.Layer2Index(20, 20, false)]);   // and the ROM carries it
        Assert.True(map.Undo());
        Assert.Equal(before, map.At(20, 20));

        // A lasso across the sheet arms a block, as the level's Tiles drawer does: tiles (1,1)
        // to (2,2) stamp as a 2x2 in the bar's row, and the sheet keeps the lasso as its ring.
        var from = sheet.TranslatePoint(new Point(1 * 8 * sheet.Zoom + 2, 1 * 8 * sheet.Zoom + 2), w)!.Value;
        var to = sheet.TranslatePoint(new Point(2 * 8 * sheet.Zoom + 2, 2 * 8 * sheet.Zoom + 2), w)!.Value;
        w.MouseDown(from, MouseButton.Left); w.MouseMove(to, RawInputModifiers.LeftMouseButton); w.MouseUp(to, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((1, 1, 2, 2), sheet.Selection);
        Assert.Null(sheet.Selected);
        var at2 = view.TranslatePoint(new Point(30 * 8 * view.Zoom + 2, 30 * 8 * view.Zoom + 2), w)!.Value;
        w.MouseDown(at2, MouseButton.Right); w.MouseUp(at2, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0x11 | 5 << 10, map.At(30, 30));
        Assert.Equal(0x12 | 5 << 10, map.At(31, 30));
        Assert.Equal(0x21 | 5 << 10, map.At(30, 31));
        Assert.Equal(0x22 | 5 << 10, map.At(31, 31));
        Assert.Contains("2x2 block", w.GetControl<TextBlock>("OwNote").Text);

        // Dragging a lasso LIFTS the block: it floats where the lasso is, its old place shows the
        // fill, and nothing is written until the lasso is dropped elsewhere — then both land as
        // one undo entry. Passing a block over tiles must not eat them on the way.
        Point Cell(int cx, int cy) => view.TranslatePoint(new Point(cx * 8 * view.Zoom + 3, cy * 8 * view.Zoom + 3), w)!.Value;
        w.MouseDown(Cell(30, 30), MouseButton.Left); w.MouseMove(Cell(31, 31), RawInputModifiers.LeftMouseButton); w.MouseUp(Cell(31, 31), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((30, 30, 2, 2), view.Selection);
        int fill = map.At(0, 0), under = map.At(40, 40), depth2 = map.UndoDepth;
        // Grab the block by its middle (its corners are resize grips) and carry it ten cells.
        Point Mid(int cx, int cy) => view.TranslatePoint(new Point((cx + 1) * 8 * view.Zoom, (cy + 1) * 8 * view.Zoom), w)!.Value;
        w.MouseDown(Mid(30, 30), MouseButton.Left); w.MouseMove(Mid(40, 40), RawInputModifiers.LeftMouseButton); w.MouseUp(Mid(40, 40), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((40, 40, 2, 2), view.Selection);
        Assert.Equal(under, map.At(40, 40));                 // not written yet: it floats
        Assert.Equal(0x11 | 5 << 10, map.At(30, 30));
        Assert.Equal(depth2, map.UndoDepth);
        Assert.Equal(session.Overworld!.TilePixels(0x11 | 5 << 10, 0), view.CellPixels!(40 * Services.EditorSession.Ow8Cols + 40));   // but it is drawn there
        Assert.Equal(session.Overworld!.TilePixels(fill, 0), view.CellPixels!(30 * Services.EditorSession.Ow8Cols + 30));               // over a hole of fill

        // The drag preview's hole: fill where the block is being lifted from, but under a block
        // already floating it shows the map — nothing was written there, so a drag back must not
        // look as if it had cleared the spot.
        Assert.Equal(session.Overworld!.TilePixels(fill, 0), view.HolePixels!(30, 30));
        Assert.Equal(session.Overworld!.TilePixels(under, 0), view.HolePixels!(40, 40));

        // A click on the carried block, without moving, leaves it selected and still floating:
        // it is not a "place", and it must not collapse the lasso to the one cell under the pointer.
        w.MouseDown(Mid(40, 40), MouseButton.Left); w.MouseUp(Mid(40, 40), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((40, 40, 2, 2), view.Selection);
        Assert.Equal(under, map.At(40, 40));

        // Carried on a second time: the first landing spot shows the map again, the float draws
        // at the new one, still nothing written. A zoom (a full recompose) changes none of that.
        w.MouseDown(Mid(40, 40), MouseButton.Left); w.MouseMove(Mid(50, 50), RawInputModifiers.LeftMouseButton); w.MouseUp(Mid(50, 50), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((50, 50, 2, 2), view.Selection);
        Assert.Equal(under, map.At(40, 40));
        Assert.Equal(session.Overworld!.TilePixels(under, 0), view.CellPixels!(40 * Services.EditorSession.Ow8Cols + 40));
        Assert.Equal(session.Overworld!.TilePixels(0x11 | 5 << 10, 0), view.CellPixels!(50 * Services.EditorSession.Ow8Cols + 50));
        Assert.Equal(session.Overworld!.TilePixels(fill, 0), view.CellPixels!(30 * Services.EditorSession.Ow8Cols + 30));
        w.GetControl<Slider>("ZoomSlider").Value -= 50;      // out, so every cell below stays inside the window
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(session.Overworld!.TilePixels(0x11 | 5 << 10, 0), view.CellPixels!(50 * Services.EditorSession.Ow8Cols + 50));
        Assert.Equal(depth2, map.UndoDepth);

        w.MouseDown(Cell(10, 10), MouseButton.Left); w.MouseUp(Cell(10, 10), MouseButton.Left);   // a lasso elsewhere drops it
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0x11 | 5 << 10, map.At(50, 50));
        Assert.Equal(0x22 | 5 << 10, map.At(51, 51));
        Assert.Equal(under, map.At(40, 40));                 // the way station was never written
        Assert.Equal(fill, map.At(30, 30));
        Assert.Equal(depth2 + 1, map.UndoDepth);
        Assert.True(map.Undo());
        Assert.Equal(0x11 | 5 << 10, map.At(30, 30));
        Assert.True(map.Redo());

        // Painting with a float up lands the float, drops the lasso, and paints the DRAWER's brush
        // under the pointer — never a copy of the floating block, which is what a lasso used to
        // paste and what made the moved tiles seem to come back.
        w.MouseDown(Cell(50, 50), MouseButton.Left); w.MouseMove(Cell(51, 51), RawInputModifiers.LeftMouseButton); w.MouseUp(Cell(51, 51), MouseButton.Left);
        w.MouseDown(Mid(50, 50), MouseButton.Left); w.MouseMove(Mid(20, 50), RawInputModifiers.LeftMouseButton); w.MouseUp(Mid(20, 50), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((20, 50, 2, 2), view.Selection);
        Assert.Equal(0x11 | 5 << 10, map.At(50, 50));         // floating: still on the map at 50
        int was55 = map.At(5, 5);
        w.MouseDown(Cell(5, 5), MouseButton.Right); w.MouseUp(Cell(5, 5), MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0x11 | 5 << 10, map.At(20, 50));         // landed where it floated
        Assert.Equal(fill, map.At(50, 50));                   // its hole is fill
        Assert.Equal(0x11 | 5 << 10, map.At(5, 5));           // the armed 2x2 sheet block, not a copy of the lasso
        Assert.Equal(0x22 | 5 << 10, map.At(6, 6));
        Assert.Null(view.Selection);
        Assert.NotEqual(was55, map.At(5, 5));
    }

    /// <summary>A layer 1 write that cannot keep its high bytes changes nothing: the low bytes
    /// must not land without them, or the built map draws with the wrong tiles.</summary>
    /// <summary>On the Paths &amp; Levels tab a lasso has no grips: a press anywhere inside it,
    /// edges included, moves the tiles, and nothing grows the lasso — a tile is a tile.</summary>
    [AvaloniaFact]
    public void a_layer_1_lasso_moves_from_its_edge_and_has_no_grips()
    {
        if (PreppedRom.Fork() is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        Program.RomPath = p;
        var w = new MainWindow();
        w.Show();
        Dispatcher.UIThread.RunJobs();
        w.GetControl<ToggleButton>("ModeOverworld").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        w.GetControl<TabStrip>("OwTabs").SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        var view = w.GetControl<TilemapView>("OwView");
        Assert.False(view.Resizable);
        view.BeginSelection(20, 20);                          // one 16x16 tile: cells (20,20)-(21,21)
        view.Release();
        Assert.Equal((20, 20, 2, 2), view.Selection);
        var edge = new Point(20 * 8 * view.Zoom + 1, 20 * 8 * view.Zoom + 1);      // its top-left corner, a grip on the Tiles tab
        Assert.Equal(TilemapView.Grab.Move, view.GrabAt(edge));
        var outside = new Point(30 * 8 * view.Zoom + 1, 30 * 8 * view.Zoom + 1);
        Assert.Equal(TilemapView.Grab.Lasso, view.GrabAt(outside));

        // A click inside the lasso that never moves re-anchors it and is OVER: the pointer is up,
        // so moving the bare pointer afterwards must not go on extending it.
        var inside = new Point(21 * 8 * view.Zoom, 21 * 8 * view.Zoom);
        view.PressAt(inside);
        view.Release();
        Assert.False(view.Dragging);
        var settled = view.Selection;
        view.MoveTo(outside);
        Assert.Equal(settled, view.Selection);

        w.GetControl<TabStrip>("OwTabs").SelectedIndex = 0;   // the land's lasso keeps its grips
        Dispatcher.UIThread.RunJobs();
        Assert.True(view.Resizable);
    }

    /// <summary>The layer 2 brush's palette row lives under the drawer's sheet, with every colour
    /// of the row on show; picking a row recolours the sheet and what the brush stamps, and
    /// nothing already on the map.</summary>
    [AvaloniaFact]
    public void the_tiles_drawer_footer_shows_the_brush_palette_row()
    {
        if (PreppedRom.Fork() is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        Program.RomPath = p;
        var w = new MainWindow();
        w.Show();
        Dispatcher.UIThread.RunJobs();
        w.GetControl<ToggleButton>("ModeOverworld").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var session = (Services.EditorSession)typeof(MainWindow)
            .GetField("session", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;
        var pal = session.Overworld!.PaletteOf(0);
        var footer = w.GetControl<Border>("OwPaletteFooter");
        var colors = w.GetControl<PaletteGridView>("OwColors");
        var row = w.GetControl<ComboBox>("OwPalRow");
        Assert.True(footer.IsVisible);
        Assert.Equal(4, row.SelectedIndex);
        Assert.Equal(pal.Rgba[4 * 16 + 1], colors.Colors[1]);
        Assert.Equal(pal.Rgba[4 * 16 + 15], colors.Colors[15]);

        int before = session.OwMap!.At(3, 3);
        row.SelectedIndex = 6;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(pal.Rgba[6 * 16 + 7], colors.Colors[7]);
        Assert.Equal(before, session.OwMap.At(3, 3));                    // the map's own tiles keep their row

        w.GetControl<TabStrip>("OwTabs").SelectedIndex = 1;               // layer 1 has no palette row
        Dispatcher.UIThread.RunJobs();
        Assert.False(footer.IsVisible);
    }

    /// <summary>X and Y, and the bar's two buttons, turn the SELECTED land: the block's layout
    /// reverses and every word's flip bit turns, as one undo. The brush is not what flips.</summary>
    [AvaloniaFact]
    public void x_and_y_turn_the_selected_land_as_one_edit()
    {
        if (PreppedRom.Fork() is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        Program.RomPath = p;
        var w = new MainWindow();
        w.Show();
        Dispatcher.UIThread.RunJobs();
        w.GetControl<ToggleButton>("ModeOverworld").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var session = (Services.EditorSession)typeof(MainWindow)
            .GetField("session", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;
        var map = session.OwMap!;
        var view = w.GetControl<TilemapView>("OwView");
        map.Stamp(10, 10, 0x1401); map.Stamp(11, 10, 0x1402);          // a 2x1 block: two different tiles, row 5
        map.Stamp(10, 11, 0x1403); map.Stamp(11, 11, 0x1404);
        Assert.True(map.EndStroke());
        view.BeginSelection(10, 10); view.ExtendSelection(11, 11); view.Release();
        Assert.Equal((10, 10, 2, 2), view.Selection);
        int depth = map.UndoDepth;

        w.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.X, Source = w });
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0x1402 | 0x4000, map.At(10, 10));                 // columns swapped, X bit on
        Assert.Equal(0x1401 | 0x4000, map.At(11, 10));
        Assert.Equal(0x1404 | 0x4000, map.At(10, 11));
        Assert.Equal(depth + 1, map.UndoDepth);
        Assert.Equal((10, 10, 2, 2), view.Selection);                   // still selected

        w.GetControl<Button>("OwFlipY").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0x1404 | 0x4000 | 0x8000, map.At(10, 10));        // rows swapped, Y bit on
        Assert.Equal(0x1402 | 0x4000 | 0x8000, map.At(10, 11));
        Assert.Equal(depth + 2, map.UndoDepth);
    }

    /// <summary>Every level tile's path picture is the same whole octagon — a fill with an
    /// unbroken one-pixel black outline — green, or the blue Lunar Magic gives a level in water;
    /// the stop tiles are that octagon with an X.</summary>
    [Fact]
    public void every_level_tile_wears_the_same_whole_octagon()
    {
        var octagon = Overworld.PathGlyph(0x66)!;
        const uint black = 0xFF000000u, green = 0xFF00FF00u, blue = 0xFFFF0000u;
        // The ring: corners cut four pixels, a black pixel at every edge cell, green inside.
        int[] left = [4, 3, 2, 1, 0, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4];
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                uint px = octagon[y * 16 + x];
                bool outside = x < left[y] || x > 15 - left[y];
                bool edge = !outside && (y is 0 or 15 || x == left[y] || x == 15 - left[y] || (y is 1 or 14 && x is 3 or 12) || (y is 2 or 13 && x is 2 or 13) || (y is 3 or 12 && x is 1 or 14));
                Assert.Equal(outside ? 0u : edge ? black : green, px);
            }
        for (int t = 0x56; t <= 0x86; t++)
        {
            var g = Overworld.PathGlyph(t)!;
            uint fill = g[1 * 16 + 8];                                    // its own colour, green or blue, clear of a stop tile's X
            Assert.True(fill is green or blue, $"tile {t:X2} fill {fill:X8}");
            for (int i = 0; i < 256; i++)
                Assert.True(g[i] == (octagon[i] == green ? fill : octagon[i]) || (t >= 0x83 && octagon[i] == green && g[i] == black),
                            $"tile {t:X2} pixel {i}");
            if (t >= 0x83) Assert.Contains(Enumerable.Range(0, 256), i => octagon[i] == green && g[i] == black);   // its X
        }
        // The four tiles Mario can stand on but not enter wear ONE X, filled, corner to corner.
        var cross = Overworld.PathGlyph(0x83)!;
        for (int t = 0x84; t <= 0x86; t++) Assert.Equal(cross, Overworld.PathGlyph(t));
        for (int y = 6; y <= 9; y++)
            for (int x = 6; x <= 9; x++) Assert.Equal(black, cross[y * 16 + x]);   // solid through the middle
        Assert.Equal(black, cross[3 * 16 + 3]);                                    // and out to the corners
        Assert.Equal(black, cross[12 * 16 + 12]);
        Assert.Equal(black, cross[3 * 16 + 12]);
        Assert.Equal(black, cross[12 * 16 + 3]);
        Assert.Equal(blue, Overworld.PathGlyph(0x6A)![1 * 16 + 8]);      // LM's blue for a level in water

        // The straight ladders' rungs are whole black bars: the capture had holes in two of them.
        foreach (int t in new[] { 0x3F, 0x40 })
            for (int y = 0; y < 16; y += 2)
                for (int x = 4; x < 12; x++) Assert.Equal(black, Overworld.PathGlyph(t)![y * 16 + x]);

        // And no picture has a hole in its outline: every coloured pixel meets an outline pixel or
        // another coloured one, never transparency, on all four sides.
        for (int t = 0; t <= 0x86; t++)
        {
            if (Overworld.PathGlyph(t) is not { } g) continue;
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++)
                {
                    if (g[y * 16 + x] is 0 or black) continue;
                    foreach (var (dx, dy) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
                    {
                        int nx = x + dx, ny = y + dy;
                        if (nx is < 0 or > 15 || ny is < 0 or > 15) continue;
                        Assert.True(g[ny * 16 + nx] != 0, $"tile {t:X2}: colour at ({x},{y}) meets a hole at ({nx},{ny})");
                    }
                }
        }
    }

    /// <summary>A hidden level tile draws as the level it will be revealed as, at half opacity —
    /// Lunar Magic's "Future Layer 1 Tiles" — on the map and in the drawer alike.</summary>
    [Fact]
    public void a_hidden_level_tile_shows_its_future_self_translucent()
    {
        if (Open() is not { } ow) { log.WriteLine("SKIP: no ROM"); return; }
        Assert.Equal(0x66, ow.RevealedTile(0x6E));                       // the reveal list's first pair
        Assert.Equal(0x23, ow.RevealedTile(0x54));                       // and its last
        Assert.Equal(-1, ow.RevealedTile(0x66));                         // a level tile is already itself
        var future = ow.Map16Pixels(0x66, 0);
        var art = ow.Layer1Art(0x6E, 0);
        int ghost = 0;
        for (int i = 0; i < 256; i++)
            if (future[i] != 0 && ow.Map16Pixels(0x6E, 0)[i] == 0)
            {
                Assert.Equal(0x80u, art[i] >> 24);                       // the ghost is half there
                Assert.Equal((future[i] >> 1) & 0x7F7F7F, art[i] & 0xFFFFFF);   // in the level tile's colours, premultiplied
                ghost++;
            }
        Assert.True(ghost > 0, "the revealed tile has art the hidden one lacks");
        Assert.Equal(ow.Map16Pixels(0x66, 0), ow.Layer1Art(0x66, 0));   // an ordinary tile is just its art
    }

    [Fact]
    public void a_refused_layer_1_write_leaves_the_rom_untouched()
    {
        if (PreppedRom.Fork() is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        var rom = Rom.Load(p);
        var before = (byte[])rom.Data.Clone();
        var words = new Overworld(rom).Layer1.ToArray();
        words[Overworld.Layer1Index(3, 3, false)] = 0x1FF;          // page 1: needs LM's table, which vanilla lacks
        words[Overworld.Layer1Index(4, 3, false)] = 0x56;
        Assert.NotNull(Overworld.WriteLayer1(rom, words));
        Assert.Equal(before, rom.Data);
        words[Overworld.Layer1Index(3, 3, false)] = 0x57;           // all page 0: writes in place
        Assert.Null(Overworld.WriteLayer1(rom, words));
        Assert.Equal(0x57, rom.Data[rom.FileOffset(Overworld.Layer1Tilemap) + Overworld.Layer1Index(3, 3, false)]);
    }

    [AvaloniaFact]
    public void the_graphics_drawer_lists_the_overworlds_files()
    {
        if (PreppedRom.Path is not { } p) { log.WriteLine("SKIP: no ROM"); return; }
        Program.RomPath = p;
        var w = new MainWindow();
        w.Show();
        Dispatcher.UIThread.RunJobs();
        w.GetControl<ToggleButton>("ModeGfx").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        var texts = w.GetControl<StackPanel>("GfxBins").GetLogicalDescendants().OfType<TextBlock>()
                     .Select(t => t.Text).ToList();
        Assert.Contains("Overworld", texts);
        // Vanilla's overworld rows: FG GFX1C 1D 08 1E, sprites GFX10 0F 1C 1D — the group is
        // the eight bins after the heading, named as Lunar Magic's Submap GFX dialog names them.
        int at = texts.IndexOf("Overworld");
        var after = texts.Skip(at).ToList();
        foreach (string name in new[] { "[FG1]", "[FG2]", "[FG3]", "[FG4]", "[SP1]", "[SP2]", "[SP3]", "[SP4]" })
            Assert.Contains(name, after);

        // An overworld FG bin draws a layer, so its palette rows are the layers': 0-7. An SP bin
        // draws sprites, whose rows are 8-F.
        var bins = w.GetControl<StackPanel>("GfxBins");
        var rows = w.GetControl<ComboBox>("GfxPalRow");
        int[] RowsOf(string bin)
        {
            var label = bins.GetLogicalDescendants().OfType<TextBlock>().Last(t => t.Text == bin);
            var card = label.GetLogicalAncestors().OfType<Control>().First(c => c.Parent == bins);
            card.BringIntoView();
            Dispatcher.UIThread.RunJobs();
            var click = card.TranslatePoint(new Point(4, 4), w)!.Value;
            w.MouseDown(click, MouseButton.Left);
            w.MouseUp(click, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            return [.. rows.Items.Cast<int>()];
        }
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7], RowsOf("[FG1]"));
        Assert.Equal([8, 9, 10, 11, 12, 13, 14, 15], RowsOf("[SP1]"));
    }
}
