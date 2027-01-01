using System.Text.Json;
using System.Text.Json.Serialization;

namespace PipeDream;

/// <summary>
/// Serialized project state (project.pdp, JSON): a semantic SNAPSHOT of all edits
/// relative to the pinned base ROM — never ROM data. This is the shareable artifact:
/// a collaborator with a byte-identical base opens it and sees the same project.
///
/// Explicit DTOs, not the domain structs: LevelObject/Sprite are readonly structs whose
/// computed properties would serialize as noise and can't round-trip by reflection.
///
/// Key conventions: Map16 vanilla def slots are keyed by the def slot's SNES ADDRESS
/// (hex) — canonical across tilesets (tiles &lt; 0x200 alias per-tileset regions) and
/// stable across ROM expansion. Extended tiles (0x200+) are keyed by TILE NUMBER (hex)
/// because their region relocates on page allocation. Level keys are 3-digit hex.
/// </summary>
public sealed class ProjectFile
{
    public int SchemaVersion { get; set; } = 1;
    /// <summary>Saved sprites already have explicit vanilla behaviors, including a deliberately clear bit.</summary>
    public bool SpriteBehaviorsMigrated { get; set; }
    public BaseRomInfo BaseRom { get; set; } = new();
    public Map16State Map16 { get; set; } = new();
    public Dictionary<string, LevelState> Levels { get; set; } = new();
    /// <summary>Imported ExGFX files: file id hex ("100") → base64 raw planar bytes at the
    /// base ROM's bit depth. Project-scoped (shared by all levels); which slot uses a file
    /// stays per-level in <see cref="LevelState.GfxOverrides"/>.</summary>
    public Dictionary<string, string> Gfx { get; set; } = new();
    /// <summary>Display names for imported ExGFX: file id hex ("100") → name, defaulted from
    /// the imported filename. Kept beside <see cref="Gfx"/> rather than folded into it so an
    /// older .pdp (which has no names) still loads unchanged.</summary>
    public Dictionary<string, string> GfxNames { get; set; } = new();
    /// <summary>Edited secondary entrances: index hex ("0D4") → the 4 table bytes as hex.
    /// Project-scoped like Map16 — an entrance is a global record that any level's
    /// secondary exit can point at.</summary>
    public Dictionary<string, string> Entrances { get; set; } = new();
    /// <summary>Course Bot entries: level key hex ("105") → display name. A named handle on a
    /// level slot so courses are picked by name instead of number; the slot's content is an
    /// ordinary <see cref="Levels"/> entry. A separate map (the <see cref="GfxNames"/> pattern)
    /// so an older .pdp still loads unchanged.</summary>
    public Dictionary<string, string> CourseBot { get; set; } = new();

    /// <summary>Custom blocks, which tile runs what: Map16 tile hex ("200") → a block's name in
    /// <see cref="BlockLibrary"/> (reference/GPS_PORT.md). Many tiles may run one block. This is
    /// what gps.exe reads from list.txt, kept as an edit of the project's: one tile, one block, no
    /// ranges, and a block's acts-like is an ordinary <see cref="Map16State.ActsAs"/> entry, so
    /// the Map16 editor and the build never disagree about it.</summary>
    public Dictionary<string, string> Blocks { get; set; } = new();

    /// <summary>Base ROM tiles deliberately unassigned in the editor. A missing assignment
    /// alone could mean that the imported GPS folder was incomplete.</summary>
    public HashSet<string>? RemovedBaseBlocks { get; set; }

    /// <summary>The custom blocks the project has: name ("spin.asm", "sub/x.asm") → the block's
    /// ASM source. In the .pdp so sharing the file shares the blocks; a block no tile runs stays
    /// here and is not inserted.</summary>
    public Dictionary<string, string> BlockLibrary { get; set; } = new();

    /// <summary>Each library block's icon in the Blocks window: name → a vanilla Map16 tile drawn
    /// as a placeholder (ponytail: until there is art of our own). A block without one has none.</summary>
    public Dictionary<string, int> BlockIcons { get; set; } = new();

    /// <summary>What the blocks assemble with: our driver (GpsInsert.Driver) or GPS's driver and
    /// shared routines as imported from a GPS folder — path ("main.asm", "defines.asm", "routines/x.asm") → source.</summary>
    public Dictionary<string, string> GpsFiles { get; set; } = new();

    /// <summary>The project's Asar patches, in the order the build applies them
    /// (reference/PATCHES.md). In the .pdp so sharing the file shares them; a disabled patch is
    /// kept and not applied.</summary>
    public List<PatchEntry> Patches { get; set; } = new();

    public sealed class PatchEntry
    {
        /// <summary>"name.asm": letters, digits, _ and -, as a block's.</summary>
        public string Name { get; set; } = "";
        public bool Enabled { get; set; } = true;
        public string Source { get; set; } = "";
        /// <summary>What the patch includes (incsrc and incbin): path relative to the patch →
        /// the file's bytes, base64 in the .pdp. Each patch's own, so two patches can each ship
        /// a defines.asm.</summary>
        public Dictionary<string, byte[]> Files { get; set; } = new();
    }

    /// <summary>Patches Pipe Dream offers by name (the SA-1 Pack and the like), by id and pinned
    /// version: a reference into <see cref="PipeDream.BuiltinPatches"/>, never the source. An entry
    /// switched off keeps its pin, so switching it back on builds what it built before.</summary>
    public List<BuiltinPatchRef> BuiltinPatches { get; set; } = new();

    public sealed class BuiltinPatchRef
    {
        public string Id { get; set; } = "";
        public string Version { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public bool Enabled { get; set; } = true;
    }

    /// <summary>The SA-1 Pack's entry when it is switched on (reference/SA1_PORT.md).</summary>
    [JsonIgnore]
    public BuiltinPatchRef? Sa1 => BuiltinPatches.FirstOrDefault(b => b.Id == PipeDream.BuiltinPatches.Sa1.Id && b.Enabled);

    /// <summary>The custom sprites the project has (reference/PIXI_PORT.md): name → the sprite's
    /// config, ASM and included files. A sprite in no slot (<see cref="SpriteSlots"/>) stays here
    /// and is not inserted.</summary>
    public Dictionary<string, SpriteEntry> Sprites { get; set; } = new();

    /// <summary>Which sprite runs in which slot: "1A" (global, 00-DF) or "105:B0" (level 105's
    /// B0-BF) → a name in <see cref="Sprites"/>. What PIXI reads from list.txt; one sprite may
    /// sit in several slots.</summary>
    public Dictionary<string, string> SpriteSlots { get; set; } = new();

    /// <summary>What every sprite assembles with, as imported from a PIXI folder: path
    /// ("routines/GetDrawInfo.asm", "ExtraDefines/x.asm", "sprites/_header.asm") → source.
    /// The user's own files: Pipe Dream ships none of PIXI's (it is GPL).</summary>
    public Dictionary<string, string> PixiFiles { get; set; } = new();

    public sealed class SpriteEntry
    {
        /// <summary>"sprite", "shooter" or "generator": which slots it can take (00-BF, C0-CF,
        /// D0-DF) and which folder's _header.asm it assembles with; an ASM-only kind
        /// (<see cref="PixiImport.AsmOnlyKinds"/>), or "overworld" (<see cref="PixiImport.Overworld"/>).</summary>
        public string Kind { get; set; } = "sprite";
        /// <summary>PIXI's JSON (<see cref="PixiConfig"/>); a .cfg is converted at import.</summary>
        public string Config { get; set; } = "";
        public string Source { get; set; } = "";
        /// <summary>What the ASM includes: path relative to it → bytes, as a patch's.</summary>
        public Dictionary<string, byte[]> Files { get; set; } = new();
    }

    /// <summary>The project's music: songs, samples, sample groups and sound effects, as AddmusicK
    /// reads them (reference/AMK_PORT.md). A separate object so an older .pdp still loads unchanged.</summary>
    public MusicState Music { get; set; } = new();

    /// <summary>The project's UberASM: resources, library, routines, the other code files and the list, as UberASM Tool reads
    /// them (reference/UBERASM_PORT.md). A separate object so an older .pdp still loads unchanged.</summary>
    public UberState Uber { get; set; } = new();

    /// <summary>LM ExAnimation (reference/EXANIMATION.md): the encoded record per level (key =
    /// level hex, value = ExAnimation.Encode hex, alt-file index in its header) and the global
    /// list's. Source files 60-63 live in <see cref="Gfx"/> under their ids.</summary>
    public ExAnimationState ExAnimation { get; set; } = new();

    /// <summary>Named tilemaps kept to reuse across levels — a layer-2 background (the low
    /// bytes a <see cref="LevelState.BgTilemap"/> holds) or a layer-3 map (LM's LT3 shape, as
    /// <see cref="LevelState.Layer3Tilemap"/>) — keyed by the user's name. Project-scoped like
    /// Map16, so it travels in the .pdp with the levels that use it.</summary>
    public Dictionary<string, TilemapPreset> Tilemaps { get; set; } = new();

    /// <summary>The overworld's edits. Project-scoped: there is one overworld. A separate object
    /// so an older .pdp still loads unchanged.</summary>
    public OverworldState Overworld { get; set; } = new();

    public sealed class OverworldState
    {
        /// <summary>Layer 2 as 0x2000 little-endian tilemap words, base64 — the decoded shape of
        /// the ROM's two RLE streams (<see cref="PipeDream.Overworld.DecodeLayer2"/>).</summary>
        public string? Layer2 { get; set; }
        /// <summary>Layer 1 as 0x800 little-endian Map16 tile numbers, base64 — the engine's
        /// index order (<see cref="PipeDream.Overworld.Layer1Index"/>).</summary>
        public string? Layer1 { get; set; }
        /// <summary>Lunar Magic's per-tile level table as 0x800 translevel bytes, base64, in the
        /// same order as <see cref="Layer1"/>. Only a ROM with LM's table has one.</summary>
        public string? Translevels { get; set; }
        /// <summary>The base event each translevel's exits fire, 0x80 bytes base64
        /// (<see cref="PipeDream.Overworld.BaseEvents"/>).</summary>
        public string? BaseEvents { get; set; }
        /// <summary>The direction each of a translevel's four exits opens, 0x60 packed bytes
        /// base64 (<see cref="PipeDream.Overworld.ExitDirs"/>).</summary>
        public string? ExitDirs { get; set; }
        /// <summary>The star/pipe warps as one block, 8 bytes a slot, base64
        /// (<see cref="PipeDream.Overworld.WarpTable"/>).</summary>
        public string? Warps { get; set; }
        /// <summary>The exit paths as one block — sources, destinations and arrival tiles,
        /// base64 (<see cref="PipeDream.Overworld.ExitTable"/>).</summary>
        public string? Exits { get; set; }
        /// <summary>The custom overworld sprites, every submap's, in list order. Kept as entries, not
        /// as Lunar Magic packs them: the packing depends on each number's extra-byte count, which the
        /// build's overworld sprite code can change.</summary>
        public List<PipeDream.Overworld.OwSprite>? Sprites { get; set; }
        /// <summary>The layer 2 event pieces as 0xD00 little-endian 8x8 words, base64
        /// (<see cref="PipeDream.Overworld.EventPieces"/>).</summary>
        public string? EventPieces { get; set; }
        /// <summary>Layer 1's Map16 definitions, four little-endian words a tile, base64
        /// (<see cref="PipeDream.Overworld.Layer1Defs"/>).</summary>
        public string? Layer1Defs { get; set; }
        /// <summary>The layer 2 event steps, five bytes each — event, piece word, destination
        /// word — base64 (<see cref="PipeDream.Overworld.PackEventSteps"/>).</summary>
        public string? EventSteps { get; set; }
        /// <summary>Repointed graphics slots per submap ("0"-"6" → record word → GFX file) —
        /// Lunar Magic's Overworld ▸ Submap GFX. Words are a level record's
        /// (<see cref="PipeDream.Overworld.GfxSlotOrder"/>), so a submap's list is stored as the
        /// slots that differ rather than as a whole record.</summary>
        public Dictionary<string, Dictionary<int, int>> GfxSlots { get; set; } = [];
        /// <summary>Edited overworld colours: SNES address of the colour word → BGR555
        /// (<see cref="PipeDream.Palette.OverworldSource"/>). Keyed by address, not by submap and
        /// index, because before prep v32 most of these words were shared by every submap; from
        /// v32 they are words of Lunar Magic's table, one per submap and colour.</summary>
        public Dictionary<int, int> Palette { get; set; } = [];
    }

    public sealed class TilemapPreset
    {
        /// <summary>2 for a layer-2 background, 3 for a layer-3 tilemap.</summary>
        public int Layer { get; set; }
        /// <summary>Base64 of the raw bytes, in exactly the shape the per-level field stores —
        /// applying one IS the per-level import, from memory.</summary>
        public string Data { get; set; } = "";
    }

    public sealed class ExAnimationState
    {
        public Dictionary<string, string> Levels { get; set; } = new();
        public string? Global { get; set; }
        /// <summary>A submap's encoded record, keyed by submap number ("0"-"6", 0 = the main map).
        /// Lunar Magic's overworld ExAnimation is a second table of the same shape as the level
        /// one, so the records are the same bytes — only the table differs.</summary>
        public Dictionary<string, string> Submaps { get; set; } = new();
    }

    public sealed class BaseRomInfo
    {
        public string Sha256 { get; set; } = "";
        public int Size { get; set; }
        public string Title { get; set; } = "";
        /// <summary>RomPrep version applied to the base copy (0 = base used as provided,
        /// e.g. an LM-prepared ROM). When &gt; 0 the pinned hash is of the PREPPED image,
        /// and a shared .pdp can be satisfied by prepping any verified-vanilla ROM.</summary>
        public int PrepVersion { get; set; }
        /// <summary>What <see cref="RomPrep.StampSignature"/> was when this base was stamped.
        /// The version alone cannot tell a base prepped by today's build from one prepped by
        /// last week's build of the SAME version, and the difference is a fix that silently
        /// never reaches the game. Empty on a project written before this existed, which reads
        /// as "unknown" and re-preps once.</summary>
        public string PrepStamp { get; set; } = "";
    }

    public sealed class Map16State
    {
        /// <summary>Allocated Map16 tile count (page-granular); 0 = base ROM's count.</summary>
        public int TileCount { get; set; }
        /// <summary>Vanilla FG/BG def slots: SNES addr hex ("0D8000") → 8 bytes hex (TL,BL,TR,BR raw).</summary>
        public Dictionary<string, string> Slots { get; set; } = new();
        /// <summary>Extended defs (tiles 0x200+): tile hex → 8 bytes hex.</summary>
        public Dictionary<string, string> Ext { get; set; } = new();
        /// <summary>LM acts-as table values: tile hex → foreground tile (0000-7FFF).</summary>
        public Dictionary<string, int> ActsAs { get; set; } = new();
    }

    public sealed class LevelState
    {
        /// <summary>Level header edit: the 5 replacement bytes as hex, or null to keep the
        /// base ROM's header.</summary>
        public string? Header { get; set; }
        /// <summary>Main entrance / entry settings edit: the table bytes as hex (4, or 6 with
        /// Lunar Magic's method-2 bytes), or null
        /// to keep the base ROM's.</summary>
        public string? MainEntrance { get; set; }
        /// <summary>The song the level plays instead of its header's, by the number the Music window shows
        /// (<see cref="LevelMusic"/>), or null for the header's.</summary>
        public int? Song { get; set; }
        public List<ObjectDto> Objects { get; set; } = new();
        /// <summary>Layer-2 object stream, or null to keep whatever the base ROM has. A
        /// non-null list also selects object mode: the build writes a real bank into the
        /// layer-2 pointer, and the mode IS that bank ($FF = background image). So an empty
        /// list converts a background-image level to an empty object layer, and clearing it
        /// back to null restores the base ROM's background.</summary>
        public List<ObjectDto>? Layer2Objects { get; set; }
        /// <summary>Layer 2 as a BACKGROUND IMAGE: the stream's low 16 bits (the bank is
        /// always $FF, which is what selects background mode). null = keep the base ROM's
        /// layer 2. Mutually exclusive with <see cref="Layer2Objects"/> — a level's layer 2
        /// is one or the other — and this wins if both are somehow set.
        ///
        /// Only an address the ROM already uses is offered, because a background's page byte
        /// comes from its address ($E8FE and up = page 1), so a stream cannot be relocated
        /// without recolouring every tile in it.</summary>
        public int? Layer2Background { get; set; }
        public int SpriteMemory { get; set; }
        public int Buoyancy { get; set; }
        public List<SpriteDto> Sprites { get; set; } = new();
        /// <summary>Palette edits: CGRAM index → BGR555 word.</summary>
        public Dictionary<int, int> Palette { get; set; } = new();
        /// <summary>GFX slot overrides: bypass word index (0-15) → GFX file id.</summary>
        public Dictionary<int, int> GfxOverrides { get; set; } = new();
        /// <summary>An edited layer-2 background for this level, base64 of the 0x400 BG Map16 def
        /// indices. Independent of <see cref="Layer2Background"/>, which only says WHICH stream the
        /// level points at: this is the stream's contents.</summary>
        public string? BgTilemap { get; set; }
        /// <summary>The page of each cell in <see cref="BgTilemap"/>, base64 of one byte per
        /// tile, or null for "the page the background already had" — every project saved before
        /// pages were paintable, hydrated against the stream's own plane.</summary>
        public string? BgTilemapPages { get; set; }
        /// <summary>An imported layer-3 tilemap for this level, base64 of the raw 16-bit map
        /// (LM's LT3 file shape), or null to use vanilla's (level mode, option) pick.</summary>
        public string? Layer3Tilemap { get; set; }
        /// <summary>LM's advanced layer-3 bypass for this level — the scroll and blend settings
        /// that would otherwise come from whatever the Layer 3 Option implies — or null to leave
        /// the base ROM's. <see cref="Layer3AdvancedOff"/> tells the two kinds of null apart.</summary>
        public Layer3.Advanced? Layer3Advanced { get; set; }
        /// <summary>True when this level's edit is "no advanced bypass", as opposed to "no edit".
        /// A null <see cref="Layer3Advanced"/> alone cannot say which, and turning the group off
        /// on a base ROM that has it on has to survive a save.</summary>
        public bool Layer3AdvancedOff { get; set; }

        /// <summary>Deep copy, via the same JSON round-trip the file itself makes.</summary>
        public LevelState Clone() =>
            JsonSerializer.Deserialize<LevelState>(JsonSerializer.Serialize(this, JsonOpts), JsonOpts)!;
    }

    public sealed class ObjectDto
    {
        public bool NewScreen { get; set; }
        public int Number { get; set; }
        public int Screen { get; set; }
        public int XNibble { get; set; }
        public int Y { get; set; }
        public int Byte3 { get; set; }
        public int ExtraByte { get; set; } = -1;
        public int Dm16Tile { get; set; } = -1;
        public int Dm16Page { get; set; } = -1;
        public int Dm16ExtX { get; set; } = -1;
        public int Dm16ExtH { get; set; } = -1;
        /// <summary>LM's 32-row band; 0 for everything above row 32.</summary>
        public int Band { get; set; }

        public static ObjectDto From(LevelObject o) => new()
        {
            NewScreen = o.NewScreen, Number = o.Number, Screen = o.Screen, XNibble = o.XNibble,
            Y = o.Y, Byte3 = o.Byte3, ExtraByte = o.ExtraByte, Dm16Tile = o.Dm16Tile,
            Dm16Page = o.Dm16Page, Dm16ExtX = o.Dm16ExtX, Dm16ExtH = o.Dm16ExtH, Band = o.Band,
        };

        public LevelObject ToLevelObject() =>
            new(NewScreen, Number, Screen, XNibble, Y, Byte3, ExtraByte, Dm16Tile,
                Dm16Page, Dm16ExtX, Dm16ExtH, Band);
    }

    public sealed class SpriteDto
    {
        public int Screen { get; set; }
        public int XNibble { get; set; }
        public int Y { get; set; }
        public int Extra { get; set; }
        public int Number { get; set; }
        public byte[]? ExtraBytes { get; set; }
        /// <summary>LM's 32-row band (extended sprite list); 0 for everything above row 31.</summary>
        public int Band { get; set; }

        public static SpriteDto From(Sprite s) => new()
        {
            Screen = s.Screen, XNibble = s.XNibble, Y = s.Y,
            Extra = s.Extra, Number = s.Number, ExtraBytes = s.ExtraBytes, Band = s.Band,
        };

        public Sprite ToSprite() => new(Screen, XNibble, Y, Extra, Number, ExtraBytes, Band);
    }

    /// <summary>Level state for a level number, created on first touch.</summary>
    public LevelState Level(int levelNum)
    {
        string key = levelNum.ToString("X3");
        if (!Levels.TryGetValue(key, out var s)) Levels[key] = s = new LevelState();
        return s;
    }

    public LevelState? LevelOrNull(int levelNum) =>
        Levels.TryGetValue(levelNum.ToString("X3"), out var s) ? s : null;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOpts);

    public static ProjectFile FromJson(string json) =>
        JsonSerializer.Deserialize<ProjectFile>(json, JsonOpts)
        ?? throw new InvalidDataException("empty project file");
}
