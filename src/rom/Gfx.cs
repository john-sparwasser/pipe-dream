namespace PipeDream;

/// <summary>
/// GFX file access + LC_LZ2 decompression (SMW's native format). Ported from the ROM
/// decompressor at $00B8DE; pointer tables at $00B992/$00B9C4/$00B9F6. See CONTRACT.md §6a.
/// </summary>
public static class Gfx
{
    public const int PtrLow = 0x00B992, PtrHigh = 0x00B9C4, PtrBank = 0x00B9F6, Count = 0x32;

    /// <summary>LM's ExGFX 0x80-0xFF pointer table (3 bytes/file) — fixed address (CONTRACT §7d).</summary>
    public const int ExGfx80Table = 0x0FF600;

    /// <summary>
    /// Vanilla files that are NOT 3bpp tile-planar, and so must never be converted to 4bpp —
    /// a blanket "convert every file" would silently corrupt each of these, because the game
    /// reads them with a routine that is not the tile uploader:
    ///   0x27        Mode 7 (boss rooms). $00AB42 expands 3-bits-per-pixel to 8bpp indices
    ///               through the shifter at $00ABC4; consumes 0xC00 but is not tile-packed.
    ///   0x28-0x2B   layer-3 tiles, 2bpp (16 B/tile). $00A993 streams 0x800/file straight out.
    ///   0x2F        2bpp. $00955E streams 0x400.
    ///   0x32-0x33   the boot-time blobs, LM's numbering: 0x32 = Mario's sheet (raw 4bpp);
    ///               0x33 = the animated tiles AN1 — 3bpp on vanilla, expanded by its own reader
    ///               at $00B8AD into $7E7D00; four planes decompressed straight there from prep
    ///               v25 (LM's $00B895), which is the conversion this predicate is NOT about.
    ///               Neither is reachable through the pointer tables at all (their addresses are
    ///               the fixed operands at $00B88B/$00B8D8/$00B890 — vanilla's bank 08, one RATS
    ///               block from v25).
    /// Everything else below <see cref="Count"/> is FG/BG/sprite tile data that goes through
    /// the expand-upload, which prep v4 teaches to read four planes.
    /// </summary>
    public static bool IsTilePlanar3Bpp(int file)
        => file is not (0x27 or 0x2F or (>= 0x28 and <= 0x2B) or 0x32 or 0x33);

    /// <summary>
    /// 24-bit SNES source address of a compressed GFX/ExGFX file, or -1 (0x7F = skip slot,
    /// or ExGFX file not inserted). 0x00-0x33 vanilla tables; 0x80-0xFF LM table at $0FF600
    /// (only meaningful when LM's loader is installed — on vanilla/prepped ROMs those bytes
    /// are arbitrary data); 0x100+ LM table located per-ROM (CONTRACT §7d).
    /// </summary>
    public static int SourceSnes(Rom rom, int file)
    {
        if (file < Count)
        {
            int lo = rom.Data[rom.FileOffset(PtrLow) + file];
            int hi = rom.Data[rom.FileOffset(PtrHigh) + file];
            int bk = rom.Data[rom.FileOffset(PtrBank) + file];
            return (bk << 16) | (hi << 8) | lo;
        }
        int ptr = file switch
        {
            // The two boot-time blobs are not table-addressed: their pointers are the fixed
            // operands the loader at $00B888/$00B8D7 carries. LM numbers them GFX32 = Mario's
            // sheet (raw 4bpp once decompressed), GFX33 = the animated tiles (AN1, $7E:7D00).
            0x32 => rom.ReadByte(0x00B890) << 16 | rom.ReadValue(0x00B8D8, 2),
            0x33 => rom.ReadByte(0x00B890) << 16 | rom.ReadValue(0x00B88B, 2),
            < 0x80 => -1,                                                    // 0x34-0x7F invalid/skip
            < 0x100 => rom.HasLmGfxLoader ? rom.ReadValue(ExGfx80Table + (file - 0x80) * 3, 3) : -1,
            _ => rom.LmExGfxBase < 0 ? -1 : rom.ReadValue(rom.LmExGfxBase + (file - 0x100) * 3, 3),
        };
        return ptr <= 0 || ptr == 0xFFFFFF ? -1 : ptr;
    }

    public static byte[] DecompressFile(Rom rom, int file)
        => Lz2Decompress(rom.Data, rom.FileOffset(SourceSnes(rom, file)));

    /// <summary>DecompressFile with a per-ROM cache (GFX data is immutable per ROM;
    /// recompose paths re-read the same files constantly). Project imports
    /// (Rom.ImportedGfx, already raw planar) win over the ROM's files — checked before
    /// the cache so a re-import can't serve a stale/negative entry. Null = absent/corrupt
    /// file. Locked: the phase composes run on parallel workers.</summary>
    public static byte[]? Cached(Rom rom, int file)
    {
        lock (rom.GfxFileCache)
        {
            if (rom.ImportedGfx.TryGetValue(file, out var imported)) return imported;
            if (rom.GfxFileCache.TryGetValue(file, out var hit)) return hit;
            byte[]? data = null;
            if (file is >= 0x60 and <= 0x63)
            {
                // ExAnimation source files: raw in a RATS block, sized by its tag.
                int at = rom.LmAltExGfx(file - 0x60);
                if (at > 0)
                {
                    int fo = rom.FileOffset(at), n = (rom.Data[fo - 4] | rom.Data[fo - 3] << 8) + 1;
                    if (fo + n <= rom.Data.Length) data = rom.Data.AsSpan(fo, n).ToArray();
                }
                return rom.GfxFileCache[file] = data;
            }
            int src = SourceSnes(rom, file);
            if (src > 0) { try { data = Lz2Decompress(rom.Data, rom.FileOffset(src)); } catch { } }
            return rom.GfxFileCache[file] = data;
        }
    }

    /// <summary>Drop the decompressed-file cache. Call when Rom.ImportedGfx changes —
    /// a previously-missing id may be negative-cached, and consumers that copied decoded
    /// tiles rebuild through Cached on the next recompose.</summary>
    public static void InvalidateCache(Rom rom)
    {
        lock (rom.GfxFileCache) { rom.GfxFileCache.Clear(); rom.RomBppCache = -1; }
    }

    /// <summary>
    /// The bit-depth every GFX/ExGFX file in this ROM is stored at. It is NOT knowable from
    /// a single file's decompressed size — a partial ExGFX file (e.g. 64 tiles) is ambiguous
    /// (2048 bytes could be 128×2bpp, 85×3bpp, or 64×4bpp). But SMW stores ALL graphics at
    /// one depth ROM-wide: vanilla is 3bpp (a full 128-tile file = 3072 bytes), and Lunar
    /// Magic re-normalizes everything to 4bpp on save (full file = 4096). So probe a
    /// guaranteed-full base file (GFX00) and read the depth off its size.
    /// Cached on the Rom: the GFX editor asks every frame, and the answer can only change
    /// when the GFX cache is invalidated (SMW's depth is ROM-wide, and imports are
    /// normalized to it, so in practice it never changes at all).
    /// </summary>
    public static int RomBpp(Rom rom)
    {
        if (rom.RomBppCache > 0) return rom.RomBppCache;
        try { return rom.RomBppCache = DecompressFile(rom, 0).Length >= 4096 ? 4 : 3; }
        catch { return 3; }
    }

    /// <summary>
    /// The depth ONE file is stored at. <see cref="RomBpp"/> is the rule — SMW stores its
    /// graphics at a single depth and LM re-normalizes everything to 4bpp — but a handful of
    /// vanilla ids are read by routines that are not the tile uploader, and what THEY expect is
    /// fixed by the game's code rather than by the ROM's era. Those are exactly the ids
    /// <see cref="IsTilePlanar3Bpp"/> excludes, and the depth is not guessable from the file's
    /// size (0x800 bytes is 128 tiles of 2bpp, 85 of 3bpp or 64 of 4bpp — see
    /// <see cref="DetectBpp"/>), so it is read off that list instead of sniffed:
    ///   0x28-0x2B  layer-3 tiles, 2bpp — the status bar and the level's layer-3 scenery
    ///   0x2F       2bpp
    ///   0x32       Mario's sheet, raw 4bpp on a vanilla ROM
    ///   0x27       Mode 7, 3bpp — Lunar Magic's conversion leaves it too (0xC00 on every LM base)
    ///   0x33       AN1: 3bpp while vanilla's `$00B8AD` expander is what puts it at $7E7D00, four
    ///              planes once the blob decompresses straight there (LM's `$00B895` rewrite, prep
    ///              v25) — read off that operand, the one place either tool states it. Reading it
    ///              at the wrong depth garbles every animated tile in the level view.
    /// Neither of those two is tile-packed at all, so the depth only says how wide their rows
    /// are; the picker says what they actually hold.
    /// ExGFX (0x80+) follow the ROM: a user file's depth is normalised on import — EXCEPT where the
    /// slot it lands in fixes the depth instead, which is layer 3 (see <see cref="Layer3.Bpp"/>):
    /// a bin knows what a file cannot.
    /// </summary>
    public static int FileBpp(Rom rom, int file) => file switch
    {
        (>= 0x28 and <= 0x2B) or 0x2F => 2,
        0x32 or (>= 0x60 and <= 0x63) => 4,      // Mario's sheet and the ExAnimation source files are always 4bpp
        0x27 => 3,
        0x33 => rom.ReadValue(0x00B894, 2) == 0x7D00 ? 4 : 3,   // the blob's decompress destination
        _ => RomBpp(rom),
    };

    public static int TileBytes(int bpp) => bpp * 8;   // 2bpp=16, 3bpp=24, 4bpp=32

    /// <summary>
    /// Bit depth of a raw planar .bin, from its size. Exact full 128-tile files first
    /// (0x1000 = 4bpp, 0xC00 = 3bpp), then whole-tile divisibility — sizes divisible by
    /// both 32 and 24 (e.g. 0x600) resolve 4bpp, the LM-era convention. 0 = not a valid
    /// 3/4bpp planar file.
    /// </summary>
    public static int DetectBpp(byte[] data) => data.Length switch
    {
        0x1000 => 4,
        0xC00 => 3,
        > 0 when data.Length % 32 == 0 => 4,
        > 0 when data.Length % 24 == 0 => 3,
        _ => 0,
    };

    /// <summary>
    /// Convert raw planar tiles between 3bpp and 4bpp (DecodeTile's layout: planes 0/1
    /// row-interleaved in the first 16 bytes, then plane 2 packed one byte per row (3bpp)
    /// or planes 2/3 row-interleaved (4bpp)). 3→4 zero-fills plane 3; 4→3 drops it and
    /// reports via <paramref name="plane3Dropped"/> when nonzero data was discarded.
    /// </summary>
    public static byte[] NormalizeBpp(byte[] data, int fromBpp, int toBpp, out bool plane3Dropped)
    {
        plane3Dropped = false;
        if (fromBpp == toBpp) return data;
        int from = TileBytes(fromBpp), to = TileBytes(toBpp), n = data.Length / from;
        var outp = new byte[n * to];
        for (int t = 0; t < n; t++)
        {
            Array.Copy(data, t * from, outp, t * to, 16);      // planes 0/1: same layout both depths
            for (int row = 0; row < 8; row++)
                if (toBpp == 4)
                {
                    outp[t * to + 16 + row * 2] = data[t * from + 16 + row];
                }
                else
                {
                    outp[t * to + 16 + row] = data[t * from + 16 + row * 2];
                    plane3Dropped |= data[t * from + 16 + row * 2 + 1] != 0;
                }
        }
        return outp;
    }

    public const int ObjectGfxList = 0x00A92B;         // FG/BG GFX file list, indexed by tileset*4
    public const int SpriteGfxList = 0x00A8C3;         // sprite GFX file list, indexed by spriteset*4

    /// <summary>
    /// The FG 8×8 tile source for a level's tileset. SMW loads 4 GFX files into VRAM word
    /// addresses $0000/$0800/$1000/$1800 (DATA_00A9D6), so a Map16 word's tile number maps to
    /// slot = tile>>7, file = OBJECTGFXLIST[tileset*4 + slot] (see PrepLoadFGBG / $00AA22).
    /// Vanilla FG GFX are 3bpp. This resolves a tile number to its 64 palette-index pixels.
    /// </summary>
    public sealed class FgTiles
    {
        private static readonly byte[] Blank = new byte[64];
        // 8 pages of 0x80 8x8 tiles = tiles 0x000-0x3FF. Pages 0-3 are the vanilla FG/BG
        // slots; 4-5 are BG2/BG3, the two extra slots LM's VRAM patch adds (option_vram.htm:
        // "anything in slots BG2 and BG3 will not be loaded" without the patch). Pages 6-7
        // are the animated-tile region, filled by OverlayAnimatedTiles.
        private readonly byte[][][] slots = new byte[8][][];

        // Bypass record word per background page: FG1=w7, FG2=w6, BG1=w5, FG3=w4 (pages 0-3),
        // then BG2=w3, BG3=w2 (pages 4-5). CONTRACT §7d.
        private static readonly int[] BypassSlotWord = [7, 6, 5, 4, 3, 2];

        /// <summary>How far on in `$05B999`'s list a POW-dependent id's frames are while its POW runs: `$05:BB74`
        /// adds $26 to the id when the timer `$14AD,X` (X from `$05B97D`) is set.</summary>
        private const int PowOnIds = 0x26;

        // 8x8 tiles that are blank until a POW is hit, with what they show then (AddPowGhosts).
        private readonly Dictionary<int, byte[]> ghosts = [];

        /// <summary>What an invisible POW tile shows while its POW runs, or null for every other tile — the picture
        /// Lunar Magic draws at half strength over a blank 8x8.</summary>
        public byte[]? Ghost(int tileNum) => ghosts.GetValueOrDefault(tileNum & 0x3FF);

        /// <summary>The game's frame counter ($14) at the still Lunar Magic draws: animation phase p is this plus 8p.
        /// Measured by rendering every vanilla level at each of the 32 counters a cycle has: 12 matched best, by far
        /// (sum of differences over a 22-level sample 43.4 against 67.7 for the stepless phase 0; all 488: mean 1.87% →
        /// 1.59%).</summary>
        public const int StillFrame = 12;

        /// <summary>
        /// Which of its four steps animated tile <paramref name="id"/> shows in <paramref name="phase"/>. The game does
        /// not step them together: on frame f, `$05:BB3B` updates the three entries of group f &amp; 7 (ids 3g..3g+2) to
        /// step (f &gt;&gt; 3) &amp; 3, so at any moment the groups sit at different steps. This is the step of the
        /// last update of the id's group at frame <see cref="StillFrame"/> + 8 × phase.
        /// </summary>
        internal static int StepAt(int id, int phase)
        {
            int f = StillFrame + 8 * phase, g = id / 3;
            return ((f - ((f - g) & 7)) >> 3) & 3;
        }

        /// <summary>
        /// Overlay the animated tiles onto the loaded slots (CONTRACT §12) at the step each shows in the still LM draws
        /// (<see cref="StepAt"/>).
        /// GFX32+33 sit at a fixed pointer (operands at $00B88B/$00B890, vanilla $08BFC0),
        /// 3bpp; the game's 4bpp conversion zero-fills plane 3, so source tile index =
        /// (addr - 0x7D00)/0x20 into the 3bpp data (24 bytes/tile).
        /// </summary>
        private void OverlayAnimatedTiles(Rom rom, int tileset, int phase, int level)
        {
            if (AnimationSource(rom, level) is not { } source) return;
            OverlayVanilla(rom, tileset, phase, source);
            if (level >= 0) OverlayLevelSlots(rom, level, phase, source);
            if (rom.LmGlobalExAnimPtr >= 0) OverlayGlobalSlots(rom, phase, source);
        }

        /// <summary>Reads the 8x8 tile at a bank $7E address out of the animation graphics the game keeps there; null when the blobs do not decode.</summary>
        private static Func<int, byte[]?>? AnimationSource(Rom rom, int level)
        {
            // Two boot-time blobs ($00B888/$00B8D7, operands read per-ROM):
            // blob1 (vanilla $08BFC0): 3bpp, converted to occupy $7E7D00-$7EACFF.
            // blob2 (vanilla $088000): raw 4bpp at $7E2000-$7E7CFF — the decompressor writes
            // via [$00],Y without advancing $00, so it lands over blob1's spent 3bpp source.
            int bank = rom.ReadByte(0x00B890) << 16;
            byte[] anim1, anim2;
            try
            {
                anim1 = Lz2Decompress(rom.Data, rom.FileOffset(bank | rom.ReadValue(0x00B88B, 2)));
                anim2 = Lz2Decompress(rom.Data, rom.FileOffset(bank | rom.ReadValue(0x00B8D8, 2)));
            }
            catch { return null; }

            // blob1's depth is the blob's own, NOT the ROM's: 3bpp on vanilla and on our prepped
            // bases (prep v6 converts the tile files and leaves this one alone, because its
            // reader at $00B8AD is not the tile uploader), 4bpp on an LM 4bpp hack, which
            // converts it too. Fixed 3bpp garbles ShaoBase's munchers; the ROM's depth garbles
            // every animated tile on a v6 base.
            int a1bpp = FileBpp(rom, 0x33), a1tb = TileBytes(a1bpp);
            // AN2 ($7E:AD00+): the level's bypass file (record word 0), loaded at runtime right
            // after AN1's region. Without this branch an AN2-sourced frame fell through both
            // bounds checks and the slot silently showed the static tile in the editor.
            var byp = level >= 0 ? rom.LmGfxBypass(level) : null;
            int an2File = byp is not null && (byp[0] & 0xFFF) != 0x7F ? byp[0] & 0xFFF : -1;
            byte[]? an2Data = an2File >= 0 ? Cached(rom, an2File) : null;
            int a2bpp = an2File >= 0 ? FileBpp(rom, an2File) : 4, a2tb = TileBytes(a2bpp);
            return srcAddr =>
                srcAddr >= 0xAD00 && an2Data is not null
                        && (srcAddr - 0xAD00) / 0x20 * a2tb + a2tb <= an2Data.Length
                    ? DecodeTile(an2Data, (srcAddr - 0xAD00) / 0x20 * a2tb, a2bpp)
                : srcAddr >= 0x7D00 && (srcAddr - 0x7D00) / 0x20 * a1tb + a1tb <= anim1.Length
                    ? DecodeTile(anim1, (srcAddr - 0x7D00) / 0x20 * a1tb, a1bpp)
                : srcAddr >= 0x2000 && srcAddr - 0x2000 + 0x20 <= anim2.Length
                    ? DecodeTile(anim2, srcAddr - 0x2000, 4)
                : null;
        }

        /// <summary>The game's own 24 animated entries.</summary>
        private void OverlayVanilla(Rom rom, int tileset, int phase, Func<int, byte[]?> source)
        {
            for (int id = 0; id < 24; id++)
            {
                int dest = rom.ReadValue(0x05B93B + id * 2, 2);
                if (dest == 0) continue;
                int behavior = rom.ReadByte(0x05B96B + id);
                int animId = id;
                if (behavior >= 2) animId += rom.ReadByte(0x05B98B + (tileset & 0x0F));
                // behavior 1 = POW-dependent: editor shows the inactive state (id unchanged)
                int srcAddr = rom.ReadValue(0x05B999 + animId * 8 + StepAt(id, phase) * 2, 2);
                // The ghost stands still on its first step, face on, as Lunar Magic draws it.
                if (behavior == 1 && dest != 0x800) AddPowGhosts(source, dest / 16, srcAddr,
                    rom.ReadValue(0x05B999 + (id + PowOnIds) * 8, 2));
                if (dest == 0x800)
                {
                    // Berry slot ($00A3DA split): tiles 80/81 then 90/91. The 4 phase
                    // pointers land in Mario's 4bpp sheet (Yoshi berry-eat tiles, wobble
                    // frames pre-stored incl. the mirrored one) — no transform needed.
                    OverlayPx(0x80, source(srcAddr)); OverlayPx(0x81, source(srcAddr + 0x20));
                    OverlayPx(0x90, source(srcAddr + 0x40)); OverlayPx(0x91, source(srcAddr + 0x60));
                }
                else
                {
                    for (int k = 0; k < 4; k++) OverlayPx(dest / 16 + k, source(srcAddr + k * 0x20));
                }
            }
        }

        /// <summary>
        /// A POW-dependent id that shows nothing until a POW is hit — the coin, door and ? block that appear then —
        /// keeps the frame it shows then as a ghost of its four tiles, which Lunar Magic draws at half strength
        /// (its View ▸ Invisible POW Objects). The ids that show something either way (coins that turn into blocks)
        /// draw as they are.
        /// </summary>
        private void AddPowGhosts(Func<int, byte[]?> source, int vramTile, int offAddr, int onAddr)
        {
            for (int k = 0; k < 4; k++)
                if (source(offAddr + k * 0x20) is { } off && off.Any(p => p != 0)) return;
            for (int k = 0; k < 4; k++)
                if (source(onAddr + k * 0x20) is { } on && on.Any(p => p != 0)) ghosts[vramTile + k] = on;
        }

        /// <summary>The level's ExAnimation slots.</summary>
        private void OverlayLevelSlots(Rom rom, int level, int phase, Func<int, byte[]?> source)
        {
            // LM ExAnimation (CONTRACT §12e): overlay each per-level tile slot's current frame onto
            // its dest tiles — a RAM source through the same $7D00 model as vanilla, an alternate
            // ExGFX file (60-63) straight from its uncompressed ROM bytes. Palette slots have no
            // tiles to draw; triggered slots show their untriggered half.
            foreach (var slot in ExAnimation.ReadLevel(rom, level))
            {
                if (slot.IsPalette || slot.TileCount == 0) continue;
                int frame = slot.Frame(phase);
                if (!slot.AltFile)
                {
                    for (int k = 0; k < slot.TileCount; k++) OverlayPx(slot.DestTileAt(k), source(frame + k * 0x20));
                    continue;
                }
                int file = rom.LmAltExGfx(slot.AltFileIndex);
                if (file < 0) continue;
                int abpp = slot.Type == ExAnimation.Type2bpp ? 2 : RomBpp(rom), atb = TileBytes(abpp);
                int afo = rom.FileOffset(file) + frame;
                for (int k = 0; k < slot.TileCount; k++)
                {
                    if (afo < 0 || afo + (k + 1) * atb > rom.Data.Length) break;
                    OverlayPx(slot.DestTileAt(k), DecodeTile(rom.Data, afo + k * atb, abpp));
                }
            }
        }

        /// <summary>The global ExAnimation slots.</summary>
        private void OverlayGlobalSlots(Rom rom, int phase, Func<int, byte[]?> source)
        {
            // LM global ExAnimation (CONTRACT §12f): resolved by emulating LM's engine. Unlike the
            // vanilla/per-level paths the source is raw ROM GFX (RomBpp), so decode it directly
            // rather than through the $7D00/$2000 anim buffers.
            int gbpp = RomBpp(rom), gtb = TileBytes(gbpp);
            foreach (var (destTile, anim) in ExAnimation.GlobalStates(rom)[phase & 3])
            {
                // A RAM source (AN1's $7E:7D00 region, AN2's $7E:AD00, Mario's $7E:2000):
                // the engine DMAs from bank $7E, so the manifest's address is not a ROM
                // offset — route it through the same RAM model the level slots use.
                if (anim.SrcSnes >> 16 == 0x7E)
                {
                    for (int k = 0; k < anim.TileCount; k++)
                        OverlayPx(destTile + k, source((anim.SrcSnes & 0xFFFF) + k * 0x20));
                    continue;
                }
                int gfo = rom.FileOffset(anim.SrcSnes);
                for (int k = 0; k < anim.TileCount; k++)
                {
                    if (gfo < 0 || gfo + (k + 1) * gtb > rom.Data.Length) break;
                    OverlayPx(destTile + k, DecodeTile(rom.Data, gfo + k * gtb, gbpp));
                }
            }
        }

        /// <summary>Put one 8x8 tile over a loaded slot; null (the source has no such tile) leaves it.</summary>
        private void OverlayPx(int vramTile, byte[]? px)
        {
            if (px is null) return;
            // The FG sheet is tiles 000-3FF; a sprite (400-5FF) or layer-3 (1C00+) dest
            // must not wrap onto an FG page through the &7 below.
            if (vramTile is < 0 or >= 0x400) return;
            if (px.Any(p => p != 0)) ghosts.Remove(vramTile);    // an ExAnimation drawing there: not invisible
            int s = (vramTile >> 7) & 7, t = vramTile & 0x7F;
            if (slots[s] is { } arr && t < arr.Length) slots[s][t] = px;
        }

        /// <param name="levelAnimation">Overlay the level engine's animated tiles (§12). The
        /// overworld loads the same file lists but runs its own animation (bank 04), so it passes
        /// false: the level overlay would blank the cliff tiles at 0x50-0x55 out from under it.</param>
        /// <param name="bypass">A record to resolve the six FG/BG pages through instead of the
        /// level's own — how the overworld hands over the submap's list (Rom.OwGfxBypass), whose
        /// words are a level record's exactly.</param>
        public static FgTiles Load(Rom rom, int tileset, int level = -1, int animPhase = 0, bool levelAnimation = true,
                                   ushort[]? bypass = null)
        {
            bypass ??= level >= 0 ? rom.LmGfxBypass(level) : null;
            int bpp = RomBpp(rom);                                  // ROM-wide depth (vanilla 3 / LM 4)
            var f = new FgTiles();
            for (int s = 0; s < f.slots.Length; s++) f.slots[s] = [];   // default all pages blank
            for (int s = 0; s < BypassSlotWord.Length; s++)
            {
                int file;
                if (s < 4)
                {
                    // Pages 0-3: the vanilla FG/BG list (4 files per tileset), bypass overrides.
                    file = rom.Data[rom.FileOffset(ObjectGfxList) + tileset * 4 + s];
                    if (bypass is not null && (bypass[BypassSlotWord[s]] & 0xFFF) != 0x7F)
                        file = bypass[BypassSlotWord[s]] & 0xFFF;
                }
                else
                {
                    // Pages 4-5 (BG2/BG3): only exist via the bypass; no vanilla default.
                    if (bypass is null) continue;
                    file = bypass[BypassSlotWord[s]] & 0xFFF;
                    if (file == 0x7F) continue;                    // slot off → blank
                }
                if (Cached(rom, file) is not { } data) continue;   // missing/corrupt → blank

                int tb = TileBytes(bpp), n = data.Length / tb;
                var tiles = new byte[n][];
                for (int t = 0; t < n; t++)
                {
                    tiles[t] = DecodeTile(data, t * tb, bpp);
                    if (UploaderAddsPlane3(rom, file, tileset))
                        for (int i = 0; i < 64; i++) if (tiles[t][i] != 0) tiles[t][i] |= 8;
                }
                f.slots[s] = tiles;
            }
            if (levelAnimation) f.OverlayAnimatedTiles(rom, tileset, animPhase, level);   // animated tiles (§12, §12e)
            return f;
        }

        /// <summary>
        /// Whether the game's upload ($00AA80) gives this tile a fourth plane that is the OR of
        /// its other three, landing every drawn pixel in colours 8-F of its row: the file the
        /// compare at $00AA91 names (GFX1E) always, and the one at $00AA8D (GFX08) on the
        /// overworld tilesets (0x11+). The overworld's castles, stars and signs are painted for
        /// those colours. Lunar Magic's 4bpp mode bakes the plane into those two files and points
        /// both compares at GFX32, so reading the bytes follows either ROM: prep v4-v24 kept the
        /// compares and synthesized, prep v25 does what LM does (RomPrep.BakeLmFourBppFiles) and
        /// this returns false. The routine's other case —
        /// tiles 6E/6F/7E/7F of GFX01 and GFX17 — is left out on purpose: Lunar Magic draws those
        /// level tiles from the file as it is, and the level editor follows Lunar Magic.
        /// </summary>
        private static bool UploaderAddsPlane3(Rom rom, int file, int tileset)
            => file == rom.ReadByte(0x00AA91)
            || (file == rom.ReadByte(0x00AA8D) && tileset >= 0x11);

        public byte[] Fetch(int tileNum)
        {
            int s = (tileNum >> 7) & 7, t = tileNum & 0x7F;   // 8 pages (0x000-0x3FF)
            var arr = slots[s];
            return arr is not null && t < arr.Length ? arr[t] : Blank;
        }

        /// <summary>Put one 8x8 tile's 64 palette indices at a VRAM tile number — what a runtime
        /// copy into VRAM does, for a reader that mirrors one (the overworld's animated tiles).</summary>
        public void Set(int tileNum, byte[] px)
        {
            if (tileNum is < 0 or >= 0x400) return;
            int s = (tileNum >> 7) & 7, t = tileNum & 0x7F;
            if (slots[s] is not { } arr || t >= arr.Length) return;
            arr[t] = px;
        }
    }

    /// <summary>
    /// Render a decompressed GFX file as an RGBA tile sheet (cols tiles wide) using one
    /// palette row. Color index 0 is transparent (shown as dark grey so tiles are visible).
    /// Returns pixels (row-major RGBA) and dimensions.
    /// </summary>
    public static (uint[] px, int w, int h) TileSheet(byte[] gfx, int bpp, Palette pal, int palRow, int cols = 16, int colorOffset = 0)
    {
        int tb = TileBytes(bpp);
        int tiles = Math.Max(1, gfx.Length / tb);
        int rows = (tiles + cols - 1) / cols;
        int w = cols * 8, h = rows * 8;
        var px = new uint[w * h];
        int baseColor = (palRow & 0x0F) * 16 + colorOffset;
        for (int t = 0; t < tiles; t++)
        {
            var tile = DecodeTile(gfx, t * tb, bpp);
            int ox = (t % cols) * 8, oy = (t / cols) * 8;
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++)
                {
                    int idx = tile[y * 8 + x];
                    px[(oy + y) * w + (ox + x)] = idx == 0 ? 0xFF303030u : pal.Rgba[baseColor + idx];
                }
        }
        return (px, w, h);
    }

    /// <summary>
    /// Decode one 8×8 SNES planar tile at <paramref name="off"/> to 64 palette indices
    /// (row-major, 0..2^bpp-1). Planes 0/1 are row-interleaved in the first 16 bytes; 3bpp
    /// adds one plane-2 byte per row; 4bpp adds planes 2/3 row-interleaved.
    /// </summary>
    public static byte[] DecodeTile(byte[] src, int off, int bpp)
    {
        var px = new byte[64];
        for (int row = 0; row < 8; row++)
        {
            int p0 = src[off + row * 2], p1 = src[off + row * 2 + 1], p2 = 0, p3 = 0;
            if (bpp == 3) p2 = src[off + 16 + row];
            else if (bpp == 4) { p2 = src[off + 16 + row * 2]; p3 = src[off + 16 + row * 2 + 1]; }
            for (int col = 0; col < 8; col++)
            {
                int bit = 7 - col;
                px[row * 8 + col] = (byte)(((p0 >> bit) & 1)
                    | (((p1 >> bit) & 1) << 1) | (((p2 >> bit) & 1) << 2) | (((p3 >> bit) & 1) << 3));
            }
        }
        return px;
    }

    /// <summary>
    /// DecodeTile's inverse for one pixel: set/clear the pixel's bit in each plane byte of
    /// the 8×8 planar tile at <paramref name="off"/>. x/y are within the tile (0-7),
    /// colorIdx 0..2^bpp-1. Same plane layout as DecodeTile.
    /// </summary>
    public static void SetTilePixel(byte[] src, int off, int bpp, int x, int y, int colorIdx)
    {
        int bit = 7 - x;
        void Plane(int o, int plane)
        {
            if (((colorIdx >> plane) & 1) != 0) src[o] |= (byte)(1 << bit);
            else src[o] &= (byte)~(1 << bit);
        }
        Plane(off + y * 2, 0);
        Plane(off + y * 2 + 1, 1);
        if (bpp == 3) Plane(off + 16 + y, 2);
        else if (bpp == 4) { Plane(off + 16 + y * 2, 2); Plane(off + 16 + y * 2 + 1, 3); }
    }

    // ---- pixel editing ----
    // Pure planar-byte work, so it lives with the format rather than in a UI: both editors
    // paint through these, and a stroke recorded by one replays identically in the other.

    /// <summary>One pixel write with stroke capture: record each plane byte that actually
    /// changed as (offset, before, after). A same-colour write records nothing.</summary>
    public static void WritePixel(byte[] gfx, int tileOff, int bpp, int x, int y, int color,
                                  List<(int off, byte before, byte after)> stroke)
    {
        int tb = TileBytes(bpp);
        if (tileOff < 0 || tileOff + tb > gfx.Length) return;
        Span<int> offs = stackalloc int[4];
        offs[0] = tileOff + y * 2; offs[1] = tileOff + y * 2 + 1;
        int n = 2;
        if (bpp == 3) offs[n++] = tileOff + 16 + y;
        else if (bpp == 4) { offs[n++] = tileOff + 16 + y * 2; offs[n++] = tileOff + 16 + y * 2 + 1; }
        Span<byte> before = stackalloc byte[4];
        for (int i = 0; i < n; i++) before[i] = gfx[offs[i]];
        SetTilePixel(gfx, tileOff, bpp, x, y, color);
        for (int i = 0; i < n; i++)
            if (gfx[offs[i]] != before[i]) stroke.Add((offs[i], before[i], gfx[offs[i]]));
    }

    /// <summary>4-connected flood fill WITHIN the 8x8 tile containing sheet pixel (px,py):
    /// replaces the clicked pixel's colour region with <paramref name="color"/>. No-op when the
    /// target already is the colour. Sheet layout = 16 tiles per row.</summary>
    public static void FillTile(byte[] gfx, int bpp, int px, int py, int color,
                               List<(int off, byte before, byte after)> stroke)
    {
        int tb = TileBytes(bpp);
        int tileOff = ((py / 8) * 16 + px / 8) * tb;
        if (tileOff < 0 || tileOff + tb > gfx.Length) return;
        var idx = DecodeTile(gfx, tileOff, bpp);
        int sx = px & 7, sy = py & 7;
        byte target = idx[sy * 8 + sx];
        if (target == color) return;
        var work = new Stack<(int x, int y)>();
        work.Push((sx, sy));
        while (work.Count > 0)
        {
            var (x, y) = work.Pop();
            if (x is < 0 or > 7 || y is < 0 or > 7 || idx[y * 8 + x] != target) continue;
            idx[y * 8 + x] = (byte)color;
            WritePixel(gfx, tileOff, bpp, x, y, color, stroke);
            work.Push((x + 1, y)); work.Push((x - 1, y)); work.Push((x, y + 1)); work.Push((x, y - 1));
        }
    }

    /// <summary>The editable byte array for a file: the existing import, or a copy-on-write fork
    /// of the stock bytes keyed under the SAME id (shadowing the ROM file for every consumer —
    /// deliberately opposite of an import's new-id allocation). Null when the id resolves
    /// nowhere.</summary>
    public static byte[]? EditableBytes(Rom rom, int file, out bool forked)
    {
        forked = false;
        if (rom.ImportedGfx.TryGetValue(file, out var b)) return b;
        // An absent ExAnimation source file (60-63) is created blank: 128 4bpp tiles, the size
        // LM's own new-file offer gives, so "click the empty slot, paint, save" works.
        var stock = Cached(rom, file) ?? (file is >= 0x60 and <= 0x63 ? new byte[0x1000] : null);
        if (stock is null) return null;
        var fork = (byte[])stock.Clone();
        rom.ImportedGfx[file] = fork;
        InvalidateCache(rom);               // consumers re-resolve through the import
        forked = true;
        return fork;
    }

    /// <summary>Replay stroke bytes into the file's CURRENT array — re-looked-up by id and
    /// bounds-checked, so a re-import that replaced (or removed) the array cannot crash or
    /// corrupt a replay.
    ///
    /// UNDO WALKS BACKWARD. A stroke records one entry per byte WRITE, not per byte, and a
    /// single plane byte carries 8 pixels of a tile row — so painting along a row (or any fill)
    /// rewrites the same offset repeatedly: (off,A,B), (off,B,C), (off,C,D). Restoring those
    /// front-to-back ends on C, the second-to-last value, leaving most of the stroke painted.
    /// Last-to-first unwinds D→C→B→A and lands on the original. Redo is order-independent for a
    /// given offset (the last write wins either way) but stays forward so it mirrors the paint
    /// order.</summary>
    public static void ApplyStroke(Rom rom, int file, (int off, byte before, byte after)[] edits, bool redo)
    {
        if (!rom.ImportedGfx.TryGetValue(file, out var g)) return;
        if (redo)
            foreach (var (off, _, after) in edits)
                { if (off >= 0 && off < g.Length) g[off] = after; }
        else
            for (int i = edits.Length - 1; i >= 0; i--)
            {
                var (off, before, _) = edits[i];
                if (off >= 0 && off < g.Length) g[off] = before;
            }
    }

    /// <summary>
    /// Files worth offering in a picker, in id order: either the project's CUSTOM ExGFX files or
    /// the ROM's own base files, never both — a picker that mixes them makes "where did this come
    /// from" unanswerable.
    ///
    /// The split is by what the ROM RESOLVES, not by what has been edited: a copy-on-write fork of
    /// a base file lives in ImportedGfx but is still that base file, and listing it as custom would
    /// promise an ExGFX id it does not have.
    /// </summary>
    public static List<int> Candidates(Rom rom, bool custom, string filter)
    {
        var ids = custom
            ? rom.ImportedGfx.Keys.Where(id => SourceSnes(rom, id) < 0).ToList()
            : Enumerable.Range(0, 0x34).Concat(RomExGfx(rom)).ToList();
        ids.Sort();
        if (filter.Length == 0) return ids;
        return ids.Where(id => Matches(rom, id, filter)).ToList();
    }

    /// <summary>
    /// The ExGFX ids (0x80-0xFFF) the ROM's OWN tables resolve — files Lunar Magic inserted into
    /// the base, as opposed to the project's imports. They are base files: not renameable, and an
    /// edit forks them like any stock sheet. A pointer only counts when it decompresses to whole
    /// tiles at the ROM's depth, because the tables are not clean on every base: prep v2-v22 put
    /// the GFX arm stub at $0FF770, inside LM's 0x80 table where ids 0xFB-0xFF live, so on those
    /// images they read as pointers into code (CONTRACT §7d). V23 gave the slots back — LM's
    /// ExGFX import zeroes them, which is how the stub was found — but the guard stays for the
    /// images that still carry it.
    /// </summary>
    public static IEnumerable<int> RomExGfx(Rom rom)
    {
        int tb = TileBytes(RomBpp(rom));
        for (int id = 0x80; id <= 0xFFF; id++)
            if (SourceSnes(rom, id) >= 0 && Cached(rom, id) is { Length: > 0 } d && d.Length % tb == 0)
                yield return id;
    }

    /// <summary>A file matches when the filter appears anywhere in its NAME, or PREFIXES its hex
    /// id — so "grass" finds it by name and "10" finds $100-$10F. Ids deliberately are not
    /// substring-matched: a one-letter filter like "a" would otherwise drag in $00A, $01A, $02A…
    /// by coincidence. Both spellings of the id are tried so "a" still finds $00A.</summary>
    public static bool Matches(Rom rom, int id, string filter) =>
        (rom.GfxName(id) is { Length: > 0 } n &&
         n.Contains(filter, StringComparison.OrdinalIgnoreCase)) ||
        id.ToString("X").StartsWith(filter, StringComparison.OrdinalIgnoreCase) ||
        id.ToString("X3").StartsWith(filter, StringComparison.OrdinalIgnoreCase);

    /// <summary>One line describing what a file holds, for a picker row. The EFFECTIVE depth,
    /// not storage: the loader expands 3bpp storage to 4bpp planes on VRAM upload, so on the
    /// SNES display every FG/BG/SP file here is 4bpp — a 3bpp ROM just leaves colours 8-15 of
    /// the row unreachable, which is the half of the fact worth a note.</summary>
    public static string Describe(Rom rom, int id)
        => Cached(rom, id) is null ? "(empty)"
         : id == 0x27 ? "Mode 7 tiles — not an 8x8 sheet"
         : id == 0x32 ? "Mario's sheet (GFX32)"
         : id == 0x33 ? "animated tiles AN1 (GFX33), tiles 600-77F"
         : FileBpp(rom, id) == 2 ? "2 bits per pixel (layer 3, colours 0-3)"
         : RomBpp(rom) == 3 ? "4 bits per pixel (colours 0-7)" : "4 bits per pixel";

    /// <summary>
    /// The level's VRAM GFX bins in drawer order: the ten FG/BG/SP ones resolved through the
    /// tileset lists and the Super GFX Bypass (session overrides ride along inside LmGfxBypass),
    /// then LG1-LG4 — the layer-3 window, in the same record behind its own enable bit (§12b) —
    /// then the two animation slots. Def is the vanilla list entry (0x7F for the bypass-only
    /// BG2/BG3 bins); File != Def means something repointed it. ColorOffset shifts a preview off
    /// its palette row's first colour, which only layer 3 needs.
    /// </summary>
    public static (string Name, int PalRow, int BypWord, int Def, int File, int ColorOffset, int Bpp)[] LevelSlots(
        Rom rom, LevelHeader h, int levelNum)
    {
        var byp = rom.LmGfxBypass(levelNum);

        // (name, GFXLIST base, list index, palette row for the preview, bypass record word)
        var slots = new (string name, int listBase, int idx, int palRow, int bypWord)[]
        {
            ("FG1", ObjectGfxList, h.Tileset * 4 + 0, 2, 7),
            ("FG2", ObjectGfxList, h.Tileset * 4 + 1, 2, 6),
            ("BG1", ObjectGfxList, h.Tileset * 4 + 2, 0, 5),
            ("FG3", ObjectGfxList, h.Tileset * 4 + 3, 2, 4),
            // BG2/BG3 have no vanilla list entry (listBase -1) — only via the bypass (LM VRAM patch).
            ("BG2", -1, 0, 0, 3),
            ("BG3", -1, 0, 0, 2),
            ("SP1", SpriteGfxList, h.SpriteSet * 4 + 0, 8, 11),
            ("SP2", SpriteGfxList, h.SpriteSet * 4 + 1, 8, 10),
            ("SP3", SpriteGfxList, h.SpriteSet * 4 + 2, 8, 9),
            ("SP4", SpriteGfxList, h.SpriteSet * 4 + 3, 8, 8),
            // The animated-tile slots (reference/EXANIMATION.md §2): AN1 is GFX33 unless bypassed,
            // AN2 (the extended area at $7E:AD00) exists only through the bypass.
            ("AN1", -0x33, 0, 2, 1),
            ("AN2", -1, 0, 2, 0),
        };
        // LG1-LG4 (record words 15..12) close the list: the layer-3 window at VRAM $4000, 2bpp,
        // 128 tiles each. They ride in the SAME record as the slots above but behind their own
        // enable bit, so they resolve through Layer3 rather than through `byp` (CONTRACT §12b).
        // Their colours are not a palette row: SMW loads layer 3 under CGRAM 08-0F and 18-1F,
        // hence row 0-1 plus an offset of 8.
        var lg = Layer3.GfxFiles(rom, levelNum);
        var l3 = Enumerable.Range(0, 4).Select(i =>
            ($"LG{i + 1}", 0, 15 - i, Layer3.VanillaGfx[i], lg[i], 8, Layer3.Bpp));
        var main = slots.Select(s =>
        {
            int def = s.listBase < -1 ? -s.listBase : s.listBase < 0 ? 0x7F : rom.Data[rom.FileOffset(s.listBase) + s.idx];
            bool bypassed = byp is not null && (byp[s.bypWord] & 0xFFF) != 0x7F;
            return (s.name, s.palRow, s.bypWord, def, bypassed ? byp![s.bypWord] & 0xFFF : def, 0, 0);
        }).ToArray();
        // The layer-3 four sit after SP4 and before the animation slots, which is where they
        // belong on screen: they are VRAM the level loads, not a slot the animation engine reads.
        return [.. main[..VramBinCount], .. l3, .. main[VramBinCount..]];
    }

    /// <summary>How many of <see cref="LevelSlots"/>'s entries are the FG/BG/SP bins, before the
    /// layer-3 four and the animation slots.</summary>
    public const int VramBinCount = 10;

    /// <summary>
    /// Compress bytes as LC_LZ2 (the exact inverse consumer is <see cref="Lz2Decompress"/>
    /// and the ROM decompressor $00B8DE). Greedy and deterministic: byte runs ≥ 3 → cmd 1,
    /// word-period runs ≥ 6 → cmd 2 (chunked to even lengths so a chunk boundary never
    /// flips the alternation phase), everything else accumulates into cmd-0 literals.
    /// Chunks cap at the format's 10-bit length (0x400). Terminator 0xFF.
    /// </summary>
    public static byte[] Lz2Compress(byte[] data)
    {
        var outp = new List<byte>(data.Length / 2 + 16);
        void Hdr(int cmd, int len)                       // len 1..0x400
        {
            if (len <= 0x20) outp.Add((byte)((cmd << 5) | (len - 1)));
            else { outp.Add((byte)(0xE0 | (cmd << 2) | ((len - 1) >> 8))); outp.Add((byte)(len - 1)); }
        }
        // Bytes at 'at' matching a repeating pattern of 'period' bytes.
        int Run(int at, int period)
        {
            int n = period;
            while (at + n < data.Length && data[at + n] == data[at + n % period]) n++;
            return at + period <= data.Length ? n : 0;
        }
        int lit = 0;                                     // start of the pending literal run
        void FlushLit(int end)
        {
            for (; lit < end; lit += Math.Min(0x400, end - lit))
            {
                int n = Math.Min(0x400, end - lit);
                Hdr(0, n);
                outp.AddRange(data.AsSpan(lit, n).ToArray());
            }
        }
        for (int i = 0; i < data.Length; )
        {
            int br = Run(i, 1);
            if (br >= 3)
            {
                FlushLit(i);
                for (int left = br; left > 0; )
                {
                    int n = Math.Min(0x400, left);
                    Hdr(1, n); outp.Add(data[i]);
                    left -= n;
                }
                i += br; lit = i;
                continue;
            }
            int wr = Run(i, 2) & ~1;                     // even total keeps chunk phase aligned
            if (wr >= 6)
            {
                FlushLit(i);
                for (int left = wr; left > 0; )
                {
                    int n = Math.Min(0x400, left);
                    Hdr(2, n); outp.Add(data[i]); outp.Add(data[i + 1]);
                    left -= n;
                }
                i += wr; lit = i;
                continue;
            }
            i++;
        }
        FlushLit(data.Length);
        outp.Add(0xFF);
        return outp.ToArray();
    }

    /// <summary>How many bytes the LC_LZ2 data at file offset <paramref name="p"/> takes, its
    /// 0xFF end included — the room a table packed in place has to fit.</summary>
    public static int Lz2Length(byte[] src, int p)
    {
        int start = p;
        while (true)
        {
            int header = src[p++];
            if (header == 0xFF) return p - start;
            int cmd = header >> 5, length = (header & 0x1F) + 1;
            if (cmd == 7) { cmd = (header >> 2) & 7; length = (((header & 3) << 8) | src[p++]) + 1; }
            p += cmd switch { 0 => length, 1 => 1, 2 => 2, 3 => 1, 4 => 2, _ => throw new InvalidDataException($"LC_LZ2: bad command {cmd} at src offset {p}") };
        }
    }

    /// <summary>
    /// Decompress LC_LZ2 data starting at file offset <paramref name="p"/>. Reads contiguous
    /// PC bytes (LoROM bank-crossing is just contiguous in PC space). Terminates on a 0xFF
    /// command byte.
    /// </summary>
    public static byte[] Lz2Decompress(byte[] src, int p, int cap = 0x10000)
    {
        var outBuf = new List<byte>(cap);
        while (true)
        {
            int header = src[p++];
            if (header == 0xFF) break;
            int cmd = header >> 5;
            int length;
            if (cmd == 7)                                   // extended: real cmd in bits 2-4, 10-bit len
            {
                cmd = (header >> 2) & 7;
                length = (((header & 3) << 8) | src[p++]) + 1;
            }
            else
            {
                length = (header & 0x1F) + 1;
            }

            switch (cmd)
            {
                case 0:                                     // direct copy
                    for (int i = 0; i < length; i++) outBuf.Add(src[p++]);
                    break;
                case 1:                                     // byte fill (RLE)
                {
                    byte b = src[p++];
                    for (int i = 0; i < length; i++) outBuf.Add(b);
                    break;
                }
                case 2:                                     // word fill (2 bytes alternating)
                {
                    byte a = src[p++], b = src[p++];
                    for (int i = 0; i < length; i++) outBuf.Add((i & 1) == 0 ? a : b);
                    break;
                }
                case 3:                                     // increasing fill
                {
                    byte b = src[p++];
                    for (int i = 0; i < length; i++) { outBuf.Add(b); b++; }
                    break;
                }
                case 4:                                     // LZ copy from absolute output offset
                {
                    int off = (src[p++] << 8) | src[p++];
                    for (int i = 0; i < length; i++) outBuf.Add(outBuf[off + i]);
                    break;
                }
                default:
                    throw new InvalidDataException($"LC_LZ2: bad command {cmd} at src offset {p}");
            }
            if (outBuf.Count > cap) throw new InvalidDataException("LC_LZ2: output exceeded cap");
        }
        return outBuf.ToArray();
    }
}
