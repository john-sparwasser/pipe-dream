namespace PipeDream.Services;

// EditorSession — custom sprites: the project's PIXI-style sprite library (ProjectFile.Sprites),
// which slot runs which (ProjectFile.SpriteSlots), and the shared files they assemble with
// (ProjectFile.PixiFiles) — reference/PIXI_PORT.md. Like the block library, these edits mark the
// project dirty and are not undoable. Placing sprites in a level is EditorSession.Sprites.cs.
// The rest of the class: the other EditorSession.*.cs files.
public sealed partial class EditorSession
{
    /// <summary>One library sprite as a list shows it: its slots ("1A", "105:B0"), acts-like, and
    /// its first Lunar Magic list name. A config that does not read has its problem as the name.
    /// <paramref name="Sa1"/> is its SA-1 badge and <paramref name="Sa1Tip"/> why (EditorSession.Sa1).</summary>
    public sealed record CustomSpriteInfo(string Name, string Kind, IReadOnlyList<string> Slots, int ActLike, string Description,
                                          string? Sa1 = null, string? Sa1Tip = null);

    internal IReadOnlyDictionary<string, string> SpriteSlotOwners => Project?.Data.SpriteSlots ?? new();

    /// <summary>The project's custom sprites, by name.</summary>
    public IReadOnlyList<CustomSpriteInfo> CustomSprites
    {
        get
        {
            if (Project is null) return [];
            var slots = Project.Data.SpriteSlots.GroupBy(s => s.Value).ToDictionary(g => g.Key, g => g.Select(s => s.Key).Order().ToList());
            return Project.Data.Sprites.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase).Select(s =>
            {
                var (actLike, description) = (0, "");
                if (PixiImport.HasConfig(s.Value.Kind))
                    try { var c = PixiConfig.Parse(s.Value.Config); (actLike, description) = (c.ActLike, c.Collection.FirstOrDefault()?.Name ?? ""); }
                    catch (FormatException e) { description = "config: " + e.Message; }
                var (sa1, tip) = Sa1Badge(Sa1Report.Sprite(s.Value, s.Key));
                return new CustomSpriteInfo(s.Key, s.Value.Kind, slots.GetValueOrDefault(s.Key) ?? [], actLike, description, sa1, tip);
            }).ToList();
        }
    }

    /// <summary>A sprite's config JSON, or null.</summary>
    public string? CustomSpriteConfig(string name) => FindSprite(name)?.Config;

    /// <summary>Replace a sprite's config. Refused, with the reason, when PIXI could not read it (an overworld sprite's:
    /// when it is not BOWSIE's tooltip JSON, <see cref="Overworld.ParseSpriteLook"/>).</summary>
    public string SetCustomSpriteConfig(string name, string json)
    {
        if (Project is null) return Report2("no project open");
        if (FindSprite(name) is not { } s) return Report2($"{name} is not in the project");
        try { if (s.Kind == PixiImport.Overworld) Overworld.ParseSpriteLook(json); else PixiConfig.Parse(json); }
        catch (FormatException e) { return Report2($"{name}: config not saved: {e.Message}"); }
        if (s.Config == json) return Status;
        s.Config = json;
        return Report2(Dirty($"{name} config saved"));
    }

    /// <summary>A sprite's ASM, or null.</summary>
    public string? CustomSpriteSource(string name) => FindSprite(name)?.Source;

    /// <summary>Replace a sprite's ASM. An unchanged text is not an edit.</summary>
    public void SetCustomSpriteSource(string name, string asm)
    {
        if (Project is null || FindSprite(name) is not { } s || s.Source == asm) return;
        s.Source = asm;
        Project.MarkDirty();
        RefreshOwSpriteExtra();
    }

    /// <summary>Add a sprite of <paramref name="kind"/> from the template, in no slot yet. A cluster
    /// or extended sprite is ASM alone.</summary>
    public string NewCustomSprite(string name, string kind, out string? made)
    {
        if (!PixiImport.HasConfig(kind))
            return AddSprite(name, new ProjectFile.SpriteEntry { Kind = kind, Source = SpriteTemplate(name.Trim(), kind) }, out made);
        var config = new PixiConfig { Type = kind == "sprite" ? 1 : 2, AsmFile = name.Trim() + ".asm" };
        config.Collection.Add(new PixiConfig.CollectionEntry { Name = name.Trim() });
        return AddSprite(name, new ProjectFile.SpriteEntry { Kind = kind, Config = config.ToJson(), Source = SpriteTemplate(name.Trim(), kind) }, out made);
    }

    /// <summary>Add one sprite from disk: a .json or .cfg, the ASM it names and what that includes
    /// (an ASM-only sprite: its .asm). Its kind comes from the folder it sits in, as PIXI's would
    /// (shooters/, generators/, cluster/, extended/, misc_sprites/smoke/…), unless <paramref name="kind"/> says: an
    /// overworld sprite sits in a sprites/ folder as a PIXI one does.</summary>
    public string ImportCustomSpriteFile(string path, out string? made, string? kind = null)
    {
        made = null;
        string folder = Path.GetFileName(Path.GetDirectoryName(path) ?? "").ToLowerInvariant();
        kind ??= folder switch
        {
            "shooters" => "shooter", "generators" => "generator",
            _ when PixiImport.AsmOnlyKinds.Contains(folder) => folder,
            _ => "sprite",
        };
        ProjectFile.SpriteEntry? entry = null;
        List<string> missing = [];
        try
        {
            if (!Guard("read the sprite", () => entry = PixiImport.ReadSprite(path, kind, out missing), path)) return Status;
        }
        catch (FormatException e) { return Report2($"{Path.GetFileName(path)}: {e.Message}"); }
        string status = AddSprite(Path.GetFileNameWithoutExtension(path), entry!, out made);
        if (made is null) return status;
        if (entry!.Files.Count > 0) status += $" with {entry.Files.Count} included file(s)";
        if (missing.Count > 0) status += "; not found beside it: " + string.Join(", ", missing);
        return Report2(status);
    }

    /// <summary>
    /// Import a PIXI folder: each assigned sprite (replacing a library sprite of the same
    /// name), its slots, and the shared files. The status counts what came in and names what did not.
    /// </summary>
    public string ImportPixiFolder(string dir)
    {
        if (Project is null) return Report2("no project open");
        PixiImport.Folder? f = null;
        if (!Guard("read the PIXI folder", () => f = PixiImport.ReadFolder(dir), dir)) return Status;
        if (f!.Sprites.Count == 0 && f.Files.Count == 0 && f.Problems.Count == 0)
            return Report2("Choose a PIXI folder or use Import for individual sprites.");
        var d = Project.Data;
        int imported = 0;
        foreach (var (name, entry) in f.Sprites)
        {
            // Discovery without assignments must not change what an existing slot runs.
            if (f.Slots.Count == 0 && d.Sprites.ContainsKey(name))
            {
                f.Problems.Add($"Skipped {name} because a sprite with that name is already in the project");
                continue;
            }
            d.Sprites[name] = entry;
            imported++;
        }
        foreach (var (slot, name) in f.Slots) d.SpriteSlots[slot] = name;
        foreach (var (path, text) in f.Files) d.PixiFiles[path] = text;
        Dirty("");
        string status = $"imported {imported} sprite(s) into {f.Slots.Count} slot(s), {f.Files.Count} shared file(s)";
        if (f.Problems.Count > 0) status += "; " + string.Join("; ", f.Problems);
        return Report2(status);
    }

    /// <summary>Put a sprite in a slot ("1A", "105:B0", "cluster 01"), or empty the slot with a null
    /// name. The slot must suit the sprite: 00-BF a sprite, C0-CF a shooter, D0-DF a generator,
    /// "cluster NN" a cluster sprite, "smoke NN" a smoke one, and so on.</summary>
    public string SetSpriteSlot(string slot, string? name)
    {
        if (Project is null) return Report2("no project open");
        if (PixiImport.NormalSlot(slot) is not { } key) return Report2($"\"{slot}\" is not a sprite slot (00-DF, level:B0-BF, or a type and its slot: cluster 01, smoke 00…)");
        if (name is null)
            return Report2(Project.Data.SpriteSlots.Remove(key) ? Dirty($"slot {key} emptied") : $"slot {key} was empty");
        if (FindSprite(name) is not { } s) return Report2($"{name} is not in the project");
        if (PixiImport.SlotKind(key) != s.Kind) return Report2($"slot {key} holds a {PixiImport.SlotKind(key)}, and {name} is a {s.Kind}");
        if (Project.Data.SpriteSlots.GetValueOrDefault(key) == name) return Status;
        Project.Data.SpriteSlots[key] = name;
        return Report2(Dirty($"{name} in slot {key}"));
    }

    /// <summary>
    /// Give a sprite exactly the slots in <paramref name="list"/> ("1A, 105:B0", commas or spaces):
    /// slots it had and the list leaves out are emptied, the listed ones taken (from any sprite in
    /// them). Nothing changes when one listed slot is not a slot or does not suit the sprite.
    /// </summary>
    public string SetCustomSpriteSlots(string name, string list)
    {
        var wanted = new List<string>();
        var tokens = list.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < tokens.Length; i++)
        {
            string raw = tokens[i];
            // A kind's slot is two words ("overworld 05", "cluster 01"): the kind takes the number after it.
            if (PixiImport.NormalSlot(raw) is null && i + 1 < tokens.Length && PixiImport.NormalSlot($"{raw} {tokens[i + 1]}") is not null)
                raw = $"{raw} {tokens[++i]}";
            wanted.Add(raw);
        }
        return AssignSpriteSlots(name, wanted);
    }

    internal string AssignSpriteSlots(string name, IEnumerable<string> selections)
    {
        if (Project is null) return Report2("no project open");
        if (FindSprite(name) is not { } s) return Report2($"{name} is not in the project");
        var wanted = new List<string>();
        foreach (string raw in selections)
        {
            if (PixiImport.NormalSlot(raw) is not { } key) return Report2($"Invalid sprite slot {raw}");
            if (PixiImport.SlotKind(key) != s.Kind) return Report2($"slot {key} holds a {PixiImport.SlotKind(key)}, and {name} is a {s.Kind}");
            wanted.Add(key);
        }
        var slots = Project.Data.SpriteSlots;
        var before = slots.Where(p => p.Value == name).Select(p => p.Key).Order().ToList();
        if (before.SequenceEqual(wanted.Distinct().Order())) return Status;
        foreach (string old in before) slots.Remove(old);
        foreach (string key in wanted) slots[key] = name;
        return Report2(Dirty(wanted.Count == 0 ? $"{name} is in no slot" : $"{name} in slot(s) {string.Join(", ", wanted.Distinct().Order())}"));
    }

    /// <summary>Open a sprite's ASM in the user's text editor, as a block's opens: a temp copy,
    /// saves read back on the next <see cref="Tick"/>.</summary>
    public string OpenCustomSpriteExternally(string name)
    {
        if (Project is null) return Report2("no project open");
        if (CustomSpriteSource(name) is not { } asm) return Report2($"{name} is not in the project");
        // The temp file is named for the sprite; one from a subfolder ("sub/thing") gets no folder.
        return OpenExternally("sprite:" + name, name.Replace('/', '_') + ".asm", asm, text => SetCustomSpriteSource(name, text));
    }

    /// <summary>Take a sprite, its files and its slots out of the project.</summary>
    public string DeleteCustomSprite(string name)
    {
        if (Project is null) return Report2("no project open");
        if (!Project.Data.Sprites.Remove(name)) return Report2($"{name} is not in the project");
        foreach (var slot in Project.Data.SpriteSlots.Where(s => s.Value == name).Select(s => s.Key).ToList())
            Project.Data.SpriteSlots.Remove(slot);
        return Report2(Dirty($"deleted {name}"));
    }

    // Manual entry also covers shooters and generators, which have no catalog row.
    private bool HasCustomSpriteSlot(int number)
        => number != Sprite.GoalTape && Project?.Data.SpriteSlots is { } slots &&
           (slots.ContainsKey($"{number:X2}") || slots.ContainsKey($"{LevelNum:X3}:{number:X2}"));

    // Project slots only reach the ROM at build time. Match SpriteInsert.SetRecordSizes
    // here so switching the extra bit in the editor uses the correct record immediately.
    private int SpriteRecordSize(int extra, int number)
    {
        if (number == Sprite.GoalTape) return 3;
        if (extra >= 2 && Project is { } project)
        {
            var slots = project.Data.SpriteSlots;
            if (number is >= 0xB0 and <= 0xBF && slots.Keys.Any(k => k.Contains(':')))
                return 3 + SpriteInsert.PerLevelExtraBytes;
            if (slots.TryGetValue($"{number:X2}", out var name) && CustomSpriteConfig(name) is { } text)
            {
                try
                {
                    var config = PixiConfig.Parse(text);
                    return 3 + (extra == 3 ? config.ExtraBytesSet : config.ExtraBytes);
                }
                catch (FormatException) { } // As in the catalog, ignore an unreadable config.
            }
        }
        return Rom?.SpriteEntrySize(extra, number) ?? 3;
    }

    /// <summary>
    /// The custom sprites this level can place, for the Sprites catalog: every Lunar Magic list
    /// entry (the config's Collection) of each sprite in a global slot or this level's own B0-BF,
    /// as the number with the custom extra bits (3 for an entry with the extra bit) and the entry's
    /// extra bytes, as many as the config gives that extra bit. A sprite with no entries is listed
    /// once under its name. A level's own sprite hides the global one in its slot, as in the game.
    /// One in slot 7B is left out: placed, that number is the goal tape.
    /// </summary>
    private IEnumerable<CatalogItem> CustomSpriteCatalog()
    {
        if (Project is null || Rom is null || Scene is null) return [];
        bool perLevel = Project.Data.SpriteSlots.Keys.Any(k => k.Contains(':'));
        var tiles = SpriteRender.LoadMap16Tiles(Rom, SpriteRender.ResolveSpFiles(Rom, Scene.Level.Header, LevelNum));
        var items = new List<CatalogItem>();
        foreach (var (n, (name, kind, c)) in LevelCustomSprites())
        {
            if (kind != "sprite" || n == Sprite.GoalTape) continue;
            var entries = c.Collection.Count > 0 ? c.Collection : [new PixiConfig.CollectionEntry { Name = name }];
            foreach (var e in entries)
            {
                // With per-level sprites in the project, every B0-BF record is 4 extra bytes (SpriteInsert).
                int count = n is >= 0xB0 and <= 0xBF && perLevel ? SpriteInsert.PerLevelExtraBytes : e.ExtraBit ? c.ExtraBytesSet : c.ExtraBytes;
                var bytes = count > 0 ? e.Bytes[..Math.Min(count, 12)] : null;
                items.Add(new CatalogItem
                {
                    Number = n, Name = e.Name.Length > 0 ? e.Name : name,
                    Extra = e.ExtraBit ? 3 : 2, ExtraBytes = bytes,
                    Thumb = Catalog.CustomThumb(c, SpriteMap16.Pick(c, e.ExtraBit, bytes, 0, 0), tiles, Scene.Palettes[0]),
                    Size = Catalog.ThumbSize,
                });
            }
        }
        return items;
    }

    /// <summary>The custom sprites this level runs, by number: each global slot, then the level's
    /// own B0-BF, which hide the global one in their slot, as in the game. Sprites whose config does
    /// not parse are left out.</summary>
    private SortedDictionary<int, (string Name, string Kind, PixiConfig Config)> LevelCustomSprites()
    {
        var found = new SortedDictionary<int, (string, string, PixiConfig)>();
        if (Project is null) return found;
        string level = $"{LevelNum:X3}:";
        foreach (var (slot, name) in Project.Data.SpriteSlots.Where(s => !s.Key.Contains(':') && PixiImport.SlotKind(s.Key) is { } k && PixiImport.HasConfig(k))
                                     .Concat(Project.Data.SpriteSlots.Where(s => s.Key.StartsWith(level))))
        {
            if (FindSprite(name) is not { } s) continue;
            try { found[Convert.ToInt32(slot[(slot.IndexOf(':') + 1)..], 16)] = (name, s.Kind, PixiConfig.Parse(s.Config)); }
            catch (FormatException) { }
        }
        return found;
    }

    /// <summary>The configs the level overlay draws custom placements from, by number; null when the
    /// project inserts no custom sprites, so extra bits 2/3 stay whatever the base makes them.</summary>
    private IReadOnlyDictionary<int, PixiConfig>? LevelCustomConfigs()
        => Project?.Data.SpriteSlots.Keys.Any(PixiImport.IsPixiSlot) == true ? LevelCustomSprites().ToDictionary(p => p.Key, p => p.Value.Config) : null;

    private ProjectFile.SpriteEntry? FindSprite(string name) => Project?.Data.Sprites.GetValueOrDefault(name);

    /// <summary>Mark the project edited, drop the sprite catalog, which lists the library, and redraw
    /// the level's sprites, whose custom ones draw from it.</summary>
    private string Dirty(string status)
    {
        Project!.MarkDirty();
        spriteCatalog = null;
        RefreshOwSpriteExtra();
        if (Sprites is not null) RefreshSprites();
        return status;
    }

    private string AddSprite(string name, ProjectFile.SpriteEntry entry, out string? made)
    {
        made = null;
        if (Project is null) return Report2("no project open");
        name = name.Trim();
        if (name.Length == 0 || name.Any(c => !(char.IsLetterOrDigit(c) || c is '_' or '-' or ' ')))
            return Report2("a sprite name is letters, digits, spaces, _ and -");
        if (Project.Data.Sprites.ContainsKey(name)) return Report2($"{name} is already in the project");
        Project.Data.Sprites[name] = entry;
        made = name;
        return Report2(Dirty($"added {name}"));
    }

    /// <summary>A sprite that does nothing yet: the two entry points of PIXI's format, as
    /// prints. Either may be left out, and a shooter or generator runs only MAIN; an ASM-only
    /// sprite has MAIN alone.</summary>
    internal static string SpriteTemplate(string name, string kind) => kind == PixiImport.Overworld ? $"""
        ; {name}
        ;
        ; An overworld sprite, run by BOWSIE's system. init runs once when the map loads it, main every
        ; frame; both end in RTL, with the data bank already set. Shared routines are macros:
        ; %get_draw_info(), %sub_offscreen(), %spawn_sprite()… !extra is how many extra bytes its
        ; placements carry, 0-8.

        !extra = 0

        init:
            RTL

        main:
            RTL

        """ : !PixiImport.HasConfig(kind) ? $"""
        ; {name}
        ;
        ; A custom {kind} sprite. MAIN runs every frame with X (and Y) the slot and the data bank set
        ; to its own, frozen or not ($9D), and ends in RTL. Its number is its assigned slot plus
        ; !{PixiImport.PixiName(kind)}Offset.{(kind == "extended" ? "\n; A CAPE entry, if printed, runs while the cape spins; without one the cape passes through it." : "")}

        print "MAIN ",pc
            RTL

        """ : $"""
        ; {name}
        ;
        ; A custom {kind}. INIT runs once when it spawns, MAIN every frame; both end in RTL and are
        ; entered with the data bank unset, so set it yourself (PHB : PHK : PLB ... PLB). Either
        ; may be left out.

        print "INIT ",pc
            RTL

        print "MAIN ",pc
            PHB : PHK : PLB
            PLB
            RTL

        """;
}
