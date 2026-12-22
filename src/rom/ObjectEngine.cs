namespace PipeDream;

/// <summary>
/// Expands a parsed <see cref="Level"/> into a Map16 grid by replicating the SMW object
/// handlers (bank 0D). See reference/CONTRACT.md §4a/§4b. Currently implements the two
/// shared families (rectangle fill + single-tile lookup); other object families place a
/// marker tile (bit 0x8000 set) until their handlers are ported.
/// </summary>
public static class ObjectEngine
{
    // Object-number bit distinguishing a not-yet-implemented placeholder from a real tile.
    public const int Marker = 0x8000;

    /// <summary>
    /// Expand a level's object stream by EXECUTING the ROM's own loader + handlers
    /// (`LoadLevelData` $0585FF) in a small 65816 interpreter, then reading back the
    /// tilemap planes. Tiles are correct by construction for every object, every tileset,
    /// and LM's custom handlers. Falls back to the hand-ported engine on emulation failure.
    /// </summary>
    public static Map16Grid Render(Rom rom, Level level)
    {
        int rows = rom.LevelHeightRows(level.Number);
        try { return RenderEmulated(rom, level.Header, level.DataPointer, layer: 0, rows); }
        catch { return PortedObjectEngine.Render(rom, level.Header, level.Objects, rows); }
    }

    /// <summary>Layer-2 object stream via the same emulation ($1933 = 1).</summary>
    public static Map16Grid? RenderLayer2(Rom rom, LevelHeader header, int levelNum)
    {
        if (rom.Layer2IsBackground(levelNum)) return null;
        int rows = rom.LevelHeightRows(levelNum);
        try { return RenderEmulated(rom, header, rom.Layer2Pointer(levelNum), layer: 1, rows); }
        catch
        {
            var objs = LevelParser.ParseLayer2(rom, levelNum);
            return objs is null ? null : PortedObjectEngine.Render(rom, header, objs, rows);
        }
    }

    // Debug hook. Per-thread because readers (tests) render and inspect on one thread while
    // xUnit runs other classes' renders in parallel — a plain static gets overwritten mid-test.
    [ThreadStatic] public static Cpu65816? LastCpu;

    /// <summary>Instruction budget for one-object probe/preview renders — a solo object
    /// legitimately needs well under a million; a runaway handler (e.g. a DM16 number fed
    /// a stream without its tile bytes) should fail fast, not hang for seconds.</summary>
    public const int SoloBudget = 2_000_000;

    /// <summary>
    /// Render an edited object list by encoding it and running the ROM loader against the
    /// stream injected into RAM (bank $7F, below the $C800 high plane) — so edits use the
    /// same accurate emulated engine as the ROM's own data. `encoded` = LevelEncoder.Encode output
    /// (5-byte header + objects + 0xFF terminator).
    /// </summary>
    public static Map16Grid RenderEmulatedStream(Rom rom, LevelHeader header, byte[] encoded, int layer,
                                                 int maxInstructions = 30_000_000, int heightRows = VanillaRows)
        => RenderEmulatedStream(rom, header, encoded, layer, null, out _, out _, maxInstructions, heightRows);

    /// <summary>Rows per horizontal screen column in a vanilla level: 27 (0x1B0 bytes). LM's
    /// level height makes this per level (<see cref="LunarMagic.LevelHeightRows"/>).</summary>
    public const int VanillaRows = 27;

    public static Map16Grid RenderEmulatedStream(Rom rom, LevelHeader header, byte[] encoded, int layer,
                                                 ushort[]? streamOwner, out Map16Grid? owners)
        => RenderEmulatedStream(rom, header, encoded, layer, streamOwner, out owners, out _);

    /// <summary>
    /// Same, additionally attributing every tile to the stream record(s) that wrote it.
    /// <paramref name="streamOwner"/> maps encoded byte offset → record id (0 = none);
    /// <paramref name="owners"/> gets each cell's LAST writer id (0/Empty = untouched),
    /// i.e. the topmost object — what click-selection wants. <paramref name="stacks"/>
    /// gets each written cell's FULL writer history bottom→top (key = y*Width+x) — the
    /// z-order under a cell; overlap isn't stored in the ROM, stream order is z-order.
    /// </summary>
    public static Map16Grid RenderEmulatedStream(Rom rom, LevelHeader header, byte[] encoded, int layer,
                                                 ushort[]? streamOwner, out Map16Grid? owners,
                                                 out Dictionary<int, ushort[]>? stacks,
                                                 int maxInstructions = 30_000_000, int heightRows = VanillaRows)
    {
        var cpu = new Cpu65816(rom);
        LastCpu = cpu;
        FillBlankSky(cpu);
        encoded.AsSpan(0, Math.Min(encoded.Length, 0xC000)).CopyTo(cpu.Ram7F);
        if (streamOwner is not null)
        {
            cpu.StreamOwner = streamOwner;
            cpu.Owner7E = new ushort[0x10000];
            cpu.Owner7F = new ushort[0x10000];
            cpu.WriteLog = new();
        }
        return RenderEmulatedCore(rom, cpu, header, 0x7F0000, layer, out owners, out stacks, maxInstructions, heightRows);
    }

    public static Map16Grid RenderEmulated(Rom rom, LevelHeader header, int dataPtrSnes, int layer, int heightRows = VanillaRows)
    {
        var cpu = new Cpu65816(rom);
        LastCpu = cpu;
        FillBlankSky(cpu);
        return RenderEmulatedCore(rom, cpu, header, dataPtrSnes, layer, out _, out _, 30_000_000, heightRows);
    }

    /// <summary>Tilemap init as at $058074: low planes 0x25, high planes 0x00.</summary>
    private static void FillBlankSky(Cpu65816 cpu)
    {
        for (int i = 0; i < 0x3800; i++) cpu.At(0x7EC800 + i) = 0x25;
    }

    // Vanilla mode → per-screen plane-table address (bank 00), per layer. LM-saved ROMs
    // repoint some modes' entries into RAM tables that LM's init builds during level load;
    // we don't run that init, so we pre-fill that RAM with the vanilla tables (the game's
    // tilemap RAM layout is fixed — the rest of the engine depends on it). Dumped from a
    // clean ROM: $00BDA8/$00BDE8 (low plane, layer 0/1), $00BE28/$00BE68 (high plane).
    private static readonly ushort[][] VanillaLoMap =
    {
        new ushort[] { 0xBAD8,0xBAD8,0xBAD8,0xBB38,0xBB38,0xBB92,0xBB92,0xBBEC,0xBBEC,0x0000,0xBBEC,0x0000,0xBAD8,0xBBEC,0xBAD8,0xBAD8,
                       0x0000,0xBAD8,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0xBAD8,0xBAD8 },
        new ushort[] { 0xBB08,0xBB08,0xBB08,0xBB62,0xBB62,0xBBC2,0xBBC2,0xBC16,0xBC16,0x0000,0xBC16,0x0000,0xBB08,0xBC16,0xBB08,0xBB08,
                       0x0000,0xBB08,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0xBB08,0xBB08 },
    };
    private static readonly ushort[][] VanillaHiMap =
    {
        new ushort[] { 0xBC40,0xBC40,0xBC40,0xBCA0,0xBCA0,0xBCFA,0xBCFA,0xBD54,0xBD54,0x0000,0xBD54,0x0000,0xBC40,0xBD54,0xBC40,0xBC40,
                       0x0000,0xBC40,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0xBC40,0xBC40 },
        new ushort[] { 0xBC70,0xBC70,0xBC70,0xBCCA,0xBCCA,0xBD2A,0xBD2A,0xBD7E,0xBD7E,0x0000,0xBD7E,0x0000,0xBC70,0xBD7E,0xBC70,0xBC70,
                       0x0000,0xBC70,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0x0000,0xBC70,0xBC70 },
    };

    /// <summary>
    /// How many screens a layer's tilemap has. A horizontal level is that many columns of heightRows * 16
    /// bytes, carved out of the 0x3800-byte tilemap: 32 x 0x1B0 in vanilla, fewer but taller with
    /// LM's level height. Vertical caps at $1C bands ($C800+$1C*$200 = RAM end).
    /// Layer 2 data lives in the second half of that RAM ($00BB08: layer 1's screens 10-1F), so
    /// it has half the screens; past them its table runs into the next one and screens 1E/1F
    /// alias 00/01 — every layer-2 tile drew a second time 30 screens to the right.
    /// </summary>
    public static int Screens(bool vertical, int heightRows, int layer)
        => (vertical ? 0x1C : Math.Min(0x20, 0x3800 / (heightRows * 16))) >> layer;

    private static Map16Grid RenderEmulatedCore(Rom rom, Cpu65816 cpu, LevelHeader header, int dataPtrSnes, int layer,
                                                out Map16Grid? owners, out Dictionary<int, ushort[]>? stacks,
                                                int maxInstructions, int heightRows)
    {
        int stride = heightRows * 16;
        int data = dataPtrSnes + 5;                       // past the 5-byte header copy
        SeedLoader(rom, cpu, header, data, layer, stride);

        // $65 pointer may target ROM (real level) or $7F RAM (edited stream)
        byte first = (data >> 16) == 0x7F ? cpu.Ram7F[data & 0xFFFF] : rom.ReadByte(data);
        if (first != 0xFF)                                // empty level: nothing to run
            cpu.CallNear(0x05_85FF, maxInstructions);

        bool vertical = rom.IsVerticalMode(header.LevelMode);
        // Full canvas (LM parity): content can sit past header.Screens. The loader filled
        // untouched RAM with blank sky ($25).
        int screens = Screens(vertical, heightRows, layer);
        var (lowScr, highScr) = PlaneTables(rom, cpu, header, layer, screens);
        return ReadTilemap(cpu, lowScr, highScr, vertical, screens, stride, heightRows, out owners, out stacks);
    }

    /// <summary>The RAM the loader expects when the game calls it: the stream pointer, the header's
    /// fields, and what Lunar Magic's own level init would have built.</summary>
    private static void SeedLoader(Rom rom, Cpu65816 cpu, LevelHeader header, int data, int layer, int stride)
    {
        void W(int addr, byte v) => cpu.At(0x7E0000 | addr) = v;
        W(0x65, (byte)data); W(0x66, (byte)(data >> 8)); W(0x67, (byte)(data >> 16));
        W(0x1925, (byte)header.LevelMode);
        W(0x1931, (byte)header.Tileset);
        W(0x1930, (byte)header.BgPalette);
        W(0x192B, (byte)header.SpriteSet);
        W(0x5B, rom.ReadByte(0x058417 + (header.LevelMode & 0x1F)));   // VerticalTable
        W(0x1933, (byte)layer);
        // Every switch palace pressed ($1F27-$1F2A, green yellow blue red), as Lunar Magic draws a level: the switch
        // block objects lay the solid page-1 blocks then, the dotted page-0 outline otherwise ($0DB583, $0DB916).
        for (int i = 0; i < 4; i++) W(0x1F27 + i, 1);

        // LM-patched plane maps: mode entries repointed below $8000 reference RAM tables
        // that LM's init builds at level load. The emulated loader reads them via [$00],
        // so pre-fill that RAM from the vanilla tables (still present in the ROM).
        int hdrMode = header.LevelMode & 0x1F;
        for (int pl = 0; pl < 2; pl++)
        {
            int map = rom.ReadValue((pl == 0 ? 0x00BEA8 : 0x00BEAC) + layer * 2, 2);
            int scr = rom.ReadValue(map + hdrMode * 2, 2);
            int van = (pl == 0 ? VanillaLoMap : VanillaHiMap)[layer][hdrMode];
            if (scr == 0 || scr >= 0x8000 || van == 0) continue;   // ROM table: loader reads it fine
            if (stride == 0x1B0)
            {
                for (int i = 0; i < 0x20 * 3; i++)
                    cpu.Bus(0, scr + i) = rom.ReadByte(van + i);
                continue;
            }
            // A taller level: what LM's init ($8E65 in block B) computes — the vanilla table's
            // first pointer, then one column stride per screen.
            int first = rom.ReadValue(van, 3);
            for (int s = 0; s < 0x20; s++)
            {
                int p = first + s * stride;
                cpu.Bus(0, scr + s * 3) = (byte)p;
                cpu.Bus(0, scr + s * 3 + 1) = (byte)(p >> 8);
                cpu.Bus(0, scr + s * 3 + 2) = (byte)(p >> 16);
            }
        }

        // LM also patches the screen-step primitives (CODE_0DA95B / $0DA9D6 / $0DA9EF)
        // to add a stride from its RAM word $13D7 instead of the hardcoded vanilla +$1B0
        // (again built by LM's init). Seed the stride; harmless on clean ROMs.
        W(0x13D7, (byte)stride); W(0x13D8, (byte)(stride >> 8));
    }

    /// <summary>A 24-bit pointer the CPU sees at <paramref name="snes"/>.</summary>
    private static int Pointer(Cpu65816 cpu, int snes)
        => cpu.Read(snes >> 16, snes) | cpu.Read(snes >> 16, snes + 1) << 8 | cpu.Read(snes >> 16, snes + 2) << 16;

    /// <summary>Where the low and high planes' per-screen pointer tables are, after the loader ran.</summary>
    private static (int Low, int High) PlaneTables(Rom rom, Cpu65816 cpu, LevelHeader header, int layer, int screens)
    {
        // Per-screen plane-pointer tables (24-bit addresses, 3 bytes/screen), from the
        // static tables at $00BEA8/$00BEAC (vanilla). If those are dead (a LM-patched
        // loader relocates them), fall back to the pointers the emulated loader itself
        // left in scratch $00-$02 (low plane) / $0D-$0F (high) — set fresh for every
        // object (CODE_058676) — validated across all screens since handlers may clobber.

        // The level's tilemap: work RAM, or on SA-1 the pack's BW-RAM banks.
        bool TilemapBank(int bank) => bank is 0x7E or 0x7F || (rom.Map is Sa1Map && bank is 0x40 or 0x41);
        bool ValidTbl(int tbl, int entries)
        {
            if (tbl == 0) return false;
            for (int s = 0; s < entries; s++)
                if (!TilemapBank(Pointer(cpu, tbl + s * 3) >> 16)) return false;
            return true;
        }
        int mode = header.LevelMode & 0x1F;
        int lowScr = rom.ReadValue(rom.ReadValue(0x00BEA8 + layer * 2, 2) + mode * 2, 2);
        int highScr = rom.ReadValue(rom.ReadValue(0x00BEAC + layer * 2, 2) + mode * 2, 2);
        if (!ValidTbl(lowScr, 1) || !ValidTbl(highScr, 1))
        {
            lowScr = cpu.At(0x7E0000) | cpu.At(0x7E0001) << 8 | (cpu.At(0x7E0002) << 16);
            highScr = cpu.At(0x7E000D) | cpu.At(0x7E000E) << 8 | (cpu.At(0x7E000F) << 16);
            if (!ValidTbl(lowScr, screens) || !ValidTbl(highScr, screens))
                throw new InvalidOperationException("no valid plane tables (vanilla static + loader scratch both dead)");
        }
        return (lowScr, highScr);
    }

    /// <summary>Read the finished tilemap back out of RAM into a grid — with, on a tracked render,
    /// each cell's last writer and its full writer history.</summary>
    private static Map16Grid ReadTilemap(Cpu65816 cpu, int lowScr, int highScr, bool vertical, int screens, int stride,
                                         int heightRows, out Map16Grid? owners, out Dictionary<int, ushort[]>? stacks)
    {
        var g = new Map16Grid(vertical ? 32 : screens * 16, vertical ? screens * 16 : heightRows);
        owners = cpu.Owner7E is not null ? new Map16Grid(g.Width, g.Height) : null;
        stacks = cpu.WriteLog is not null ? new Dictionary<int, ushort[]>() : null;
        var history = cpu.WriteLog is { } log ? new WriterHistory(log) : null;
        for (int s = 0; s < screens; s++)
        {
            int lo = Pointer(cpu, lowScr + s * 3);        // tables may live in RAM on LM ROMs
            int hi = Pointer(cpu, highScr + s * 3);
            // A vertical screen is 2 x 0x100 bytes (left/right halves); a horizontal column is
            // `stride` bytes read linearly, 16 per row.
            int bytes = vertical ? 0x200 : stride;
            for (int i = 0; i < bytes; i++)
            {
                int half = i >> 8, pos = i & 0xFF;
                int rx = pos & 0x0F, ry = pos >> 4;
                int cx, cy;
                if (vertical)
                {
                    // Vertical: screen = a 16-row band; +0x100 = the RIGHT 16 columns
                    // (loader: "high coordinate" INC $6C = right half, $0585BD swap).
                    cx = half * 16 + rx;
                    cy = s * 16 + ry;
                }
                else
                {
                    cx = s * 16 + (i & 0x0F); cy = i >> 4;
                }
                g.Set(cx, cy, cpu.Bus(lo >> 16, lo + i) | cpu.Bus(hi >> 16, hi + i) << 8);
                if (owners is null) continue;
                int loAddr = (lo + i) & 0xFFFF;                                  // low plane: always written
                bool plane7F = (lo >> 16) is 0x7F or 0x41;
                owners.Set(cx, cy, (plane7F ? cpu.Owner7F! : cpu.Owner7E!)[loAddr]);
                if (history?.At(plane7F, loAddr) is { } ids) stacks![cy * g.Width + cx] = ids;
            }
        }
        return g;
    }

    /// <summary>
    /// Every record that wrote each tilemap address, bottom→top, consecutive duplicates collapsed.
    /// The log's entries are chained per address through two flat arrays: a render logs thousands of
    /// writes and an object drag renders on every step, so a list per address was most of its cost.
    /// </summary>
    private sealed class WriterHistory
    {
        private readonly List<(int Bank, int Addr, ushort Id)> log;
        private readonly int[] last = new int[0x20000];     // address → its newest entry + 1, 0 = never written
        private readonly int[] previous;                    // entry → the same address's one before it, + 1
        private readonly List<ushort> found = [];

        public WriterHistory(List<(int Bank, int Addr, ushort Id)> log)
        {
            this.log = log;
            previous = new int[log.Count];
            for (int i = 0; i < log.Count; i++)
            {
                ref int newest = ref last[(log[i].Bank == 0x7F ? 0x10000 : 0) | log[i].Addr];
                if (newest != 0 && log[newest - 1].Id == log[i].Id) continue;
                previous[i] = newest;
                newest = i + 1;
            }
        }

        public ushort[]? At(bool plane7F, int addr)
        {
            int e = last[(plane7F ? 0x10000 : 0) | addr];
            if (e == 0) return null;
            found.Clear();
            for (; e != 0; e = previous[e - 1]) found.Add(log[e - 1].Id);
            found.Reverse();
            return [.. found];
        }
    }

    /// <summary>Handler address for an object in a tileset, from the ROM's dispatch tables.</summary>
    public static int Handler(Rom rom, int tileset, int obj)
    {
        int dispatcher = rom.ReadValue(0x0DA41E + (tileset & 0x0F) * 3, 3);
        return rom.ReadValue(dispatcher + 0x0A + (obj - 1) * 3, 3);
    }

    // ---- resizability: which byte3 bits drive which axis ----

    /// <summary>Where an axis's size lives in byte3: a nibble, the whole byte (linear
    /// objects whose full byte is a length), or nowhere (fixed-size / subtype-only).</summary>
    public enum SizeSrc { None, Lo, Hi, Byte }
    public readonly record struct ObjResize(SizeSrc W, SizeSrc H);

    /// <summary>
    /// Learn empirically which byte3 nibble grows which axis: render the object solo at
    /// byte3 0x00 / 0x01 / 0x10 and compare footprint bboxes. Covers the real families —
    /// rect nibbles (most objects), full-byte length (both probes grow the same axis),
    /// diagonal slopes (one nibble grows both axes → both map to it), and subtype-only
    /// bytes (no growth → not resizable). Works unchanged for LM custom handlers since
    /// it runs the ROM's own code. Falls back to plain rect if emulation fails.
    /// </summary>
    public static ObjResize ProbeResize(Rom rom, Level level, int num)
    {
        if (SoloBBox(rom, level, num, 0x00) is not { } s0 ||
            SoloBBox(rom, level, num, 0x01) is not { } sl ||
            SoloBBox(rom, level, num, 0x10) is not { } sh)
            return new(SizeSrc.Lo, SizeSrc.Hi);
        bool loW = sl.w > s0.w, loH = sl.h > s0.h, hiW = sh.w > s0.w, hiH = sh.h > s0.h;
        return new(loW && hiW ? SizeSrc.Byte : loW ? SizeSrc.Lo : hiW ? SizeSrc.Hi : SizeSrc.None,
                   loH && hiH ? SizeSrc.Byte : loH ? SizeSrc.Lo : hiH ? SizeSrc.Hi : SizeSrc.None);
    }

    /// <summary>Footprint bbox of one object rendered alone (owner-tracked, no baseline diff needed).</summary>
    public static (int w, int h)? SoloBBox(Rom rom, Level level, int num, int b3)
        => SoloBounds(rom, level, level.Header, num, b3, 4, 10) is not { } b ? null
         : b.x1 < 0 ? (0, 0) : (b.x1 - b.x0 + 1, b.y1 - b.y0 + 1);

    /// <summary>How many cells an object covers rightwards and downwards, counting the one it is placed at.
    /// Drawn from the top row, so a tall one does not run off a column's end and into the next, and as a
    /// horizontal level: a vertical one breaks an object at every 16th cell, which is not its size.</summary>
    public static (int W, int H)? SoloReach(Rom rom, Level level, int num, int b3)
        => SoloBounds(rom, level, level.Header with { LevelMode = 0 }, num, b3, 4, 0) is not { } b
         ? null : (Math.Max(1, b.x1 - 3), Math.Max(1, b.y1 + 1));

    /// <summary>The cells an object at (<paramref name="cx"/>, <paramref name="cy"/>) of the first screen
    /// writes, x1 = -1 when none; null when the engine cannot run it.</summary>
    private static (int x0, int y0, int x1, int y1)? SoloBounds(Rom rom, Level level, LevelHeader header, int num, int b3,
                                                                       int cx, int cy)
    {
        var one = new List<LevelObject> { new LevelObject(false, num, 0, 0, 0, b3, -1).AtCell(cx, cy, rom.IsVerticalMode(header.LevelMode)) };
        var offsets = new List<int>();
        byte[] enc = LevelEncoder.Encode(level, one, offsets);
        var so = new ushort[enc.Length];
        for (int b = offsets[0]; b < enc.Length - 1; b++) so[b] = 1;
        try
        {
            RenderEmulatedStream(rom, header, enc, 0, so, out var owners, out _, SoloBudget);
            if (owners is null) return null;
            int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
            for (int y = 0; y < owners.Height; y++)
                for (int x = 0; x < owners.Width; x++)
                    if (owners.Get(x, y) == 1)
                    {
                        x0 = Math.Min(x0, x); y0 = Math.Min(y0, y);
                        x1 = Math.Max(x1, x); y1 = Math.Max(y1, y);
                    }
            return (x0, y0, x1, y1);
        }
        catch { return null; }
    }

    public static int SizeOf(int b3, SizeSrc s) => s switch
    { SizeSrc.Lo => (b3 & 0x0F) + 1, SizeSrc.Hi => (b3 >> 4) + 1, SizeSrc.Byte => b3 + 1, _ => 1 };

    public static int MaxSize(SizeSrc s) => s switch { SizeSrc.Byte => 256, SizeSrc.None => 1, _ => 16 };

    public static int WithSize(int b3, SizeSrc s, int size) => s switch
    {
        SizeSrc.Lo => (b3 & 0xF0) | (Math.Clamp(size, 1, 16) - 1),
        SizeSrc.Hi => (b3 & 0x0F) | ((Math.Clamp(size, 1, 16) - 1) << 4),
        SizeSrc.Byte => Math.Clamp(size, 1, 256) - 1,
        _ => b3,
    };
}
