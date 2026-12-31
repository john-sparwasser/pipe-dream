namespace PipeDream;

// The debug CLI toolbox: flag dispatch + every handler, so Main knows nothing about
// debug commands. One-shot inspection / reverse-engineering commands; no GUI.
static class DebugCommands
{
    // Flag → handler; every handler gets (args, index-of-its-flag) and returns an exit
    // code. Handlers with friendlier signatures are adapted inline.
    private static readonly (string Flag, Func<string[], int, int> Run)[] Commands =
    {
        ("--selfcheck",         (_, _) => SelfCheck()),
        ("--pulsarcheck",       (_, _) => PulsarCheck()),
        ("--asarcheck",         (_, _) => AsarCheck()),
        // --asarpatch <rom> <patch.asm> : apply a patch from disk with our Asar, in place, and print
        // every block it wrote (PC and SNES) — how a bundled patch's footprint is measured (reference/SA1_PORT.md).
        ("--asarpatch",         (a, i) => AsarPatch(a[i + 1], a[i + 2])),
        // --sa1prep <prepped.smc> <packdir> : apply the SA-1 Pack in <packdir> to a prepped base, in place,
        // then the prep's SA-1 form over it (RomPrep.ApplySa1) — the SA-1 build's first two steps, headless.
        ("--sa1prep",           (a, i) => Sa1Prep(a[i + 1], a[i + 2])),
        // --sa1audit <packdir> : which prep stamps the SA-1 form changes, and which raw stamps a remap
        // would change if they were code — the candidates for RomPrep.Sa1RawCode, to be read by hand.
        ("--sa1audit",          (a, i) => Sa1Audit(a[i + 1])),
        // --sa1lmforms [packdir] [oracle.smc] [exanim-oracle.smc] : regenerate LmSa1Forms.LevelSave,
        // .ExAnimSave and .OwExAnimSave from the oracles (defaults: ReferenceRoms.Sa1Pack / Sa1LevelSave /
        // Sa1ExAnimSave; the overworld one is always Sa1OwExAnimSave, the 4bpp one Sa1FourBppSave, the midway one Sa1MidwaySave), with every byte that breaks
        // their rules listed after them.
        ("--sa1lmforms",        (a, i) => Sa1LmForms(a.Length > i + 1 ? a[i + 1] : ReferenceRoms.Sa1Pack,
                                                     a.Length > i + 2 ? a[i + 2] : ReferenceRoms.Sa1LevelSave,
                                                     a.Length > i + 3 ? a[i + 3] : ReferenceRoms.Sa1ExAnimSave)),
        // --fixtures [fixturesdir] : write every oracle ROM under .resources as a BPS patch against vanilla
        // into the repo's fixtures/ folder (Fixtures.Create) — what gets committed in a ROM's place.
        ("--fixtures",          (a, i) => MakeFixtures(a.Length > i + 1 ? a[i + 1] : Fixtures.Dir)),
        ("--newproject",        NewProject),
        ("--prep",              (a, i) => PrepRom(a[i + 1], a.Length > i + 2 ? int.Parse(a[i + 2]) : RomPrep.Version)),
        ("--buildproject",      BuildProject),
        ("--render",            RenderLevel),
        ("--writedm16",         WriteDm16),
        ("--dumpcell",          DumpCell),
        ("--markers",           DumpMarkers),
        ("--tallprobe",         TallProbe),
        ("--exits",             DumpExits),
        ("--entrances",         DumpEntrances),
        ("--mainentrance",      DumpMainEntrance),
        ("--gfxsheet",          GfxSheet),
        ("--blobsheet",         BlobSheet),
        ("--diff",              (a, i) => DiffRoms(a[i + 1], a[i + 2])),
        // --fixchecksum <rom> : rebalance a hand-patched probe ROM so Lunar Magic stops calling
        // it corrupt (reference/LUNAR_MAGIC.md) — the same pass every write through Rom does.
        ("--fixchecksum",       (a, i) => { var r = Rom.Load(a[i + 1]); RatsWriter.SaveAs(r, a[i + 1]); Console.WriteLine($"checksum fixed, sha256 {RomHash.HeaderlessSha256File(a[i + 1])}"); return 0; }),
        // --stampranges [version] : every byte the prep writes, for tools/lm/Test-RomRails.ps1.
        ("--stampranges",       (a, i) => { foreach (var (s, n) in RomPrep.StampedRanges(a.Length > i + 1 && int.TryParse(a[i + 1], out int v) ? v : RomPrep.Version)) Console.WriteLine($"{s:X6} {n}"); return 0; }),
        ("--globalexanim",      (a, i) => DumpGlobalExAnim(a[i + 1])),
        ("--exanimtypes",       (a, i) => ExAnimTypeOracle(a[i + 1])),
        // --exanimrun <rom> <levelHex> : run LM's engine on a level's list and print the DMA queue it emits.
        ("--exanimrun",         (a, i) => { foreach (var f in ExAnimation.ResolveGlobal(Rom.Load(a[i + 1]), 96, Convert.ToInt32(a[i + 2], 16)).Where(f => f.Ctrl != 0)) Console.WriteLine($"f{f.Frame,2} q{f.Slot}: dest ${f.DestTile << 4:X4} (tile {f.DestTile & 0x7FF:X3}{((f.DestTile & 0x800) != 0 ? ", two rows" : "")})  <- ${f.SrcSnes:X6}  {f.Ctrl:X} bytes"); return 0; }),
        // --prep10 <rom> <mask> : prep to v10 with only some v10 groups (bisect aid, see RomPrep.V10Groups).
        ("--prep10",            (a, i) => { RomPrep.V10Groups = int.Parse(a[i + 2]); return PrepRom(a[i + 1], 10); }),
        // --upgradebase <project.pdp> <vanilla.smc> : re-prep a project's base at the current version (File → Upgrade base, headless).
        ("--upgradebase",       (a, i) => { var p = Project.Open(a[i + 1]); var err = p.UpgradeBasePrep(a[i + 2]); Console.WriteLine(err ?? $"base upgraded to prep v{RomPrep.Version}"); return err is null ? 0 : 1; }),
        // --mml <song.mml> [base] : compile a song with our own compiler and print its bytes (hex) or its errors,
        // for diffing against AddmusicK's (reference/AMK_PORT.md). base defaults to AMK's song address, $238D.
        ("--mml",               (a, i) => CompileMml(a[i + 1], a.Length > i + 2 ? Convert.ToInt32(a[i + 2], 16) : 0x238D)),
        // --spcevents <song.spc> [seconds] : run an SPC snapshot and print each key-on with the voice registers it used
        // and the global DSP writes, for comparing engines (reference/AMK_PORT.md).
        ("--spcwav",            (a, i) => SpcWav(a[i + 1], double.Parse(a[i + 2]), a[i + 3])),
        ("--spcevents",         (a, i) => SpcEvents(a[i + 1], a.Length > i + 2 ? double.Parse(a[i + 2]) : 3)),
        // --spcwrites <song.spc> [seconds] : every DSP register write of a run, raw, in order.
        ("--spcwrites",         (a, i) => { var cpu = Spc700.FromSpc(SpcFile.Parse(File.ReadAllBytes(a[i + 1]))); cpu.Run((long)((a.Length > i + 2 ? double.Parse(a[i + 2]) : 1) * 1_024_000));
                                    foreach (var (c, r, v) in cpu.DspWrites!) Console.WriteLine($"{c,9} {r:X2}={v:X2}"); return 0; }),
        ("--pixitrace",         PixiTrace),
        ("--sprites",           DumpSprites),
        ("--tilepng",           TilePng),
        ("--lmspritemap16",     LmSpriteMap16),
        ("--spritemap16png",    SpriteMap16Png),
        ("--map16def",          Map16Def),
        ("--layer3",            Layer3Png),
        // --owgfx <rom> : each submap's graphics files, as the drawer shows them — the parity read
        // against Lunar Magic's Overworld ▸ Submap GFX dialog (reference/OVERWORLD.md §4).
        ("--owgfx",             (a, i) => { var rom = Rom.Load(a[i + 1]);
                                    Console.WriteLine($"per-submap GFX: hook {(rom.HasOwGfxBypass ? "in" : "absent")}, "
                                                    + $"LM layout stamp {(rom.HasLmOwGfxMarker ? "in" : "absent")}");
                                    for (int sm = 0; sm < Overworld.Submaps; sm++)
                                        Console.WriteLine($"  {sm} {Services.EditorSession.OwSubmapNames[sm],-19} " + string.Join("  ",
                                            Overworld.GfxSlots(rom, sm).Select(s => $"{s.Name}={s.File:X2}{(s.File != s.Def ? "*" : " ")}")));
                                    return 0; }),
        // --owrows <rom> [submap] : the overworld palette the editor builds for a submap, rows 0-7 as
        // sixteen BGR555 words each — the same shape tools/mesen/Dump-OwPalette.ps1 writes, for diffing.
        ("--owrows",            (a, i) => { var ow = new Overworld(Rom.Load(a[i + 1])); int sm = a.Length > i + 2 ? int.Parse(a[i + 2]) : 1; var pal = ow.PaletteOf(sm);
                                    Console.WriteLine($"# editor palette, submap {sm}");
                                    for (int r = 0; r < 8; r++) Console.WriteLine($"row {r}: " + string.Join(" ", Enumerable.Range(0, 16).Select(c => $"{pal.Bgr[r * 16 + c]:X4}"))); return 0; }),
        // --owl1 <rom> x y : a layer 1 cell's tile, its four words, and the palette rows they draw with (y >= 32 = submap map).
        ("--owl1",              (a, i) => { var ow = new Overworld(Rom.Load(a[i + 1])); int x = int.Parse(a[i + 2]), y = int.Parse(a[i + 3]); bool sub = y >= 32; y %= 32;
                                    int t = ow.Layer1At(x, y, sub), sm = Overworld.SubmapAt(x, y, sub), d = ow.Rom.FileOffset(ow.At.Map16Defs) + t * 8; var pal = ow.PaletteOf(sm);
                                    Console.WriteLine($"cell ({x},{y}{(sub ? "s" : "")}) submap {sm}: layer 1 tile {t:X2}");
                                    var fgt = Gfx.FgTiles.Load(ow.Rom, Overworld.Tileset + sm, levelAnimation: false);
                                    for (int q = 0; q < 4; q++) { var w = new Map16.Word((ushort)(ow.Rom.Data[d + q * 2] | ow.Rom.Data[d + q * 2 + 1] << 8));
                                        Console.WriteLine($"  q{q}: tile {w.Tile:X3} row {w.Palette}{(w.FlipX ? " X" : "")}{(w.FlipY ? " Y" : "")} uses idx {string.Join("", fgt.Fetch(w.Tile).Distinct().OrderBy(b => b).Select(b => $"{b:X}"))}  row colours: " + string.Join(" ", Enumerable.Range(0, 16).Select(c => $"{pal.Bgr[w.Palette * 16 + c]:X4}"))); }
                                    return 0; }),
        // --owpng <rom> <out.png> [cellX cellY cellsW cellsH scale] : draw the overworld as the editor
        // shows it, main map over the submap map; optionally one window of cells, magnified.
        // --owcell <rom> x y [w h] : the layer 1 tile and layer 2 words under main-map cells, and which 8x8s are blank.
        ("--owcell",            (a, i) => { var ow = new Overworld(Rom.Load(a[i + 1])); int x0 = int.Parse(a[i + 2]), y0 = int.Parse(a[i + 3]);
                                    int cw = a.Length > i + 5 ? int.Parse(a[i + 4]) : 1, ch = a.Length > i + 5 ? int.Parse(a[i + 5]) : 1;
                                    var fg = Gfx.FgTiles.Load(ow.Rom, Overworld.Tileset, levelAnimation: false);
                                    for (int y = y0; y < y0 + ch; y++) for (int x = x0; x < x0 + cw; x++) {
                                        bool sub = y >= 32; int my = y % 32; int sm = Overworld.SubmapAt(x, my, sub);
                                        var ws = Enumerable.Range(0, 4).Select(q => new Map16.Word(ow.Layer2[Overworld.Layer2Index(x * 2 + (q & 1), my * 2 + (q >> 1), sub)])).ToArray();
                                        Console.WriteLine($"({x,2},{y,2}) submap {sm} L1 {ow.Layer1At(x, my, sub):X2}  L2 " + string.Join(" ", ws.Select(w => $"{w.Tile:X3}p{w.Palette}[{string.Join("", fg.Fetch(w.Tile).Distinct().OrderBy(b => b).Select(b => $"{b:X}"))}]")));
                                        var pal = ow.PaletteOf(sm); Console.WriteLine("   backdrop " + $"{pal.Bgr[0]:X4}" + "  rows 4-7: " + string.Join(" | ", Enumerable.Range(4, 4).Select(r => string.Join(",", Enumerable.Range(0, 16).Select(c => $"{pal.Bgr[r * 16 + c]:X4}"))))); }
                                    return 0; }),
        // --gfxblank <rom> <file> : which 8x8 tiles of a GFX file are entirely colour 0.
        ("--gfxblank",          (a, i) => { var rom = Rom.Load(a[i + 1]); int f = Convert.ToInt32(a[i + 2], 16); var g = Gfx.Cached(rom, f)!; int bpp = Gfx.FileBpp(rom, f), tb = Gfx.TileBytes(bpp);
                                    Console.WriteLine($"GFX{f:X2}: {g.Length / tb} tiles, blank: " + string.Join(" ", Enumerable.Range(0, g.Length / tb).Where(t => Gfx.DecodeTile(g, t * tb, bpp).All(b => b == 0)).Select(t => $"{t:X2}"))); return 0; }),
        // --owareas <rom> : the Tiles canvas beside the maps — the event pieces' words, the tile the
        // canvas fills its corners with, and where each area sits (reference/OVERWORLD.md §10a).
        ("--owareas",           (a, i) => { var ow = new Overworld(Rom.Load(a[i + 1]));
                                    var seen = new Dictionary<ushort, int>();
                                    foreach (ushort w in ow.EventPieces) seen[w] = seen.GetValueOrDefault(w) + 1;
                                    foreach (var kv in seen.OrderByDescending(kv => kv.Value).Take(6))
                                        Console.WriteLine($"  word {kv.Key:X4} (tile {kv.Key & 0x3FF:X3} pal {(kv.Key >> 10) & 7}) x{kv.Value}");
                                    Console.WriteLine($"event area {Overworld.EventArea.Cols}x{Overworld.EventArea.Rows}, {Overworld.EventCells:X} cells; layer 1 defs {ow.Layer1Defs.Length / 4:X} tiles");
                                    var fg = Gfx.FgTiles.Load(ow.Rom, Overworld.Tileset, levelAnimation: false);
                                    foreach (int t in a.Skip(i + 2).Select(s => Convert.ToInt32(s, 16)))
                                    {
                                        var px = fg.Fetch(t);
                                        Console.WriteLine($"tile {t:X3}:");
                                        for (int y = 0; y < 8; y++) Console.WriteLine("  " + string.Join("", Enumerable.Range(0, 8).Select(x => px[y * 8 + x] == 0 ? "." : $"{px[y * 8 + x]:X}")));
                                    }
                                    return 0; }),
        // --owwarps <rom> : the overworld's transitions — every star/pipe warp and exit path with the
        // tile it sits on, the way the player travels through it, where it comes out, and the raw words.
        ("--owwarps",           (a, i) => { var ow = new Overworld(Rom.Load(a[i + 1]));
                                    string At(int sm, int x, int y) { bool sub = sm != 0; int t = sub ? ow.Layer1At(x, y, true) : ow.Layer1At(x, y, false);
                                        return $"({x,2},{y,2}) sm{sm} tile {t:X2} {ow.KindOf(t)}"; }
                                    var d = ow.Rom.Data; int s = ow.Rom.FileOffset(Overworld.WarpSources), sy = ow.Rom.FileOffset(Overworld.WarpSourceYs), dx = ow.Rom.FileOffset(Overworld.WarpDestXs), dy = ow.Rom.FileOffset(Overworld.WarpDestYs);
                                    ushort W(int p, int k) => (ushort)(d[p + 2 * k] | d[p + 2 * k + 1] << 8);
                                    for (int k = 0; k < ow.WarpCount; k++) Console.WriteLine($"  raw {k:X2}: src {W(s, k):X4} {W(sy, k):X4}  dst {W(dx, k):X4} {W(dy, k):X4}");
                                    foreach (var w in ow.Warps) Console.WriteLine($"warp {w.Index:X2}: {At(w.Submap, w.X, w.Y)}  ->  {At(w.DestSubmap, w.DestX >> 4, w.DestY >> 4)}  dest {(w.DestIndex < 0 ? "N/A" : $"{w.DestIndex:X2}")}");
                                    int es = ow.Rom.FileOffset(Overworld.ExitSources), ed = ow.Rom.FileOffset(Overworld.ExitDests), et = ow.Rom.FileOffset(0x0499F0);
                                    for (int k = 0; k < Overworld.ExitCount; k++)
                                        Console.WriteLine($"  raw exit {k:X2}: src y={d[es + 5 * k] | d[es + 5 * k + 1] << 8:X4} x={d[es + 5 * k + 2] | d[es + 5 * k + 3] << 8:X4} sm={d[es + 5 * k + 4]:X2}"
                                                        + $"  dst y={d[ed + 5 * k] | d[ed + 5 * k + 1] << 8:X4} x={d[ed + 5 * k + 2] | d[ed + 5 * k + 3] << 8:X4} sm={d[ed + 5 * k + 4]:X2}"
                                                        + $"  tile y={d[et + 2 * k]:X2} x={d[et + 2 * k + 1]:X2}");
                                    foreach (var e in ow.ExitPaths) Console.WriteLine($"exit {e.Index:X2}: {At(e.Submap, e.X, e.Y)} {Overworld.DirectionNames[e.Dir].ToLower()}  ->  {At(e.DestSubmap, e.DestX, e.DestY)}  dest {(e.DestIndex < 0 ? "N/A" : $"{e.DestIndex:X2}")}");
                                    return 0; }),
        // --owpal <rom> : which palette rows the overworld's layer 1 defs and layer 2 words use.
        ("--owpal",           (a, i) => { var ow = new Overworld(Rom.Load(a[i + 1])); var l1 = new int[8]; var l2 = new int[8];
                                    int d = ow.Rom.FileOffset(ow.At.Map16Defs);
                                    for (int t = 0; t < ow.Map16Count; t++) for (int q = 0; q < 4; q++) { int w = ow.Rom.Data[d + t * 8 + q * 2] | ow.Rom.Data[d + t * 8 + q * 2 + 1] << 8; if ((w & 0x3FF) != 0) l1[(w >> 10) & 7]++; }
                                    foreach (var w in ow.Layer2) l2[(w >> 10) & 7]++;
                                    Console.WriteLine("layer 1 quadrants by palette row: " + string.Join(" ", l1.Select((n, r) => $"{r}:{n}")));
                                    var fg = Gfx.FgTiles.Load(ow.Rom, Overworld.Tileset, levelAnimation: false); var use = new int[8, 16];
                                    for (int t = 0; t < ow.Map16Count; t++) for (int q = 0; q < 4; q++) { int w = ow.Rom.Data[d + t * 8 + q * 2] | ow.Rom.Data[d + t * 8 + q * 2 + 1] << 8; foreach (var b in fg.Fetch(w & 0x3FF).Distinct()) use[(w >> 10) & 7, b]++; }
                                    for (int r = 0; r < 8; r++) Console.WriteLine($"  row {r} colour indices used (count of quadrants): " + string.Join(" ", Enumerable.Range(1, 15).Where(c => use[r, c] > 0).Select(c => $"{c:X}:{use[r, c]}")));
                                    var byTile = new SortedDictionary<int, string>();
                                    for (int t = 0; t < ow.Map16Count; t++) for (int q = 0; q < 4; q++) { int w = ow.Rom.Data[d + t * 8 + q * 2] | ow.Rom.Data[d + t * 8 + q * 2 + 1] << 8; int r = (w >> 10) & 7; if (r < 4 && fg.Fetch(w & 0x3FF).Any(b => b != 0)) byTile[t] = (byTile.GetValueOrDefault(t) ?? "") + $" q{q}:tile{w & 0x3FF:X3}/row{r}"; }
                                    Console.WriteLine("layer 1 tiles drawing in rows 0-3: " + string.Join("; ", byTile.Select(kv => $"{kv.Key:X2}:{kv.Value}")));
                                    var where = new Dictionary<int, List<string>>();
                                    for (int k = 0; k < 0x800; k++) { int t = ow.Layer1[k]; if (byTile.ContainsKey(t)) { int x = (k & 0xF) | ((k >> 8) & 1) << 4, y = ((k >> 4) & 0xF) | ((k >> 9) & 1) << 4; (where.TryGetValue(t, out var l) ? l : where[t] = []).Add($"({x},{y}{(k >= 0x400 ? "s" : "")})"); } }
                                    Console.WriteLine("placed at: " + string.Join("; ", where.Select(kv => $"{kv.Key:X2}@{string.Join(",", kv.Value.Take(4))}")));
                                    Console.WriteLine("layer 2 words by palette row:     " + string.Join(" ", l2.Select((n, r) => $"{r}:{n}"))); return 0; }),
        ("--owpng",             (a, i) => OverworldPng(a[i + 1], a[i + 2],
                                    a.Length > i + 7 ? (int.Parse(a[i + 3]), int.Parse(a[i + 4]), int.Parse(a[i + 5]), int.Parse(a[i + 6]), int.Parse(a[i + 7])) : null)),
        ("--exanim",            (a, i) => DumpExAnim(a[i + 1], Convert.ToInt32(a[i + 2], 16))),
        // --owexanim <rom> [submapHex [plant]] : the overworld's OWN ExAnimation lists (LM's
        // separate hack, reference/EXANIMATION.md §10). With `plant`, write one 8x8 slot onto
        // that submap and save — how a ROM is made for Lunar Magic's own dialog to check.
        ("--owexanim",          (a, i) => OwExAnim(a[i + 1], a.Length > i + 2 ? Convert.ToInt32(a[i + 2], 16) : -1,
                                                  a.Length > i + 3 && a[i + 3] == "plant")),
        ("--disasm",            Disassemble),
        ("--gen-spritedisplay", GenSpriteDisplay),
    };

    /// <summary>Run the debug command named in <paramref name="args"/>, if any.
    /// Returns its exit code, or null when no command flag is present.</summary>
    public static int? TryDispatch(string[] args)
    {
        foreach (var (flag, run) in Commands)
        {
            int i = Array.IndexOf(args, flag);
            if (i >= 0) return run(args, i);
        }
        return null;
    }

    /// <summary>Every command flag. The table IS the documentation, so nothing derived from it
    /// can fall out of date with it.</summary>
    public static IEnumerable<string> Names => Commands.Select(c => c.Flag);

    // --selfcheck : run the ROM self-check suite (exit code = failures).
    public static int SelfCheck() => RomSelfCheck.Run();

    // Check the packaged compiler directly so managed fallback cannot mask a missing library.
    private static int PulsarCheck()
    {
        var song = Music.MmlParser.Parse("#amk 4\n#option amk109hotpatch\n#0 $FD $FE r4");
        var result = Music.PulsarCompiler.TryCompile(song, 0x238D, []);
        bool ok = result is { InstrumentTable: 0x2393, Bytes.Length: 37, EchoDisabled: true }
            && result.Bytes.AsSpan(22, 11) is [0xFA, 4, 0x80, 0xFA, 6, 1, 0xFA, 0x7F, 1, 0xFD, 0xFE]
            && Music.PulsarCompiler.TryEffect("r4", false) is [48, 0xC7, 0];
        Console.WriteLine(ok ? "Pulsar: ok" : "Pulsar: native compiler missing or incompatible");
        return ok ? 0 : 1;
    }

    // --asarcheck : load Asar and assemble one byte, so CI knows the published app can build
    // custom blocks (exit 0 = it can).
    public static int AsarCheck()
    {
        if (!Asar.Available) { Console.Error.WriteLine("asar: library not found, or not API 3.3+"); return 1; }
        var rom = Rom.FromBytes(new byte[0x80000]);
        string asm = Path.Combine(Path.GetTempPath(), "pipedream-asarcheck.asm");   // in memory only
        var r = Asar.Patch(rom, asm, new Dictionary<string, byte[]> { [asm] = "org $008000\ndb $42\n"u8.ToArray() });
        bool ok = r.Ok && rom.Data[rom.HeaderOffset] == 0x42;
        Console.WriteLine(ok ? "asar: ok" : "asar: patch failed: " + string.Join("; ", r.Errors));
        return ok ? 0 : 1;
    }

    public static int AsarPatch(string romPath, string asmPath)
    {
        if (!Asar.Available) { Console.Error.WriteLine("asar: library not found, or not API 3.3+"); return 1; }
        var rom = Rom.Load(romPath);
        var r = Asar.Patch(rom, asmPath);
        foreach (var w in r.Warnings) Console.WriteLine("warning: " + w);
        foreach (var e in r.Errors) Console.WriteLine("error: " + e);
        if (!r.Ok) return 1;
        File.WriteAllBytes(romPath, rom.Data);
        foreach (var b in r.Blocks.OrderBy(b => b.Snes)) Console.WriteLine($"block {b.Snes:X6} {b.Length}");
        var saved = Rom.Load(romPath);      // a Rom reads its header once, at load
        Console.WriteLine($"patched {romPath}: map mode {saved.MapModeName}, {saved.ActualRomSize / 1024}KB, {r.Blocks.Length} block(s)");
        return 0;
    }

    public static int Sa1Prep(string romPath, string packDir)
    {
        if (!Asar.Available) { Console.Error.WriteLine("asar: library not found, or not API 3.3+"); return 1; }
        var rom = Rom.Load(romPath);
        int version = Enumerable.Range(1, RomPrep.Version).Reverse().FirstOrDefault(v => RomPrep.IsPrepped(rom, v));
        if (version == 0) { Console.WriteLine("not a prepped base"); return 1; }
        var (errors, _) = new Sa1Target(packDir).Install(rom, version);
        foreach (var e in errors) Console.WriteLine("error: " + e);
        if (errors.Count > 0) return 1;
        File.WriteAllBytes(romPath, rom.Data);
        Console.WriteLine($"{romPath}: pack applied, prep v{version} restamped for SA-1");
        return 0;
    }

    public static int Sa1LmForms(string packDir, string oraclePath, string exanimOraclePath)
    {
        if (!Asar.Available) { Console.Error.WriteLine("asar: library not found, or not API 3.3+"); return 1; }
        var cleanPack = Rom.Load(ReferenceRoms.Vanilla);
        var r = Asar.Patch(cleanPack, Path.Combine(packDir, "sa1.asm"));
        foreach (var e in r.Errors) Console.WriteLine("error: " + e);
        if (!r.Ok) return 1;
        var wrote = new HashSet<int>();
        foreach (var b in r.Blocks)
            for (int i = 0; i < b.Length; i++) wrote.Add(Rom.SnesToPc(b.Snes + i));
        var report = new List<string>();
        var target = new Sa1Target(packDir);
        Console.WriteLine("LevelSave:");
        Console.Write(LmSa1Forms.Generate(Rom.Load(ReferenceRoms.LmAfter), Rom.Load(oraclePath), cleanPack, wrote, target, report));
        if (File.Exists(exanimOraclePath) && File.Exists(ReferenceRoms.ExAnim1))
        {
            Console.WriteLine("ExAnimSave:");
            Console.Write(LmSa1Forms.GenerateExAnim(Rom.Load(ReferenceRoms.ExAnim1), Rom.Load(exanimOraclePath), cleanPack, wrote, target, report));
        }
        if (File.Exists(ReferenceRoms.Sa1OwExAnimSave) && File.Exists(ReferenceRoms.OwExAnim1))
        {
            Console.WriteLine("OwExAnimSave:");
            Console.Write(LmSa1Forms.GenerateOwExAnim(Rom.Load(ReferenceRoms.OwExAnim1), Rom.Load(ReferenceRoms.Sa1OwExAnimSave), cleanPack, wrote, target, report));
        }
        if (File.Exists(ReferenceRoms.Sa1FourBppSave) && File.Exists(ReferenceRoms.FourBpp1))
        {
            Console.WriteLine("FourBppSave:");
            Console.Write(LmSa1Forms.GenerateFourBpp(Rom.Load(ReferenceRoms.Vanilla), Rom.Load(ReferenceRoms.FourBpp1), Rom.Load(ReferenceRoms.Sa1FourBppSave), cleanPack, wrote, target, report));
        }
        if (File.Exists(ReferenceRoms.Sa1MidwaySave) && File.Exists(ReferenceRoms.Midway1))
        {
            Console.WriteLine("MidwaySave:");
            Console.Write(LmSa1Forms.GenerateMidway(Rom.Load(ReferenceRoms.Midway1), Rom.Load(ReferenceRoms.Sa1MidwaySave), cleanPack, wrote, target, report));
        }
        foreach (var line in report) Console.WriteLine("breaks the rules: " + line);
        return report.Count == 0 ? 0 : 1;
    }

    public static int MakeFixtures(string? fixturesDir)
    {
        if (fixturesDir is null) { Console.Error.WriteLine("no fixtures/ folder found beside src/ (or pass one)"); return 1; }
        if (!File.Exists(ReferenceRoms.Vanilla)) { Console.Error.WriteLine("vanilla ROM not found: " + ReferenceRoms.Vanilla); return 1; }
        foreach (var line in Fixtures.Create(Path.Combine(ReferenceRoms.Root, ".resources"), ReferenceRoms.Vanilla, fixturesDir))
            Console.WriteLine(line);
        return 0;
    }

    public static int Sa1Audit(string packDir)
    {
        var target = new Sa1Target(packDir);
        var lorom = RomTarget.LoRom.PrepStamps(RomPrep.Version);
        var sa1 = target.PrepStamps(RomPrep.Version);
        for (int k = 0; k < lorom.Count; k++)
        {
            var (pc, b) = lorom[k];
            int snes = Rom.PcToSnes(pc);
            if (!b.AsSpan().SequenceEqual(sa1[k].Bytes)) { Console.WriteLine($"asm  ${snes:X6} {b.Length,5}  re-emitted"); continue; }
            var problems = new List<string>();
            var walked = target.Remap.Code(b, true, true, problems);
            int changed = Enumerable.Range(0, b.Length).Count(i => walked[i] != b[i]);
            if (changed > 0 || problems.Count > 0)
                Console.WriteLine($"raw? ${snes:X6} {b.Length,5}  {changed} byte(s) would move{(problems.Count > 0 ? "; " + string.Join("; ", problems.Take(2)) : "")}");
        }
        return 0;
    }

    // --owpng <rom> <out.png> [window] : the overworld canvas, 512x1024, for eyeballing the reader;
    // with a window, that many cells from (cellX, cellY), each pixel drawn scale times.
    public static int OverworldPng(string romPath, string outPath, (int X, int Y, int W, int H, int Scale)? window = null)
    {
        var ow = new Overworld(Rom.Load(romPath));
        var (cx, cy, cw, ch, sc) = window ?? (0, 0, Overworld.Cols, 2 * Overworld.Rows, 1);
        int w = cw * 16 * sc, h = ch * 16 * sc;
        var px = new uint[w * h];
        for (int y = 0; y < ch; y++)
            for (int x = 0; x < cw; x++)
            {
                int my = cy + y;
                var cell = ow.CellPixels(cx + x, my % Overworld.Rows, my >= Overworld.Rows);
                for (int r = 0; r < 16 * sc; r++)
                    for (int c = 0; c < 16 * sc; c++)
                        px[(y * 16 * sc + r) * w + x * 16 * sc + c] = cell[(r / sc) * 16 + c / sc];
            }
        Png.Write(outPath, px, w, h);
        Console.WriteLine($"wrote {outPath}");
        return 0;
    }

    // --prep <rom.smc> [version] : stamp a vanilla ROM in place at a chosen prep version.
    // Bisecting which version's stamps break something is the whole reason it takes a version —
    // the Lunar Magic round-trip work (CONTRACT §0) lives on exactly that question.
    public static int PrepRom(string path, int version)
    {
        if (RomPrep.PrepInPlace(path, version) is { } err) { Console.WriteLine(err); return 1; }
        Console.WriteLine($"prepped {path} at v{version}, sha256 {RomHash.HeaderlessSha256File(path)}");
        return 0;
    }

    // --newproject <folder> <baseRom> : headless project creation (scripting/tests) —
    // same pipeline as the New Project wizard, including automatic vanilla-base prep.
    public static int NewProject(string[] args, int ni)
    {
        var p = Project.Create(args[ni + 1], args[ni + 2]);
        Console.WriteLine($"created {p.FilePath}");
        Console.WriteLine($"base: {p.Data.BaseRom.Title}, prepVersion {p.Data.BaseRom.PrepVersion}, " +
                          $"sha256 {p.Data.BaseRom.Sha256}");
        return 0;
    }

    // --buildproject <project.pdp> [--bps] : headless project build (CI/scripting) —
    // same pipeline as File → Build ROM, plus optional BPS export.
    public static int BuildProject(string[] args, int bi)
    {
        var project = Project.Open(args[bi + 1]);
        if (project.ValidateBase() is { } problem) { Console.WriteLine("ERROR: " + problem); return 1; }
        if (args.Contains("--bps"))
        {
            var (bpsStatus, bpsPath) = RomBuilder.ExportBps(project, Config.Load().VanillaRomPath);
            Console.WriteLine(bpsStatus);
            return bpsPath is null ? 1 : 0;
        }
        var (status, outPath) = RomBuilder.Build(project);
        Console.WriteLine(status);
        return outPath is null ? 1 : 0;
    }

    // --render <rom> <levelHex> <out.png> [cropTilesW] : compose a level to PNG for inspection.
    public static int RenderLevel(string[] args, int ri)
    {
        string romPath = args.ElementAtOrDefault(ri + 1) ?? ReferenceRoms.Vanilla;
        int level = Convert.ToInt32(args.ElementAtOrDefault(ri + 2) ?? "105", 16);
        string outPath = args.ElementAtOrDefault(ri + 3) ?? "level.png";
        int cropW = int.TryParse(args.ElementAtOrDefault(ri + 4), out var cw) ? cw : 0;

        var rom = Rom.Load(romPath);
        var lv = LevelParser.Parse(rom, level);
        var grid = ObjectEngine.Render(rom, lv);
        int phase = int.TryParse(args.ElementAtOrDefault(ri + 5), out var ph) ? ph & 3 : 0;
        var scene = LevelScene.Build(rom, level, LevelScene.SpriteDraw.Skip, null,
                                     previewLayer3: args.Contains("--l3"));
        var (px, w, h) = (scene.Phases[phase]!, scene.Width, scene.Height);
        SpriteData.Parse(rom, level).DrawOverlay(px, w, h, rom, lv.Header, level);

        if (cropW > 0 && cropW * 16 < w)
        {
            int cw16 = cropW * 16;
            var crop = new uint[cw16 * h];
            for (int y = 0; y < h; y++)
                Array.Copy(px, y * w, crop, y * cw16, cw16);
            px = crop; w = cw16;
        }
        Png.Write(outPath, px, w, h);
        Console.WriteLine($"wrote {outPath}: {w}x{h}, level 0x{level:X3}, tileset {lv.Header.Tileset}, " +
                          $"header {Convert.ToHexString(lv.Header.ToBytes())}");
        return 0;
    }

    // --layer3 <rom> [levelHex] [out.png] : compose a level's layer 3 to PNG (CONTRACT §12b).
    // With no level, list every level that has one.
    public static int Layer3Png(string[] args, int ri)
    {
        string romPath = args.ElementAtOrDefault(ri + 1) ?? ReferenceRoms.Vanilla;
        var rom = Rom.Load(romPath);
        if (args.ElementAtOrDefault(ri + 2) is not { } levelArg)
        {
            for (int lv = 0; lv < 0x200; lv++)
                if (Layer3.Option(rom, lv) is var o && o != 0)
                {
                    int mode = LevelParser.Parse(rom, lv).Header.LevelMode;
                    // Which palette GROUPS the tilemap names, and how many cells each. Layer 3 is
                    // 2bpp, so a group is four CGRAM entries — this is how "which groups are
                    // valid for layer 3" gets answered from the game's own maps rather than from
                    // the palette loader alone.
                    string pals = Layer3.Tilemap(rom, LevelParser.Parse(rom, lv).Header.Tileset, o) is { } m
                        ? "  pal " + string.Join(" ", m.Where(v => v >= 0).GroupBy(Layer3.PaletteOf)
                              .OrderBy(g => g.Key).Select(g => $"{g.Key}x{g.Count()}"))
                        : "  (no tilemap)";
                    Console.WriteLine($"{lv:X3}: mode {mode,2}  option {o} {Layer3.OptionNames[o]}{pals}");
                }
            return 0;
        }

        int level = Convert.ToInt32(levelArg, 16);
        string outPath = args.ElementAtOrDefault(ri + 3) ?? "layer3.png";
        var header = LevelParser.Parse(rom, level).Header;
        int option = Layer3.Option(rom, level);
        var files = Layer3.GfxFiles(rom, level);
        Console.WriteLine($"level {level:X3}: mode {header.LevelMode}, option {option} "
                        + $"({Layer3.OptionNames[option]}), priority {header.Layer3Priority}");
        // Which of these are on decides what the level canvas can honestly draw: colour math
        // puts layer 3 THROUGH the level, priority puts it in front, neither leaves it behind.
        Console.WriteLine("  advanced = " + (rom.LmLayer3Advanced(level) is { } adv
            ? $"CGADSUB {adv.CgAdSub}, subscreen {adv.Subscreen}, "
            + $"X {Layer3.XPositions[adv.XPos & 3]}, Y {adv.Y}, "
            + $"V {Layer3.VScrollNames[adv.VScroll]} / H {Layer3.HScrollNames[adv.HScroll]}"
            : "none"));
        Console.WriteLine($"  LG1-4 = {string.Join(" ", files.Select(f => $"{f:X2}"))}"
                        + (rom.LmLayer3Gfx(level) is null ? "  (vanilla)" : "  (LM bypass, record w0 bit 14)"));
        // A BUILT rom carries its custom tilemap as an ordinary GFX file named by the record, so
        // reading vanilla's (tileset, option) pick here would show the picture the game replaced.
        int[]? map = null;
        if (rom.LmLayer3Tilemap(level) is { } lt3 && Gfx.Cached(rom, lt3.File) is { } lt3Bytes)
        {
            Console.WriteLine($"  LT3 = file {lt3.File:X3}, {Layer3.TilemapDestinations[lt3.Destination]}"
                            + $" (word ${Layer3.TilemapDestinationWords[lt3.Destination]:X4}), "
                            + $"size 0x{Layer3.TilemapSizes[lt3.Size]:X}, file is 0x{lt3Bytes.Length:X} bytes");
            map = Layer3.FromBytes(lt3Bytes);
        }
        map ??= Layer3.Tilemap(rom, header.Tileset, option);
        if (map is null)
        {
            Console.WriteLine("no layer 3 in this level");
            return 0;
        }
        var pal = Palette.Load(rom, header, level);
        // The LG1 sheet as the GFX drawer's bin card previews it: 2bpp under the layer-3 colour
        // block (CGRAM 08-0B), which is a colour OFFSET, not a palette row of its own.
        if (Gfx.Cached(rom, files[0]) is { } lg1)
        {
            var (bp, bw, bh) = Gfx.TileSheet(lg1, 2, pal, 0, colorOffset: 8);
            Png.Write(Path.ChangeExtension(outPath, null) + "-lg1.png", bp, bw, bh);
        }
        var (px, w, h) = Layer3.Render(map, Layer3.Tiles(rom, level), pal, pal.Rgba[0]);
        Png.Write(outPath, px, w, h);
        Console.WriteLine($"wrote {outPath}: {w}x{h}, {map.Count(v => v >= 0)} tilemap words set");
        return 0;
    }

    // --exits <rom> [levelHex] : dump a level's screen exits, or every level's when the
    // level is omitted. Prints the raw object fields next to the decoded meaning, so the
    // "Y field is the screen" contract stays checkable against a real ROM.
    public static int DumpExits(string[] args, int ei)
    {
        var rom = Rom.Load(args.ElementAtOrDefault(ei + 1) ?? ReferenceRoms.Vanilla);
        string? one = args.ElementAtOrDefault(ei + 2);
        IEnumerable<int> levels = one is not null ? [Convert.ToInt32(one, 16)] : Enumerable.Range(0, Rom.LevelCount);
        foreach (int level in levels)
        {
            List<LevelObject> exits;
            try { exits = LevelParser.Parse(rom, level).Objects.Where(o => o.IsScreenExit || o.IsLmSecondaryExit).ToList(); }
            catch { continue; }
            if (exits.Count == 0) continue;
            Console.WriteLine($"level 0x{level:X3}: {exits.Count} exit(s)");
            foreach (var o in exits)
                Console.WriteLine($"  {(o.IsLmSecondaryExit ? "lm-secondary" : "vanilla     ")} " +
                                  $"streamScreen {o.Screen:X2}  Y(screen) {o.ExitScreen:X2}  xNib {o.XNibble:X}" +
                                  $"  dest {o.ExitDestination:X2}" +
                                  (o.IsLmSecondaryExit ? "" : $"  water {o.ExitIsWater}  secondary {o.ExitUsesSecondary}"));
        }
        return 0;
    }

    // --entrances <rom> [indexHex] : dump secondary entrance records (non-empty ones when
    // no index is given), decoded out of the four $05F800/FA00/FC00/FE00 tables.
    public static int DumpEntrances(string[] args, int ei)
    {
        var rom = Rom.Load(args.ElementAtOrDefault(ei + 1) ?? ReferenceRoms.Vanilla);
        string? one = args.ElementAtOrDefault(ei + 2);
        IEnumerable<int> idx = one is not null
            ? [Convert.ToInt32(one, 16)] : Enumerable.Range(0, Rom.SecondaryEntranceCount);
        int shown = 0;
        foreach (int i in idx)
        {
            var e = rom.ReadSecondaryEntrance(i);
            if (one is null && e.ToBytes().All(b => b == 0)) continue;
            shown++;
            Console.WriteLine($"entrance {i:X3}: bytes {Convert.ToHexString(e.ToBytes())}  " +
                              $"dest level {e.DestinationLevel:X2}  marioX {e.MarioX}  marioY {e.MarioY:X}  " +
                              $"bndryY {e.ScreenBoundaryY}  vscroll {e.VerticalScroll}  action {e.EntranceAction}");
        }
        if (one is null) Console.WriteLine($"{shown} non-empty entrance(s)");
        return 0;
    }

    // --mainentrance <rom> [levelHex] : dump a level's main entrance / entry settings.
    public static int DumpMainEntrance(string[] args, int mi)
    {
        var rom = Rom.Load(args.ElementAtOrDefault(mi + 1) ?? ReferenceRoms.Vanilla);
        string? one = args.ElementAtOrDefault(mi + 2);
        IEnumerable<int> levels = one is not null
            ? [Convert.ToInt32(one, 16)] : Enumerable.Range(0, Rom.LevelCount);
        foreach (int lvl in levels)
        {
            var e = rom.ReadMainEntrance(lvl);
            if (one is null && e.ToBytes().All(b => b == 0)) continue;
            Console.WriteLine($"level {lvl:X3}: bytes {Convert.ToHexString(e.ToBytes())}  " +
                              $"marioX {e.MarioX} marioY {e.MarioY:X}  action {e.EntranceAction}  " +
                              $"bndryY {e.ScreenBoundaryY} vscroll {e.VerticalScroll}  " +
                              $"l2scroll {e.Layer2Scroll:X} l3opt {e.Layer3Option}  " +
                              $"vert {e.VerticalLevel} skipwalk {e.SkipEntranceWalk}");
        }
        return 0;
    }

    // --writedm16 <rom> <levelHex> <out> : inject known Direct-Map16 test tiles and save,
    // so the result can be opened in Lunar Magic to verify the encoding round-trips.
    public static int WriteDm16(string[] args, int wi)
    {
        string romPath = args.ElementAtOrDefault(wi + 1) ?? ReferenceRoms.LmAfter;
        int level = Convert.ToInt32(args.ElementAtOrDefault(wi + 2) ?? "105", 16);
        string outPath = args.ElementAtOrDefault(wi + 3) ?? ReferenceRoms.Resource("test_dm16.smc");

        var rom = Rom.Load(romPath);
        if (!rom.HasDm16Hijack)
        {
            Console.WriteLine("ERROR: ROM lacks the LM Direct Map16 ASM — open/save it in LM once first.");
            return 1;
        }
        var lv = LevelParser.Parse(rom, level);

        // Optional 4th arg: place ONE specific tile instead of the two defaults, allocating
        // its Map16 page and giving it a visible definition first. This is how the headless
        // Mesen check gets an extended tile (0x200+, including the ranges past 0xFFF) into a
        // real level — nothing else in the pipeline places one on demand.
        //
        // Optional 5th arg: the row. It defaults to 8, which is empty sky and therefore ABOVE
        // THE CAMERA where the level starts — fine for "is the tile in the Map16 map", useless
        // for "did the game resolve its definition", because SMW only looks a tile's def up
        // when it draws it. Pass a row the opening screen actually shows (13 works) to exercise
        // the lookup ladder in game; reference/MESEN.md has the mutation test that proves it.
        LevelObject[] added;
        if (args.ElementAtOrDefault(wi + 4) is { } tileArg)
        {
            int tile = Convert.ToInt32(tileArg, 16);
            int row = Convert.ToInt32(args.ElementAtOrDefault(wi + 5) ?? "8", 16);
            if (rom.EnsureMap16Tiles(tile + 1) is { } allocErr)
            { Console.WriteLine("ERROR: " + allocErr); return 1; }
            int defFo = Map16.DefFileOffset(rom, lv.Header.Tileset, tile);
            if (defFo < 0) { Console.WriteLine($"ERROR: tile 0x{tile:X} has no definition slot"); return 1; }
            for (int q = 0; q < 4; q++)      // all four quadrants = 8x8 tile $130, palette 2
            { rom.Data[defFo + q * 2] = 0x30; rom.Data[defFo + q * 2 + 1] = 0x09; }
            added = [LevelObject.MakeDm16(tile, screen: 0, xNib: 2, y: row)];
            Console.WriteLine($"tile 0x{tile:X} def at pc 0x{defFo - rom.HeaderOffset:X}, " +
                              $"Map16TileCount now 0x{rom.Map16TileCount:X}");
        }
        else
            // Two known test placements in empty sky (screen 0): Form A (0x105), Form B (0x205).
            added = [LevelObject.MakeDm16(0x105, screen: 0, xNib: 2, y: 8),
                     LevelObject.MakeDm16(0x205, screen: 0, xNib: 5, y: 8)];
        var newObjs = added.Concat(lv.Objects).ToList();

        byte[] data = LevelEncoder.Encode(lv, newObjs);
        if (rom.ActualRomSize < 0x180000) rom.ExpandTo(0x200000);
        int addr = RatsWriter.Allocate(rom, data);
        rom.SetLayer1Pointer(level, addr);
        RatsWriter.SaveAs(rom, outPath);
        Console.WriteLine($"wrote {outPath}: level 0x{level:X3}, added DM16 tiles " +
                          string.Join(", ", added.Select(o => $"0x{o.Dm16Tile:X3}")) +
                          "; pointer -> $" + addr.ToString("X6"));

        // verify by reloading + re-parsing
        var re = Rom.Load(outPath);
        var rl = LevelParser.Parse(re, level);
        var want = added.Select(o => o.Dm16Tile).ToHashSet();
        var dm = rl.Objects.Where(o => o.IsDm16 && want.Contains(o.Dm16Tile)).ToList();
        Console.WriteLine("reload check: " + string.Join(" ", dm.Select(o => $"0x{o.Dm16Tile:X3}@({o.AbsoluteX},{o.Y})")));
        return 0;
    }

    // --dumpcell <rom> <levelHex> <cx> <cy> : debug — grid value + Map16 def words for a cell.
    public static int DumpCell(string[] args, int di)
    {
        var rom = Rom.Load(args[di + 1]);
        int level = Convert.ToInt32(args[di + 2], 16);
        int cx = int.Parse(args[di + 3]), cy = int.Parse(args[di + 4]);
        var lv = LevelParser.Parse(rom, level);
        var grid = ObjectEngine.Render(rom, lv);
        int t = grid.Get(cx, cy);
        Console.WriteLine($"cell ({cx},{cy}) = 0x{t:X4}" +
                          ((t & ObjectEngine.Marker) != 0 ? " (MARKER)" : ""));
        if (t == Map16Grid.Empty || (t & ObjectEngine.Marker) != 0) return 0;
        var words = t >= Map16.FgTiles
            ? Map16.LmExtendedDef(rom, t)
            : Map16.Definition(rom, Map16.BuildDefPointers(rom, lv.Header.Tileset), t);
        foreach (var (w, q) in words.Zip(new[] { "TL", "BL", "TR", "BR" }))
            Console.WriteLine($"  {q}: raw {w.Raw:X4}  8x8 tile {w.Tile:X3} pal {w.Palette} " +
                              $"prio {(w.Priority ? 1 : 0)} flip {(w.FlipX ? "X" : "")}{(w.FlipY ? "Y" : "")}");
        return 0;
    }

    // --markers <rom> <levelHex> : debug — which object numbers still render as markers.
    public static int DumpMarkers(string[] args, int mi)
    {
        var rom = Rom.Load(args[mi + 1]);
        int level = Convert.ToInt32(args[mi + 2], 16);
        var lv = LevelParser.Parse(rom, level);
        try { ObjectEngine.RenderEmulated(rom, lv.Header, lv.DataPointer, 0); Console.WriteLine("engine: emulated"); }
        catch (Exception e) { Console.WriteLine($"engine: ported fallback ({e.Message})"); }
        var grid = ObjectEngine.Render(rom, lv);
        var markers = new Dictionary<int, int>();
        for (int i = 0; i < grid.Tiles.Length; i++)
            if (grid.Tiles[i] != Map16Grid.Empty && (grid.Tiles[i] & ObjectEngine.Marker) != 0)
                markers[grid.Tiles[i] & 0xFF] = markers.GetValueOrDefault(grid.Tiles[i] & 0xFF) + 1;
        var objCounts = lv.Objects.Where(o => !o.IsScreenExit && !o.IsDm16)
            .GroupBy(o => (o.Extended, Num: o.Extended ? o.ExtendedNumber : o.Number))
            .ToDictionary(g => g.Key, g => g.Count());
        Console.WriteLine($"level 0x{level:X3}: {lv.Objects.Count} objects, tileset {lv.Header.Tileset}");
        foreach (var (num, cells) in markers.OrderByDescending(kv => kv.Value))
        {
            int std = objCounts.GetValueOrDefault((false, num));
            int ext = objCounts.GetValueOrDefault((true, num));
            string h = std > 0 ? $"  handler ${ObjectEngine.Handler(rom, lv.Header.Tileset, num):X6}" : "";
            Console.WriteLine($"  marker obj 0x{num:X2}: {cells} cells  (std x{std}, ext x{ext}){h}");
        }
        return 0;
    }

    // --tallprobe <rom> <levelHex> : debug — run a level through the emulated loader at ITS
    // height (LM's level-height byte) and report which rows each object wrote. The oracle for
    // how tall levels address rows past 31.
    public static int TallProbe(string[] args, int ti)
    {
        var rom = Rom.Load(args[ti + 1]);
        int level = Convert.ToInt32(args[ti + 2], 16);
        var lv = LevelParser.Parse(rom, level);
        if (args.ElementAtOrDefault(ti + 3) == "dm16") lv = new Level(lv.Number, lv.DataPointer, lv.Header, [.. lv.Objects, LevelObject.MakeDm16(0x130, 0, 3, 8)], false);
        int rows = rom.LevelHeightRows(level);
        Console.WriteLine($"level {level:X3}: height byte {rom.LmLevelHeightByte(level):X2} -> {rom.LevelHeightPx(level):X} px = {rows} rows, " +
                          $"screens {lv.Header.Screens}, mode {lv.Header.LevelMode:X2}, {lv.Objects.Count} objects");
        var offs = new List<int>();
        byte[] enc = LevelEncoder.Encode(lv, lv.Objects, offs);
        var so = new ushort[enc.Length];
        for (int i = 0; i < lv.Objects.Count; i++)
        {
            int end = i + 1 < lv.Objects.Count ? offs[i + 1] : enc.Length - 1;
            for (int b = offs[i]; b < end; b++) so[b] = (ushort)(i + 1);
        }
        Map16Grid g; Map16Grid? owners;
        try { g = ObjectEngine.RenderEmulatedStream(rom, lv.Header, enc, 0, so, out owners, out _, 30_000_000, rows); }
        catch (Exception ex)
        {
            Console.WriteLine($"engine threw: {ex.Message}");
            Console.WriteLine("recent PCs: " + string.Join(" ", (ObjectEngine.LastCpu?.RecentPcs ?? []).Select(p => $"{p:X6}")));
            return 1;
        }
        Console.WriteLine($"grid {g.Width}x{g.Height}");
        var bbox = new Dictionary<int, (int x0, int y0, int x1, int y1)>();
        for (int y = 0; y < owners!.Height; y++)
            for (int x = 0; x < owners.Width; x++)
            {
                int id = owners.Get(x, y);
                if (id == 0 || id == Map16Grid.Empty) continue;
                bbox[id] = bbox.TryGetValue(id, out var b)
                    ? (Math.Min(b.x0, x), Math.Min(b.y0, y), Math.Max(b.x1, x), Math.Max(b.y1, y)) : (x, y, x, y);
            }
        int shown = 0;
        for (int i = 0; i < lv.Objects.Count && shown < 60; i++)
        {
            var o = lv.Objects[i];
            string kind = o.IsScreenExit ? "exit" : o.IsDm16 ? "dm16" : o.Extended ? $"ext{o.ExtendedNumber:X2}" : $"obj{o.Number:X2}";
            string at = bbox.TryGetValue(i + 1, out var b) ? $"rows {b.y0}-{b.y1} cols {b.x0}-{b.x1}" : "(no cells)";
            Console.WriteLine($"  #{i,3} {kind,-6} screen {o.Screen:X2} x {o.XNibble:X} y {o.Y:X2} b3 {o.Byte3:X2} -> {at}");
            shown++;
        }
        int maxRow = bbox.Values.Count > 0 ? bbox.Values.Max(b => b.y1) : -1;
        Console.WriteLine($"deepest row written: {maxRow} (of {rows})");
        return 0;
    }

    // --gfxsheet <rom> <fileHex> <out.png> : debug — render a GFX file as a tile sheet.
    public static int GfxSheet(string[] args, int gi)
    {
        var rom = Rom.Load(args[gi + 1]);
        int file = Convert.ToInt32(args[gi + 2], 16);
        var data = Gfx.Cached(rom, file) ?? throw new InvalidOperationException($"GFX{file:X3} not present");
        int bpp = Gfx.FileBpp(rom, file);                     // the editor's view of the file, not a size guess
        File.WriteAllBytes(Path.ChangeExtension(args[gi + 3], ".bin"), data);
        var pal = Palette.Load(rom, LevelParser.Parse(rom, 0x105).Header);
        var (px, w, h) = Gfx.TileSheet(data, bpp, pal, 0x0A);
        Png.Write(args[gi + 3], px, w, h);
        Console.WriteLine($"wrote {args[gi + 3]}: GFX{file:X2}, {data.Length / Gfx.TileBytes(bpp)} tiles {bpp}bpp");
        return 0;
    }

    // --blobsheet <rom> <snesHex> <bpp> <out.png> : debug — decompress a blob and sheet it.
    public static int BlobSheet(string[] args, int bi)
    {
        var rom = Rom.Load(args[bi + 1]);
        var data = Gfx.Lz2Decompress(rom.Data, rom.FileOffset(Convert.ToInt32(args[bi + 2], 16)));
        int bpp = int.Parse(args[bi + 3]);
        var pal = Palette.Load(rom, LevelParser.Parse(rom, 0x106).Header);
        var (px, w, h) = Gfx.TileSheet(data, bpp, pal, 0x02);
        int scale = int.TryParse(args.ElementAtOrDefault(bi + 5), out var sc) ? sc : 1;
        if (scale > 1)
        {
            var big = new uint[w * scale * h * scale];
            for (int y = 0; y < h * scale; y++)
                for (int x = 0; x < w * scale; x++)
                    big[y * w * scale + x] = px[(y / scale) * w + (x / scale)];
            px = big; w *= scale; h *= scale;
        }
        Png.Write(args[bi + 4], px, w, h);
        Console.WriteLine($"wrote {args[bi + 4]}: {data.Length / Gfx.TileBytes(bpp)} tiles {bpp}bpp");
        return 0;
    }

    // --diff <a.smc> <b.smc> : byte-diff two ROMs for reverse-engineering. Coalesces changed
    // runs (gap <= 16), skips the SNES checksum, and flags RATS blocks new in B — the usual
    // home of LM-inserted data. Prints SNES/PC address + length + a hex preview of both sides.
    public static int DiffRoms(string aPath, string bPath)
    {
        var a = Rom.Load(aPath);
        var b = Rom.Load(bPath);
        Console.WriteLine($"A {System.IO.Path.GetFileName(aPath)}: {a.ActualRomSize / 1024}KB   " +
                          $"B {System.IO.Path.GetFileName(bPath)}: {b.ActualRomSize / 1024}KB");

        int n = Math.Min(a.ActualRomSize, b.ActualRomSize);
        int ah = a.HeaderOffset, bh = b.HeaderOffset;
        bool Diff(int pc) => pc is >= 0x7FDC and <= 0x7FDF ? false : a.Data[ah + pc] != b.Data[bh + pc];

        var runs = new List<(int pc, int len)>();
        for (int pc = 0; pc < n;)
        {
            if (!Diff(pc)) { pc++; continue; }
            int start = pc, gap = 0, last = pc;
            while (pc < n && gap <= 16) { if (Diff(pc)) { last = pc; gap = 0; } else gap++; pc++; }
            runs.Add((start, last - start + 1));
        }

        string Hex(Rom r, int pc, int len) =>
            string.Join(" ", Enumerable.Range(0, Math.Min(len, 24)).Select(i => $"{r.Data[r.HeaderOffset + pc + i]:X2}"));

        Console.WriteLine($"{runs.Count} changed run(s) (checksum skipped):");
        foreach (var (pc, len) in runs.OrderByDescending(r => r.len).Take(60).OrderBy(r => r.pc))
        {
            Console.WriteLine($"  SNES ${Rom.PcToSnes(pc):X6}  PC {pc:X6}  len {len}");
            Console.WriteLine($"    A: {Hex(a, pc, len)}");
            Console.WriteLine($"    B: {Hex(b, pc, len)}");
        }

        // RATS blocks present in B but not A (by PC offset) — likely the newly-inserted data.
        var aRats = RatsWriter.EnumerateRats(a).Select(r => r.PcOffset).ToHashSet();
        var newRats = RatsWriter.EnumerateRats(b).Where(r => !aRats.Contains(r.PcOffset)).ToList();
        if (newRats.Count > 0)
        {
            Console.WriteLine($"RATS blocks new in B ({newRats.Count}):");
            foreach (var r in newRats.Take(20))
                Console.WriteLine($"  SNES ${Rom.PcToSnes(r.PcOffset + 8):X6}  PC {r.PcOffset:X6}  size {r.Size}");
        }
        return 0;
    }

    // --globalexanim <rom> : dump LM's global ExAnimation slots' raw bytes (CONTRACT §12f).
    // --exanimtypes <rom> : LM's engine as the oracle for the slot TYPE byte. Takes the ROM's
    // global slot 0, rewrites its type byte in memory to each value 01..12, runs the engine
    // (ExAnimation.ResolveGlobal) and reports the DMA byte count it emits — tiles = bytes/0x20.
    public static int ExAnimTypeOracle(string romPath)
    {
        var rom = Rom.Load(romPath);
        int ptr = rom.LmGlobalExAnimPtr;
        if (ptr < 0) { Console.WriteLine("needs a ROM with a global ExAnimation slot 0 (exanim_m)."); return 1; }
        int fo = rom.FileOffset(ptr);
        int table = fo + 8 + System.Numerics.BitOperations.PopCount((uint)(rom.Data[fo + 6] | rom.Data[fo + 7] << 8));
        int slot = table + (rom.Data[table] | rom.Data[table + 1] << 8);
        Console.WriteLine($"slot 0 at ${Rom.PcToSnes(slot - rom.HeaderOffset):X6}, original type {rom.Data[slot]:X2}");
        for (int t = 1; t <= 0x12; t++)
        {
            rom.Data[slot] = (byte)t;
            var frames = ExAnimation.ResolveGlobal(rom, 16).Where(f => f.Ctrl != 0).ToList();
            int ctrl = frames.Count == 0 ? 0 : frames.Max(f => f.Ctrl);
            var dests = string.Join(",", frames.Select(f => f.DestTile.ToString("X3")).Distinct());
            Console.WriteLine($"  type {t:X2}: ctrl ${ctrl:X4} = {ctrl / 0x20} tile(s)   dests [{dests}]");
        }
        return 0;
    }

    public static int DumpGlobalExAnim(string romPath)
    {
        var rom = Rom.Load(romPath);
        int ptr = rom.LmGlobalExAnimPtr;
        if (ptr < 0) { Console.WriteLine("No global ExAnimation list."); return 0; }
        Console.WriteLine($"Engine: setup ${rom.LmExAnimSetupEntry:X6}  processor ${rom.LmExAnimProcEntry:X6}");
        var frames = ExAnimation.ResolveGlobal(rom, 32);
        Console.WriteLine($"  [emulated 32 frames] {frames.Count(f => f.Ctrl != 0)} tile update(s):");
        foreach (var gf in frames.Where(f => f.Ctrl != 0).Take(24))
            Console.WriteLine($"    f{gf.Frame,2} slot{gf.Slot}: dest tile {gf.DestTile:X3}  " +
                              $"<- src ${gf.SrcSnes:X6}  (ctrl ${gf.Ctrl:X4})");
        var slots = ExAnimation.ReadGlobal(rom);
        Console.WriteLine($"Global ExAnimation record @ ${ptr:X6}: {slots.Count} used slot(s)");
        foreach (var s in slots) Console.WriteLine("  " + DescribeSlot(s));
        return 0;
    }

    internal static string DescribeSlot(ExAnimation.Slot s) => s.Describe();

    // --pixitrace <rom> <levelHex> <spriteNumHex> : trace a custom sprite's capture execution.
    public static int PixiTrace(string[] args, int pti)
    {
        var rom = Rom.Load(args[pti + 1]);
        int lvl = Convert.ToInt32(args[pti + 2], 16), wantNum = Convert.ToInt32(args[pti + 3], 16);
        var sd = SpriteData.Parse(rom, lvl);
        var s = sd.Sprites.First(x => x.Number == wantNum);
        SpriteRender.Trace = true;
        var oam = SpriteRender.Capture(rom, s);
        var banks = string.Join(",", (SpriteRender.LastBanks ?? new()).Order().Select(b => $"{b:X2}"));
        Console.WriteLine($"#{wantNum:X2} extra{s.Extra} custom={s.Extra >= 2} tablePtr=" +
            $"${rom.ReadValue(rom.PixiCustomTable + wantNum * 0x10, 3):X6}");
        Console.WriteLine($"  result: {(oam is null ? "NULL" : oam.Count + " tiles")}, " +
                          $"OAM writes={SpriteRender.LastOamWrites}, banks visited=[{banks}]");
        var hot = SpriteRender.LastPcHot ?? new();
        Console.WriteLine($"  slots after spawn: " + (SpriteRender.LastSlots is { } ls
            ? Convert.ToHexString(ls) : "n/a"));
        Console.WriteLine($"  $14C8 status writes: " + string.Join(" ",
            (SpriteRender.LastStatusLog ?? new()).Where(w => w.Addr < 0x14D4)
                .Select(w => $"{w.Pc:X6}:{w.Addr:X4}={w.V:X2}")));
        Console.WriteLine($"  inserted-bank addrs executed ({hot.Count}): " +
                          string.Join(" ", hot.Select(a => $"{a:X6}")));
        Console.WriteLine($"  ordered bank-01/02 steps: " + string.Join(" ",
            (SpriteRender.LastStepLog ?? new()).Select(t => $"{t.Pc & 0xFFFF:X4}[X={t.X:X2}]")));
        Console.WriteLine($"  final status $14C8={SpriteRender.LastStatus:X2} (0=erased)");
        return 0;
    }

    // --sprites <rom> <levelHex> : dump a level's sprite list + whether OAM capture yields tiles.
    public static int DumpSprites(string[] args, int spd)
    {
        var rom = Rom.Load(args[spd + 1]);
        int lvl = Convert.ToInt32(args[spd + 2], 16);
        var sd = SpriteData.Parse(rom, lvl);
        var h = LevelParser.Parse(rom, lvl).Header;
        string spStatus;
        try { var sp = SpriteRender.LoadSpTiles(rom, h, lvl); spStatus = sp is null ? "null" : $"{sp.Length} slots"; }
        catch (Exception e) { spStatus = "THREW: " + e.Message; }
        int hptr = LevelParser.Parse(rom, lvl).DataPointer, hfo = rom.FileOffset(hptr);
        Console.WriteLine($"  layer1 header @ ${hptr:X6}: {Convert.ToHexString(rom.Data.AsSpan(hfo, 5))} " +
                          $"(mode={h.LevelMode:X2} vert={rom.IsVerticalMode(h.LevelMode)})");
        int sptr = rom.SpritePointer(lvl), sfo = rom.FileOffset(sptr);
        Console.WriteLine($"Level {lvl:X3}: {sd.Sprites.Count} sprites, header.Screens={h.Screens}, " +
                          $"sizeBase ${rom.LmSpriteSizeBase:X6}, hijacked={rom.HasPixiSpriteHook}, SP tiles={spStatus}");
        Console.WriteLine($"  sprite data @ ${sptr:X6}: {Convert.ToHexString(rom.Data.AsSpan(sfo, 24))}");
        foreach (var s in sd.Sprites)
        {
            string how;
            bool pixiCustom = rom.HasPixiSpriteHook && s.Extra >= 2;
            if (s.IsScrollCommand) how = "scroll-cmd";
            else if (!pixiCustom && s.Extra < 2 && SpriteDisplay.TryGet(s.Number, out var rel)) how = $"static-table ({rel.Length} tiles)";
            else { var oam = SpriteRender.Capture(rom, s); how = oam is null ? "CAPTURE NULL (badge)" : $"captured {oam.Count}" + (pixiCustom ? " [PIXI]" : ""); }
            string eb = s.ExtraBytes is null ? "" : " eb=" + Convert.ToHexString(s.ExtraBytes);
            Console.WriteLine($"  #{s.Number:X2} extra{s.Extra} scr{s.Screen:X2} x{s.XNibble} y{s.Y:X2}{eb}  -> {how}");
        }
        return 0;
    }

    // --lmspritemap16 <Lunar Magic.exe> <out.bin> : take Lunar Magic's default sprite Map16 out of
    // its executable — how src/data/SpriteMap16.bin was made (from Lunar Magic 3.40).
    public static int LmSpriteMap16(string[] args, int i)
    {
        if (SpriteMap16.FindInLunarMagic(File.ReadAllBytes(args[i + 1])) is not { } table)
        {
            Console.WriteLine("no sprite Map16 table found");
            return 1;
        }
        File.WriteAllBytes(args[i + 2], table);
        Console.WriteLine($"wrote {args[i + 2]}: {table.Length / 8:X} tiles");
        return 0;
    }

    // --spritemap16png <rom> <levelHex> <out.png> : every sprite Map16 tile, 16 to a row, in the
    // level's sprite GFX and palettes (debug — for checking the table against Lunar Magic's).
    public static int SpriteMap16Png(string[] args, int i)
    {
        var rom = Rom.Load(args[i + 1]);
        int lvl = Convert.ToInt32(args[i + 2], 16);
        var h = LevelParser.Parse(rom, lvl).Header;
        var tiles = SpriteRender.LoadMap16Tiles(rom, SpriteRender.ResolveSpFiles(rom, h, lvl));
        var pal = Palette.Load(rom, h, lvl);
        const int W = 16 * 18, H = SpriteMap16.Count / 16 * 18;
        var img = new uint[W * H];
        Array.Fill(img, 0xFF404040);
        var d = new PixiConfig.Display();
        for (int n = 0; n < SpriteMap16.Count; n++)
        {
            d.Tiles = [new PixiConfig.Tile(0, 0, n)];
            SpriteRender.Draw(img, W, H, SpriteMap16.Oam(d, [], n % 16 * 18 + 1, n / 16 * 18 + 1), tiles, pal);
        }
        Png.Write(args[i + 3], img, W, H);
        Console.WriteLine($"wrote {args[i + 3]}");
        return 0;
    }

    // --tilepng <rom> <levelHex> <tileHex> <out.png> : render one Map16 tile across the 4
    // animation phases (debug — for eyeballing animated-tile decode, e.g. munchers).
    public static int TilePng(string[] args, int tpng)
    {
        var rom = Rom.Load(args[tpng + 1]);
        int lvl = Convert.ToInt32(args[tpng + 2], 16);
        int tile = Convert.ToInt32(args[tpng + 3], 16);
        string outp = args[tpng + 4];
        var h = LevelParser.Parse(rom, lvl).Header;
        int scale = 8;
        var img = new uint[64 * scale * 16 * scale];   // 4 phases across, 16px tall, scaled
        for (int ph = 0; ph < 4; ph++)
        {
            var cache = Map16.ComposeAll(rom, h, lvl, ph);
            var t = cache[tile];
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++)
                    for (int sy = 0; sy < scale; sy++)
                        for (int sx = 0; sx < scale; sx++)
                            img[(y * scale + sy) * 64 * scale + (ph * 16 + x) * scale + sx] = t[y * 16 + x];
        }
        Png.Write(outp, img, 64 * scale, 16 * scale);
        Console.WriteLine($"wrote {outp}: Map16 {tile:X3} across 4 phases");
        return 0;
    }

    // --map16def <rom> <levelHex> <tileHex> : print a Map16 tile's 4 8x8 tiles (flip/palette).
    public static int Map16Def(string[] args, int m16)
    {
        var rom = Rom.Load(args[m16 + 1]);
        int lvl = Convert.ToInt32(args[m16 + 2], 16);
        int tile = Convert.ToInt32(args[m16 + 3], 16);
        int tileset = LevelParser.Parse(rom, lvl).Header.Tileset;
        var defPtr = Map16.BuildDefPointers(rom, tileset);
        var d = tile < 0x200 ? Map16.Definition(rom, defPtr, tile) : Map16.LmExtendedDef(rom, tile);
        Console.WriteLine($"Map16 {tile:X3} (tileset {tileset}, RomBpp {Gfx.RomBpp(rom)}): 8x8 tiles [" +
            string.Join(" ", d.Select(w => $"{w.Tile:X3}{(w.FlipX ? "h" : "")}{(w.FlipY ? "v" : "")} p{w.Palette}")) + "]");
        return 0;
    }

    // --exanim <rom> <levelHex> : dump a level's LM ExAnimation slots (CONTRACT §12e).
    public static int DumpExAnim(string romPath, int level)
    {
        var rom = Rom.Load(romPath);
        var slots = ExAnimation.ReadLevel(rom, level);
        Console.WriteLine($"Level {level:X3}: {slots.Count} ExAnimation slot(s)");
        foreach (var s in slots) Console.WriteLine("  " + DescribeSlot(s));
        return 0;
    }

    // --owexanim <rom> [submapHex [plant]] : the overworld's ExAnimation lists, from LM's own
    // overworld table (Rom.LmOwExAnimBase) — the dump `--exanim` gives a level.
    public static int OwExAnim(string romPath, int submap, bool plant)
    {
        var rom = Rom.Load(romPath);
        if (rom.LmOwExAnimBase < 0) { Console.WriteLine("no overworld ExAnimation hack in this ROM"); return 1; }
        Console.WriteLine($"overworld ExAnimation table at ${rom.LmOwExAnimBase:X6}");
        if (plant)
        {
            var slot = new ExAnimation.Slot(0, 1, ExAnimation.TriggerNone, 2, 0x1000, [0xAD00, 0xAD20], 0);
            if (rom.WriteSubmapExAnim(submap, [slot], 0) is { } err) { Console.WriteLine(err); return 1; }
            RatsWriter.SaveAs(rom, romPath);
            Console.WriteLine($"planted a slot on submap {submap} and saved");
        }
        foreach (int m in submap < 0 || plant ? Enumerable.Range(0, Overworld.Submaps) : [submap])
        {
            var slots = ExAnimation.ReadSubmap(rom, m);
            Console.WriteLine($"  submap {m}: {slots.Count} slot(s)");
            foreach (var s in slots) Console.WriteLine("    " + DescribeSlot(s) + $"  ow src {s.OwSrcTile(0):X3}");
        }
        return 0;
    }

    // --disasm <rom> <snesHex> [count] [--m8] [--x8] : disassemble from a SNES address.
    public static int Disassemble(string[] args, int dsi)
    {
        var rom = Rom.Load(args[dsi + 1]);
        int snes = Convert.ToInt32(args[dsi + 2], 16);
        int count = int.TryParse(args.ElementAtOrDefault(dsi + 3), out var c) ? c : 40;
        Console.Write(Disasm.Dis(rom, snes, count, args.Contains("--m8"), args.Contains("--x8")));
        return 0;
    }

    // --gen-spritedisplay [rom] [out.json] : regenerate the static sprite display table.
    public static int GenSpriteDisplay(string[] args, int si)
    {
        var rom = Rom.Load(args.ElementAtOrDefault(si + 1) ?? ReferenceRoms.Vanilla);
        string outp = args.ElementAtOrDefault(si + 2) ?? @"src\Data\SpriteDisplay.json";
        File.WriteAllText(outp, SpriteDisplay.Generate(rom));
        var parsed = SpriteDisplay.Parse(File.ReadAllText(outp));
        Console.WriteLine($"wrote {outp}: {parsed.Count} sprite entries, " +
                          $"{parsed.Values.Sum(v => v.Oam.Length)} OAM tiles, " +
                          $"{parsed.Values.Count(v => v.Req.Any(r => r.Length > 0))} with GFX requirements");
        return 0;
    }

    private static int CompileMml(string path, int baseAddress)
    {
        var song = Music.MmlParser.Parse(File.ReadAllText(path));
        var result = Music.MmlCompiler.Compile(song, baseAddress);
        if (!result.Ok)
        {
            foreach (var d in result.Diagnostics) Console.WriteLine($"ERROR {d}");
            return 1;
        }
        Console.WriteLine(string.Join(' ', result.Bytes.Select(b => b.ToString("X2"))));
        return 0;
    }

    /// <summary>An .spc played by the interpreter and <see cref="SpcDsp"/> for some seconds, written as a .wav.</summary>
    private static int SpcWav(string path, double seconds, string wav)
    {
        var cpu = Spc700.FromSpc(SpcFile.Parse(File.ReadAllBytes(path)));
        cpu.DspWrites = null;
        _ = new SpcDsp(cpu) { Muted = Convert.ToInt32(Environment.GetEnvironmentVariable("PIPEDREAM_MUTE") ?? "0", 16) };
        File.WriteAllBytes(wav, SpcDsp.Wav(SpcDsp.Render(cpu, (int)(seconds * 32000))));
        return 0;
    }

    private static int SpcEvents(string path, double seconds)
    {
        // A ROM instead of an .spc: SMW's own sound engine, as the game uploads it at power-on (the oracle for sound effects).
        var cpu = path.EndsWith(".smc", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".sfc", StringComparison.OrdinalIgnoreCase)
            ? new Spc700 { Pc = Music.SmwSound.VanillaEntry, Sp = 0xEF }
            : Spc700.FromSpc(SpcFile.Parse(File.ReadAllBytes(path)));
        if (cpu.Pc == Music.SmwSound.VanillaEntry && !path.EndsWith(".spc")) Array.Copy(Music.SmwSound.VanillaAram(Rom.Load(path)), cpu.Ram, 0x10000);
        var last = new Dictionary<int, byte>(cpu.Dsp.Select((b, i) => KeyValuePair.Create(i, b)));   // the state before the run
        // PIPEDREAM_POKES="1.0:1=02,1.017:1=00": at each time (seconds), set an input port, as the main CPU would.
        var pokes = (Environment.GetEnvironmentVariable("PIPEDREAM_POKES") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => { var a = p.Split(':', '='); return (At: (long)(double.Parse(a[0]) * 1_024_000), Port: int.Parse(a[1]), Value: Convert.ToByte(a[2], 16)); })
            .OrderBy(p => p.At).ToList();
        SpcTrace t;
        if (pokes.Count == 0) t = SpcTrace.Run(cpu, (long)(seconds * 1_024_000));
        else
        {
            t = new SpcTrace();
            long done = 0;
            bool first = true;
            foreach (var (at, port, value) in pokes.Append((At: (long)(seconds * 1_024_000), Port: -1, Value: (byte)0)))
            {
                if (!first && Environment.GetEnvironmentVariable("PIPEDREAM_READS") is not null && cpu.ReadCounts is null) cpu.ReadCounts = new int[0x10000];
                first = false;
                var part = SpcTrace.Run(cpu, at - done);
                t.Append(part, done);
                done = at;
                if (port >= 0) cpu.FromCpu[port] = value;
            }
        }
        var lines = new List<(long, string)>();
        foreach (var (c, r, v) in t.Global)
        {
            if (last.TryGetValue(r, out byte old) && old == v) continue;
            lines.Add((c, $"t={c,9} DSP {r:X2}={v:X2}"));
            last[r] = v;
        }
        lines.AddRange(t.KeyOns.Select(k => (k.Cycle, k.ToString())));
        if (Environment.GetEnvironmentVariable("PIPEDREAM_SPCVOICE") is { } vs)          // the voice's own registers too (vibrato, fades)
        {
            int v = int.Parse(vs);
            lines.AddRange(t.Voice.Where(w => w.Reg >> 4 == v && (w.Reg & 0x0F) < 4).Select(w => (w.Cycle, $"t={w.Cycle,9} V{v} {w.Reg & 0x0F:X} {w.Value:X2}")));
        }
        lines.AddRange(t.KeyOffs.Select(k => (k.Cycle, $"t={k.Cycle,9} KOFF {k.Mask:X2}")));
        lines.AddRange(t.Ports.Select(p => (p.Cycle, $"t={p.Cycle,9} PORT{p.Port} {p.Value:X2}")));
        foreach (var (_, text) in lines.OrderBy(l => l.Item1)) Console.WriteLine(text);
        if (cpu.Halted) Console.WriteLine($"HALTED at PC {cpu.Pc:X4}");
        if (Environment.GetEnvironmentVariable("PIPEDREAM_READS") is { } rr)          // "from-to": RAM read after the pokes, as address ranges
        {
            var counts = cpu.ReadCounts!;
            var runs = new List<string>();
            for (int a = 0x200; a < 0x10000; a++)
                if (counts[a] > 0) { int b = a; while (b + 1 < 0x10000 && counts[b + 1] > 0) b++; runs.Add($"{a:X4}-{b:X4}"); a = b; }
            Console.WriteLine("READS " + string.Join(" ", runs));
        }
        return 0;
    }
}
