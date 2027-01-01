namespace PipeDream.Services;

// EditorSession — custom blocks: the project's block library (ProjectFile.BlockLibrary: name →
// ASM), which tile runs which block (ProjectFile.Blocks), and importing a GPS folder into both.
// The rest of the class: the other EditorSession.*.cs files.
public sealed partial class EditorSession
{
    /// <summary>Import a GPS folder: merge its files and blocks by name (the new copy wins), and
    /// its block assignments over the project's tiles — each tile's block into <see cref="ProjectFile.Blocks"/>,
    /// and each acts-like the list gives into the Map16 editor, where it is an ordinary acts-as
    /// edit (one undo step per value). Returns the status.</summary>
    public string ImportGps(string folder)
    {
        if (Project is null) return "no project open";
        Guard("import the GPS folder", () =>
        {
            string? problem = GpsInsert.Import(folder, out var list, out var files, out var library);
            if (problem is not null) { Report("GPS import: " + problem); return; }

            var missing = ForeignBlockTiles.Where(t => !list.ContainsKey(t)).ToArray();
            if (missing.Length > 0)
            {
                Report($"GPS import: list.txt is missing {missing.Length} base ROM block(s), starting at tile ${missing[0]:X3}. Choose the GPS folder for this ROM.");
                return;
            }
            if (list.Any(kv => kv.Key >= 0x4000 || kv.Value.ActsLike >= 0x4000) && Map16?.ActsAs(0x4000) is null)
            {
                Report("GPS import: block assignments or acts-like values use pages 40-7F, but the base ROM has no second acts-like table.");
                return;
            }

            // Earlier assignments stay in the project, so keep their routines and includes too.
            foreach (var (path, text) in Project.Data.GpsFiles) files.TryAdd(path, text);
            Project.Data.GpsFiles = files;
            foreach (var (name, asm) in library) Project.Data.BlockLibrary[name] = asm;
            foreach (var (tile, e) in list)
            {
                string key = tile.ToString("X3");
                Project.Data.Blocks[key] = e.File;
                Project.Data.RemovedBaseBlocks?.Remove(key);
            }
            var acts = list.Where(kv => kv.Value.ActsLike >= 0).GroupBy(kv => kv.Value.ActsLike).ToList();
            string actsNote = acts.Count == 0 ? ""
                : Map16 is { HasActsAs: true }
                    ? $", {acts.Sum(g => g.Count())} acts-like value(s) into the Map16 editor"
                    : $"; {acts.Sum(g => g.Count())} acts-like value(s) NOT applied (the base has no acts-like table)";
            if (Map16 is { HasActsAs: true })
                foreach (var g in acts) Map16.SetActsAs(g.Select(kv => kv.Key), g.Key);
            Project.MarkDirty();
            Project.Save();
            Report($"imported GPS folder: {library.Count} block(s), {list.Count} block tile(s){actsNote}");
        }, folder);
        return Status;
    }

    // ---- the library ----

    /// <summary>Whether the project has a block driver (main.asm), which every block needs: our
    /// own, put in with the first block (<see cref="GpsInsert.Driver"/>), or an imported GPS folder's.</summary>
    public bool HasGpsDriver => Project?.Data.GpsFiles.ContainsKey("main.asm") == true;

    /// <summary>Why custom blocks cannot be managed here, or null when they can: the base ROM
    /// already carries blocks gps.exe inserted, and until their GPS folder is imported the project
    /// does not have their ASM — a build would clean them out (<see cref="GpsInsert.ForeignBlocks"/>).</summary>
    public string? BlocksLockedReason => ForeignBlockTiles is { Length: > 0 } missing
        ? GpsInsert.MissingSource(missing)
        : null;

    private int[] ForeignBlockTiles
    {
        get
        {
            if (Project is null || Rom is null) return [];
            // While locked, only a folder import can change coverage. It replaces GpsFiles.
            if (blocksLock is not { } c || c.Rom != Rom || c.Files != Project.Data.GpsFiles)
                blocksLock = c = (Rom, Project.Data.GpsFiles, GpsInsert.ForeignBlocks(Rom, Project.Data));
            return c.Tiles;
        }
    }
    private (Rom Rom, Dictionary<string, string> Files, int[] Tiles)? blocksLock;

    /// <summary>The library's block names, sorted.</summary>
    public IReadOnlyList<string> BlockNames =>
        Project?.Data.BlockLibrary.Keys.Order(StringComparer.OrdinalIgnoreCase).ToList() ?? [];

    /// <summary>A library block's ASM, or null.</summary>
    public string? BlockSource(string name) => Project?.Data.BlockLibrary.GetValueOrDefault(name);

    /// <summary>What a library block says it does (its first print), or null. Our template prints
    /// the block's own name, which says nothing the name column doesn't, so that reads as none.</summary>
    public string? BlockDescription(string name)
        => BlockSource(name) is { } asm && GpsInsert.Description(asm) is { Length: > 0 } d
           && !d.Equals(Path.GetFileNameWithoutExtension(name), StringComparison.OrdinalIgnoreCase) ? d : null;

    /// <summary>Replace a library block's ASM. An unchanged text is not an edit.</summary>
    public void SetBlockSource(string name, string asm)
    {
        if (Project is null || BlocksLockedReason is not null || !Project.Data.BlockLibrary.TryGetValue(name, out var old) || old == asm) return;
        Project.Data.BlockLibrary[name] = asm;
        Project.MarkDirty();
    }

    /// <summary>Add a block to the library from the template and return its name through
    /// <paramref name="made"/>. Nothing is assigned: that is <see cref="AssignBlock"/>.</summary>
    public string NewBlock(string name, out string? made) => AddBlock(name, null, out made);

    /// <summary>Add an .asm file from disk to the library under its file name.</summary>
    public string ImportBlockFile(string path, out string? made)
    {
        made = null;
        string? asm = null;
        if (!Guard("read the block", () => asm = File.ReadAllText(path), path)) return Status;
        return AddBlock(Path.GetFileNameWithoutExtension(path), asm, out made);
    }

    // ---- the external editor ----

    /// <summary>The editor's name for the UI ("Code", "notepad++"), null when the OS picks.</summary>
    public string? TextEditorName => Config.TextEditorPath is { } p ? Path.GetFileNameWithoutExtension(p) : null;

    public string? TextEditorPath => Config.TextEditorPath;

    public void SetTextEditor(string? path)
    {
        Config.TextEditorPath = path;
        SaveConfig();
    }

    /// <summary>A block or patch open in the external editor: the temp copy it edits, when that
    /// copy was last read back, and where a save there goes.</summary>
    private sealed record ExternalBlock(Project Project, string Key, string Path, DateTime Read, Action<string> Save);
    private readonly Dictionary<string, ExternalBlock> external = new();

    /// <summary>Open a library block in the user's text editor. The block lives in the .pdp, so the
    /// editor gets a temp copy, and each save there comes back into the library on the next
    /// <see cref="Tick"/>. Returns the status.</summary>
    public string OpenBlockExternally(string name)
    {
        if (Project is null) return Report2("no project open");
        if (BlocksLockedReason is { } locked) return Report2(locked);
        if (BlockSource(name) is not { } asm) return Report2($"{name} is not in the library");
        return OpenExternally("block:" + name, name, asm, text => SetBlockSource(name, text));
    }

    /// <summary>Hand <paramref name="asm"/> to the user's text editor as a temp file named
    /// <paramref name="name"/>; a save there goes to <paramref name="save"/> on the next
    /// <see cref="Tick"/>. <paramref name="key"/> tells a block from a patch of the same name.</summary>
    private string OpenExternally(string key, string name, string asm, Action<string> save)
    {
        string? editor = Config.TextEditorPath;
        if (editor is not null && !File.Exists(editor) && !Directory.Exists(editor))
            return Report2($"text editor not found at {editor} — File → Preferences");
        string path = external.TryGetValue(key, out var open) && open.Project == Project ? open.Path
            : Path.Combine(Directory.CreateTempSubdirectory("pipedream-asm-").FullName, name);
        if (!Guard("write the file for the editor", () => File.WriteAllText(path, asm), path)) return Status;
        external[key] = new ExternalBlock(Project!, key, path, File.GetLastWriteTimeUtc(path), save);
        try
        {
            System.Diagnostics.Process.Start(editor is null
                ? new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }
                : editor.EndsWith(".app")                              // a macOS bundle runs through open
                    ? new System.Diagnostics.ProcessStartInfo("open", ["-a", editor, path])
                    : new System.Diagnostics.ProcessStartInfo(editor, [path]));
        }
        catch (Exception e) { return Report2($"could not open {name}: {e.Message}"); }
        return Report2($"opened {name} in {TextEditorName ?? "the default editor"}; saving there updates the project");
    }

    /// <summary>Read back every externally open block or patch whose copy was saved since the last look.</summary>
    // ponytail: a stat per open file per frame; a FileSystemWatcher if anyone opens hundreds
    private void PullExternalEdits()
    {
        foreach (var b in external.Values.ToList())
        {
            if (b.Project != Project) { external.Remove(b.Key); continue; }
            if (!File.Exists(b.Path) || File.GetLastWriteTimeUtc(b.Path) is var t && t == b.Read) continue;
            external[b.Key] = b with { Read = t };
            try { b.Save(File.ReadAllText(b.Path)); }
            catch (IOException) { external[b.Key] = b; }                     // mid-save: next tick
        }
    }

    // ---- icons ----

    /// <summary>Vanilla Map16 tiles drawn in the open level's graphics. The first tile is the default.</summary>
    public static readonly int[] BlockIconTiles =
    [
        0x11E, 0x124, 0x130, 0x132, 0x12E, 0x113, 0x112, 0x12D,
        0x16A, 0x16B, 0x16C, 0x16D, 0x02B, 0x006, 0x12C, 0x144,
        0x06A, 0x06B, 0x06C, 0x06D, 0x029, 0x048, 0x06F, 0x12F,
        0x045, 0x046, 0x047, 0x02C, 0x06E, 0x106, 0x01F, 0x000,
        0x100, 0x105, 0x107, 0x133, 0x131, 0x142, 0x1B4, 0x1B5,
    ];

    public int? BlockIcon(string name) => Project?.Data.BlockIcons.TryGetValue(name, out int t) == true ? t : null;

    public void SetBlockIcon(string name, int? tile)
    {
        if (Project is null || !Project.Data.BlockLibrary.ContainsKey(name) || BlockIcon(name) == tile) return;
        if (tile is { } t) Project.Data.BlockIcons[name] = t; else Project.Data.BlockIcons.Remove(name);
        Project.MarkDirty();
    }

    private string AddBlock(string name, string? asm, out string? made)
    {
        made = null;
        if (Project is null) return Report2("no project open");
        if (BlocksLockedReason is { } locked) return Report2(locked);
        name = name.Trim();
        if (name.EndsWith(".asm", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        if (name.Length == 0 || name.Any(c => !(char.IsLetterOrDigit(c) || c is '_' or '-')))
            return Report2("a block name is letters, digits, _ and -");
        if (Project.Data.BlockLibrary.ContainsKey(name + ".asm")) return Report2($"{name}.asm is already in the library");
        made = name + ".asm";
        Project.Data.BlockLibrary[made] = asm ?? BlockTemplate(name);
        if (!HasGpsDriver) Project.Data.GpsFiles = GpsInsert.Driver();
        Project.MarkDirty();
        return Report2($"added {made} to the library");
    }

    /// <summary>Take a block out of the library. One a tile still runs stays, and the status
    /// says how many tiles.</summary>
    public string DeleteBlock(string name)
    {
        if (Project is null) return Report2("no project open");
        if (BlocksLockedReason is { } locked) return Report2(locked);
        int used = Project.Data.Blocks.Values.Count(v => v == name);
        if (used > 0) return Report2($"{name} runs on {used} tile(s) — take it off them first");
        if (!Project.Data.BlockLibrary.Remove(name)) return Report2($"{name} is not in the library");
        Project.Data.BlockIcons.Remove(name);
        Project.MarkDirty();
        return Report2($"deleted {name}");
    }

    // ---- which tile runs what ----

    /// <summary>One tile's block. Acts-like is the Map16 editor's (the live ROM, which is what
    /// the build writes); the handled contacts are read off the LAST BUILD, because a block only
    /// exists on a ROM once it has been assembled into one — empty until then, or when the build
    /// did not include this tile.</summary>
    public sealed record BlockEntry(int Tile, string File, bool InLibrary, int? ActsLike, bool Built, string[] Handled);

    /// <summary>The project's blocks by tile, with what the editor and the last build know about each.</summary>
    public IReadOnlyList<BlockEntry> BlockEntries
    {
        get
        {
            if (Project is null) return [];
            var built = LastBuildBlocks();
            return GpsInsert.BlocksOf(Project.Data).OrderBy(kv => kv.Key).Select(kv =>
            {
                string? key = kv.Key.ToString("X3");
                int? acts = Map16?.ActsAs(kv.Key)
                            ?? (Project.Data.Map16.ActsAs.TryGetValue(key, out int v) ? v : null);
                var onRom = built?.Blocks.GetValueOrDefault(kv.Key);
                return new BlockEntry(kv.Key, kv.Value, Project.Data.BlockLibrary.ContainsKey(kv.Value), acts,
                                      onRom is not null, onRom?.HandledContacts.ToArray() ?? []);
            }).ToList();
        }
    }

    /// <summary>The block a tile runs, or null.</summary>
    public string? BlockFileOf(int tile) => Project?.Data.Blocks.GetValueOrDefault(tile.ToString("X3"));

    /// <summary>Have a Map16 tile run library block <paramref name="name"/>, or with null or
    /// empty take the tile's block away. Pages 02-7F only, as GPS has it. Returns the status.</summary>
    public string AssignBlock(int tile, string? name)
    {
        if (Project is null) return Report2("no project open");
        if (BlocksLockedReason is { } locked) return Report2(locked);
        if (tile is < 0x200 or >= 0x8000) return Report2($"tile {tile:X3} cannot be a custom block (pages 02-7F only)");
        string key = tile.ToString("X3");
        if (string.IsNullOrEmpty(name))
        {
            if (!Project.Data.Blocks.Remove(key)) return Report2($"tile {key} has no block");
            if (Map16?.CustomBlock(tile) is not null)
                (Project.Data.RemovedBaseBlocks ??= []).Add(key);
            Project.MarkDirty();
            return Report2($"tile {key}: block removed");
        }
        if (!Project.Data.BlockLibrary.ContainsKey(name)) return Report2($"{name} is not in the library");
        Project.Data.Blocks[key] = name;
        Project.Data.RemovedBaseBlocks?.Remove(key);
        Project.MarkDirty();
        return Report2($"tile {key}: {name}");
    }

    private string Report2(string s) { Report(s); return s; }

    /// <summary>A block that does nothing on any contact, laid out as GPS reads one: the header
    /// byte, then one JMP per contact in GPS's order, each landing on RTL. Ours, not GPS's
    /// template.asm (no licence); the layout is GPS's documented format.</summary>
    internal static string BlockTemplate(string name) => $"""
        ; {name} — a custom block. Pipe Dream inserts it with GPS's main.asm at build.
        ;
        ; The header byte picks the contact list: $42 is the ten contacts below; $37 adds
        ; "wall feet" and "wall body" (two more JMPs) for wall-running. One JMP per contact,
        ; in this order; a contact the block ignores lands on RTL.
        ; Routines are called as macros (%erase_block(), %create_smoke(), ...) once a GPS folder is imported.
        db $42
        JMP MarioBelow : JMP MarioAbove : JMP MarioSide
        JMP SpriteV : JMP SpriteH : JMP MarioCape : JMP MarioFireball
        JMP TopCorner : JMP BodyInside : JMP HeadInside

        MarioBelow:
        MarioAbove:
        MarioSide:
        SpriteV:
        SpriteH:
        MarioCape:
        MarioFireball:
        TopCorner:
        BodyInside:
        HeadInside:
            RTL

        print "{name}"

        """;

    // ---- the last build ----

    private (string Path, DateTime Written, GpsBlocks? Blocks)? lastBuildBlocks;

    /// <summary>GPS's tables as the last build left them, re-read when the build output changes.</summary>
    private GpsBlocks? LastBuildBlocks()
    {
        if (Project is null) return null;
        string path = Path.Combine(Project.Folder, "build", Project.Name + ".smc");
        if (!File.Exists(path)) return null;
        var written = File.GetLastWriteTimeUtc(path);
        if (lastBuildBlocks is { } c && c.Path == path && c.Written == written) return c.Blocks;
        GpsBlocks? blocks = null;
        try { blocks = GpsBlocks.Read(Rom.Load(path)); } catch (Exception e) when (FileProblem.IsFile(e)) { }
        lastBuildBlocks = (path, written, blocks);
        return blocks;
    }
}
