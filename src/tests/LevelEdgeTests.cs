using PipeDream.Tests;
using Xunit;

namespace PipeDream.Ui.Tests;

/// <summary>
/// Where an object edit may land: the right cell of a vertical level, and never past the last
/// column. Everything is read back from the tracked render, which is the game's own loader.
/// </summary>
public class LevelEdgeTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "pdedge-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose() { try { Directory.Delete(dir, recursive: true); } catch { } }

    /// <summary>A vanilla vertical level with a background image.</summary>
    private const int Vertical = 0x0C2;

    private EditorSession Open(int level)
    {
        var s = new EditorSession();
        Assert.True(s.NewProject(dir, TestRom.RealRomPath), s.Status);
        s.ShowLevel(level);
        return s;
    }

    /// <summary>$105 at LM's height 0x17: 149 rows, and only six columns of screens — 96 cells.</summary>
    private EditorSession OpenTall()
    {
        var s = Open(0x105);
        Assert.True(s.ApplyProperties(s.Header!.Value with { Screens = 6 }, s.MainEntrance!.Value with { HeightIndex = 0x17 }), s.Status);
        Assert.Equal((96, 149), (s.Scene!.Grid.Width, s.Scene.Grid.Height));
        return s;
    }

    private static (int X, int Y, int W, int H) Box(LevelEdit edit) => edit.BBox(edit.Objects.Count - 1)!.Value;

    /// <summary>The loader swaps an object's axes in a vertical level, as it does a sprite's.</summary>
    [RealRomFact]
    public void a_vertical_levels_own_objects_are_drawn_at_their_cell()
    {
        var edit = Open(Vertical).Edit!;
        int seen = 0;
        for (int i = 0; i < edit.Objects.Count; i++)
            if (edit.BBox(i) is { } b) { Assert.Equal(edit.Objects[i].Cell(vertical: true), (b.X, b.Y)); seen++; }
        Assert.True(seen > 20);
    }

    [RealRomFact]
    public void a_vertical_level_is_edited_where_the_pointer_is()
    {
        var s = Open(Vertical);
        var edit = s.Edit!;
        foreach (var (x, y) in new[] { (3, 20), (21, 100), (18, 440) })
        {
            Assert.True(edit.Paint(x, y, 0x130));
            edit.EndStroke();
            Assert.Equal((x, y, 1, 1), Box(edit));
        }

        for (int y = 14; y < 18; y++)                                     // over both seams: column 16 and row 16
            for (int x = 14; x < 18; x++) Assert.True(edit.Paint(x, y, 0x130));
        edit.EndStroke();
        for (int y = 14; y < 18; y++)
            for (int x = 14; x < 18; x++) Assert.Equal(0x130, s.Scene!.Grid.Get(x, y));

        Assert.True(edit.PlaceObject(1, 20, 101));                        // 3x3, on the seventh screen
        Assert.Equal((20, 101, 3, 3), Box(edit));

        int last = edit.Objects.Count - 1;
        edit.Selection.Clear();
        edit.Selection.Add(last);
        Assert.True(edit.MoveSelected(-18, 32));
        Assert.Equal((2, 133, 3, 3), Box(edit));

        Assert.True(edit.Resize(last, 2 | 8, 2, 4));
        Assert.Equal((2, 133, 5, 7), Box(edit));

        Assert.True(edit.DuplicateSelected(17, 49));
        Assert.Equal((17, 49, 5, 7), Box(edit));

        s.Save();                                                         // and the file keeps it there
        var again = new EditorSession();
        Assert.True(again.OpenProject(s.Project!.FilePath), again.Status);
        again.ShowLevel(Vertical);
        Assert.Equal((17, 49, 5, 7), Box(again.Edit!));
    }

    /// <summary>In a tall level the columns fill the tilemap, so a tile past the last one is a write into
    /// other RAM. Every way of putting an object there has to stop short.</summary>
    [RealRomFact]
    public void no_edit_leaves_an_object_over_the_last_column()
    {
        var edit = OpenTall().Edit!;
        Assert.True(edit.PlaceObject(1, 95, 40));
        Assert.Equal((93, 40, 3, 3), Box(edit));
        int last = edit.Objects.Count - 1;
        edit.Selection.Clear();
        edit.Selection.Add(last);

        Assert.True(edit.MoveSelected(-10, 0));
        Assert.True(edit.MoveSelected(50, 0));
        Assert.Equal((93, 40, 3, 3), Box(edit));
        Assert.False(edit.Resize(last, 2, 5, 0));                         // already against the edge

        Assert.True(edit.DuplicateSelected(95, 60));
        Assert.Equal((93, 60, 3, 3), Box(edit));

        // The right-rising slopes draw wider than the size they declare.
        foreach (int slope in new[] { 0x12, 0x3A })
            foreach (int x in new[] { 80, 90, 95 })
            {
                Assert.True(edit.PlaceObject(slope, x, 70));
                int at = edit.Objects.Count - 1;
                edit.Resize(at, 2, 15, 0);
                var o = edit.Objects[at];
                var reach = ObjectEngine.SoloReach(PreppedVanilla, LevelParser.Parse(PreppedVanilla, 0x105), o.Number, o.Byte3)!.Value;
                Assert.InRange(o.AbsoluteX + reach.W, 1, 96);
            }
    }

    /// <summary>An object may be left hanging over when the level is made taller, but not copied so; and one wider
    /// than the whole layer has nowhere to go.</summary>
    [RealRomFact]
    public void an_object_that_already_hangs_over_is_not_copied_over_the_edge()
    {
        var s = Open(0x105);
        Assert.True(s.Edit!.PlaceObject(1, 94, 10));
        Assert.True(s.ApplyProperties(s.Header!.Value with { Screens = 6 }, s.MainEntrance!.Value with { HeightIndex = 0x17 }), s.Status);
        var edit = s.Edit!;
        int over = Enumerable.Range(0, edit.Objects.Count).Last(i => edit.Objects[i].Cell(false) == (94, 10));
        edit.Selection.Add(over);
        Assert.True(edit.MoveSelected(0, 3));
        Assert.Equal((94, 13), edit.Objects[over].Cell(false));
        Assert.True(edit.DuplicateSelected(95, 60));
        Assert.Equal((93, 60, 3, 3), Box(edit));
        Assert.True(edit.Resize(over, 1, 2, 0));                           // shrunk from the left: the last column, not past it
        Assert.Equal((95, 13), edit.Objects[over].Cell(false));

        int tallest = Enumerable.Range(0, 32).First(i => PreppedVanilla.ReadValue(PreppedVanilla.LmLevelHeightTable + 0x200 + i * 2, 2) == 0x3800);
        Assert.True(s.ApplyProperties(s.Header!.Value with { Screens = 1 }, s.MainEntrance!.Value with { HeightIndex = tallest }), s.Status);
        Assert.Equal(16, s.Scene!.Grid.Width);
        Assert.False(s.Edit!.PlaceObject(0x21, 5, 10));                    // the long ledge: 35 wide at the catalog's size
    }

    [RealRomFact]
    public void a_resize_never_leaves_a_tall_level() => ResizesStayInside(OpenTall(), vertical: false);

    [RealRomFact]
    public void a_resize_never_leaves_a_vertical_level() => ResizesStayInside(Open(Vertical), vertical: true);

    /// <summary>Every edge, dragged any way, near the far corner of a tall level and of a vertical one: the object stays
    /// inside, and an edge that was not dragged does not move.</summary>
    private static void ResizesStayInside(EditorSession s, bool vertical)
    {
        var (cols, rows) = (s.Scene!.Grid.Width, s.Scene.Grid.Height);
        var reach = new Dictionary<(int, int), (int W, int H)>();
        (int W, int H) Reach(LevelObject o)
            => reach.TryGetValue((o.Number, o.Byte3), out var r) ? r
             : reach[(o.Number, o.Byte3)] = ObjectEngine.SoloReach(s.Rom!, s.Scene!.Level, o.Number, o.Byte3)!.Value;

        var rnd = new Random(1);
        int changed = 0;
        for (int n = 0; n < 200; n++)
        {
            int num = new[] { 0x01, 0x07, 0x0F, 0x12, 0x13, 0x14, 0x3A, 0x3B, 0x3F }[rnd.Next(9)];
            var o = new LevelObject(false, num, 0, 0, 0, rnd.Next(1, 5) << 4 | rnd.Next(1, 5), -1);
            var r = Reach(o);
            if (r.W > cols || r.H > rows) continue;
            o = o.AtCell(cols - r.W - rnd.Next(3), rows - r.H - rnd.Next(3), vertical);
            var (x, y) = o.Cell(vertical);

            var edit = new LevelEdit(s.Rom!, s.Scene, [o]);
            int edges = new[] { 1, 2, 4, 8, 5, 6, 9, 10 }[rnd.Next(8)], dx = rnd.Next(-9, 10), dy = rnd.Next(-9, 10);
            if (!edit.Resize(0, edges, dx, dy)) continue;
            changed++;
            var to = edit.Objects[0];
            var (tx, ty) = to.Cell(vertical);
            string what = $"object {num:X2} size {o.Byte3:X2} at {x},{y}, edges {edges} by {dx},{dy}: size {to.Byte3:X2} at {tx},{ty}";
            Assert.True(tx >= 0 && tx + Reach(to).W <= cols, what);
            Assert.True(ty >= 0 && (vertical ? ty + Reach(to).H : ty + 1) <= rows, what);
            Assert.True((edges & 1) != 0 || tx == x, what);
            Assert.True((edges & 4) != 0 || ty == y, what);
            Assert.True(to.Byte3 != o.Byte3, what);                         // a resize, not a slide
        }
        Assert.True(changed > 80, $"only {changed} resizes did anything");
    }

    /// <summary>$105 has objects on nineteen screens. The project keeps the ones a taller level has no screens
    /// for, so giving the height back brings them back, but neither the editor nor the ROM draws them.</summary>
    [RealRomFact]
    public void objects_past_a_tall_levels_last_screen_are_kept_but_not_drawn()
    {
        var s = OpenTall();
        Assert.Contains(s.Edit!.Objects, o => o.Screen > 6 && !o.IsScreenExit);
        Assert.Contains("past the last of the 6 screens", s.Build());
        var built = Rom.Load(Path.Combine(dir, "build", s.Project!.Name + ".smc"));
        var objs = LevelParser.Parse(built, 0x105).Objects;
        Assert.True(objs.Count > 10);
        Assert.DoesNotContain(objs, o => o.Screen >= 6 && !o.IsScreenExit && !o.IsLmSecondaryExit && !o.IsScreenJump);
    }

    private static readonly Rom PreppedVanilla = Rom.Load(PreppedRom.Path!);

    [RealRomFact]
    public void a_left_or_top_edge_dragged_out_of_the_level_leaves_the_far_edge()
    {
        var edit = OpenTall().Edit!;
        Assert.True(edit.PlaceObject(1, 1, 2));
        int at = edit.Objects.Count - 1;
        Assert.True(edit.Resize(at, 1 | 4, -9, -9));
        Assert.Equal((0, 0, 4, 5), Box(edit));                            // columns 1-3 and rows 2-4, grown to the corner
    }

    /// <summary>A diagonal ledge's size is not its rows (35 at the catalog's size, which draws six), so holding
    /// it to the rows below shrank it.</summary>
    [RealRomFact]
    public void dragging_an_edge_outwards_never_shrinks_the_object()
    {
        var edit = Open(0x105).Edit!;
        foreach (var (num, y, edges) in new[] { (0x3A, 10, 8), (0x3A, 10, 2), (0x01, 25, 2) })
        {
            Assert.True(edit.PlaceObject(num, 40, y));
            int at = edit.Objects.Count - 1;
            edit.Resize(at, edges, 1, 1);
            var (was, now) = (0x22, edit.Objects[at].Byte3);
            Assert.True((now & 0x0F) >= (was & 0x0F) && now >> 4 >= was >> 4, $"object {num:X2}, edge {edges}: {was:X2} became {now:X2}");
        }
    }

    /// <summary>Layer 2 is half as wide as the canvas it is edited on: past it there is nowhere to put anything.</summary>
    [RealRomFact]
    public void layer_2_takes_nothing_past_its_own_width()
    {
        var s = Open(0x105);
        s.SetLayer2ObjectMode(true);
        s.SetEditLayer(1);
        var edit = s.Edit!;
        int cols = s.Scene!.Layer2!.Width, had = edit.Objects.Count;
        Assert.False(edit.PlaceObject(1, cols, 10));
        Assert.Equal(had, edit.Objects.Count);
        Assert.True(edit.PlaceObject(1, cols - 1, 10));
        Assert.Equal((cols - 3, 10, 3, 3), Box(edit));
        edit.Selection.Add(edit.Objects.Count - 1);
        Assert.False(edit.DuplicateSelected(cols + 4, 10));
    }

    [RealRomFact]
    public void the_level_never_outgrows_its_tilemap()
    {
        var s = OpenTall();
        var (header, entry) = (s.Header!.Value, s.MainEntrance!.Value);

        s.ApplyHeader(header with { Screens = 20 });
        Assert.Equal(6, s.Header!.Value.Screens);
        s.RevertHeader();                                                 // the ROM's own has more screens than fit
        Assert.Equal(6, s.Header!.Value.Screens);
        Assert.True(s.HasHeaderOverride);
        Assert.False(s.ApplyProperties(header with { Screens = 7 }, entry with { HeightIndex = 0x18 }));
        Assert.Equal(entry, s.MainEntrance);

        // Together, each way round: more screens with the height given back, then fewer with it raised again.
        Assert.True(s.ApplyProperties(header with { Screens = 20 }, entry with { HeightIndex = 0 }), s.Status);
        Assert.Equal((20, 0), (s.Header!.Value.Screens, s.MainEntrance!.Value.HeightIndex));
        Assert.True(s.ApplyProperties(header, entry), s.Status);
        Assert.Equal((6, 0x17), (s.Header!.Value.Screens, s.MainEntrance!.Value.HeightIndex));

        s.ApplyEntry(entry with { HeightIndex = 0 });
        s.RevertHeader();
        Assert.False(s.HasHeaderOverride);
        s.ApplyEntry(entry);                                              // too tall for the ROM's own screens
        Assert.Equal(0, s.MainEntrance!.Value.HeightIndex);
    }

    /// <summary>A vertical level's screens are 0x200 bytes, so it has 28 of them where a horizontal one has 32.</summary>
    [RealRomFact]
    public void a_vertical_level_has_28_screens()
    {
        var s = Open(Vertical);
        int had = s.Header!.Value.Screens;
        s.ApplyHeader(s.Header.Value with { Screens = 29 });
        Assert.Equal(had, s.Header!.Value.Screens);
        s.ApplyHeader(s.Header.Value with { Screens = 28 });
        Assert.Equal(28, s.Header!.Value.Screens);
    }

    /// <summary>Hidden sprites are still kept for hit-testing, and every partial redraw used to draw them again.</summary>
    [RealRomFact]
    public void hidden_sprites_stay_hidden_through_an_edit()
    {
        var s = Open(0x105);
        s.ShowSprites = false;
        PaintingAndUndoingLeavesThePicture(s);
        RecolouringMatchesARebuild(s);
    }

    /// <summary>$009 draws a layer 3 (see BackgroundEditTests). A partial redraw has to leave the picture a
    /// full one would.</summary>
    [RealRomFact]
    public void layer_3_stays_through_a_recolour_and_a_painted_cell()
    {
        var s = Open(0x009);
        Assert.True(s.PreviewLayer3);
        PaintingAndUndoingLeavesThePicture(s);
        RecolouringMatchesARebuild(s);
    }

    /// <summary>$002 has a background image as well: a definition edit recomposes the whole level from it.</summary>
    [RealRomFact]
    public void layer_3_stays_through_a_background_definition_edit()
    {
        var s = Open(0x002);
        s.ShowSprites = false;
        Assert.NotNull(s.Scene!.BgImage);
        var shown = (uint[])s.Phases[0]!.Clone();
        Assert.True(s.SetPreviewLayer3(false));
        Assert.False(shown.AsSpan().SequenceEqual(s.Phases[0]));          // it does draw one
        Assert.True(s.SetPreviewLayer3(true));
        s.Scene!.RecomposeTiles(PreppedVanilla, 0x002, [Map16.BgTileBase], null);
        Assert.True(shown.AsSpan().SequenceEqual(s.Phases[0]));
    }

    /// <summary>Against the picture as it was, not a rebuilt one: a rebuild redraws edited cells the same way a
    /// paint does, so it would share the fault.</summary>
    private static void PaintingAndUndoingLeavesThePicture(EditorSession s)
    {
        var before = (uint[])s.Phases[0]!.Clone();
        for (int y = 2; y < 27; y += 3)
            for (int x = 0; x < 32; x++) s.Edit!.Paint(x, y, 0x130);
        s.RefreshPixels();
        s.Edit!.EndStroke();
        Assert.False(before.AsSpan().SequenceEqual(s.Phases[0]));
        s.Edit.Undo();
        s.RefreshPixels();
        Assert.True(before.AsSpan().SequenceEqual(s.Phases[0]), "painting and undoing changed the picture");
    }

    private static void RecolouringMatchesARebuild(EditorSession s)
    {
        Assert.True(s.SetPaletteColor(0x43, 0x1234));
        var now = (uint[])s.Phases[0]!.Clone();
        s.RecomposeScene();
        Assert.True(now.AsSpan().SequenceEqual(s.Phases[0]), "a recolour is not what a rebuild draws");
    }
}
