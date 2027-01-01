namespace PipeDream;

/// <summary>
/// An open project on disk: folder layout, base-ROM hash pinning, and the debounced
/// atomic autosave of project.pdp. The base ROM is copied into the folder at creation
/// so a project is self-contained from t0; the copy is private (never shared) — only
/// project.pdp travels between users.
/// </summary>
internal sealed class Project
{
    internal const string RomName = "base.smc";
    internal const string FileName = "project.pdp";
    private const long AutosaveDebounceMs = 1000;

    internal string Folder { get; }
    internal string BaseRomPath => Path.Combine(Folder, RomName);
    internal string FilePath => Path.Combine(Folder, FileName);
    /// <summary>Where projects from before the block library kept their imported GPS folder;
    /// <see cref="Open"/> reads it into the .pdp.</summary>
    internal string GpsFolder => Path.Combine(Folder, "gps");
    internal string Name => Path.GetFileName(Folder.TrimEnd(Path.DirectorySeparatorChar));
    internal ProjectFile Data { get; private set; }

    /// <summary>Set when an edit made the in-memory state newer than project.pdp;
    /// the sync callback (set by the session layer) flushes editor state into Data
    /// right before a save.</summary>
    private bool dirty;
    private long dirtyAtMs;
    internal Action? SyncBeforeSave;

    /// <summary>Edits are in memory but not yet in project.pdp (autosave is debounced).</summary>
    internal bool Dirty => dirty;

    private Project(string folder, ProjectFile data) { Folder = folder; Data = data; }

    /// <summary>Create a new project: folder, private base-ROM copy, initial project.pdp.
    /// A verified-vanilla base is automatically PREPPED (RomPrep: LM-equivalent structures
    /// for the full editing feature set); the pinned hash is then of the prepped image —
    /// deterministic, so a shared .pdp can be reproduced from any vanilla copy.</summary>
    internal static Project Create(string folder, string baseRomSource)
    {
        Directory.CreateDirectory(folder);
        string dest = Path.Combine(folder, RomName);
        CopyRomIn(baseRomSource, dest, overwrite: false);
        int prepVersion = 0;
        if (RomHash.HeaderlessSha256File(dest) == RomHash.VanillaUsSha256 &&
            RomPrep.PrepInPlace(dest) is null)
            prepVersion = RomPrep.Version;
        byte[] bytes = File.ReadAllBytes(dest);
        var data = new ProjectFile
        {
            SpriteBehaviorsMigrated = prepVersion > 0,
            BaseRom = new ProjectFile.BaseRomInfo
            {
                Sha256 = RomHash.HeaderlessSha256(bytes),
                Size = bytes.Length,
                Title = Rom.Load(dest).Title,
                PrepVersion = prepVersion,
                PrepStamp = prepVersion > 0 ? RomPrep.StampSignature : "",
            },
        };
        var p = new Project(folder, data);
        p.Save();
        return p;
    }

    // A foreign base may have its own loader, record format or uses for the extra bits.
    internal bool UsesSpriteProperties => Data.BaseRom.PrepVersion > 0;

    internal Rom LoadBase()
    {
        var rom = Rom.Load(BaseRomPath);
        PrepareSprites(rom);
        return rom;
    }

    internal void PrepareSprites(Rom rom, int[]? originalMemory = null)
    {
        if (!UsesSpriteProperties) return;
        SpriteProperties.ConvertBase(rom, originalMemory);
        bool changed = !Data.SpriteBehaviorsMigrated;
        foreach (var (key, state) in Data.Levels)
        {
            if (state.Sprites.Count == 0 || !RomBuilder.IsLevelKey(key, out int level)) continue;
            int mode = state.Header is { } h ? Convert.FromHexString(h)[1] : rom.ReadByte(rom.Layer1Pointer(level) + 1);
            bool vertical = rom.IsVerticalMode(mode);
            foreach (var s in state.Sprites)
            {
                if (!Data.SpriteBehaviorsMigrated)
                    s.Extra = SpriteProperties.LegacyExtra(s.ToSprite(), vertical, state.SpriteMemory);
                // Projects that already migrated the binary choices still lack these bytes.
                if (s.ExtraBytes is { Length: > 0 } || !SpriteProperties.UsesByte(s.Number, s.Extra)) continue;
                s.ExtraBytes = [SpriteProperties.LegacyVariant(s.ToSprite(), vertical)];
                changed = true;
            }
        }
        Data.SpriteBehaviorsMigrated = true;
        if (changed) MarkDirty();
    }

    /// <summary>
    /// Copy a ROM into the project and make the copy WRITABLE. File.Copy preserves the source's
    /// attributes, and users' ROMs are often marked read-only (archives, backups) — a read-only
    /// base.smc made the very next step, prepping it in place, throw UnauthorizedAccessException
    /// and the project came out half-built. The copy is ours; the caller's file is left alone.
    /// </summary>
    private static void CopyRomIn(string source, string dest, bool overwrite)
    {
        if (overwrite && File.Exists(dest)) new FileInfo(dest).IsReadOnly = false;
        File.Copy(source, dest, overwrite);
        new FileInfo(dest).IsReadOnly = false;
    }

    /// <summary>Open an existing project by its .pdp path. Throws with a user-facing
    /// message when the base copy is missing or doesn't match the pinned hash — the
    /// caller offers "locate base ROM" recovery via <see cref="AdoptBase"/>.</summary>
    internal static Project Open(string pdpPath)
    {
        var data = ProjectFile.FromJson(File.ReadAllText(pdpPath));
        if (data.SchemaVersion > 1)
            throw new InvalidDataException($"project schema v{data.SchemaVersion} is newer than this editor");
        var p = new Project(Path.GetDirectoryName(Path.GetFullPath(pdpPath))!, data);
        if (data.GpsFiles.Count == 0 && Directory.Exists(p.GpsFolder))
        {
            // ponytail: the folder stays on disk; the .pdp is the copy that counts from here
            (data.GpsFiles, var blocks) = GpsInsert.ReadFolder(p.GpsFolder);
            foreach (var (name, asm) in blocks) data.BlockLibrary.TryAdd(name, asm);
            p.MarkDirty();
        }
        // Before the build carried them, that read kept the blocks but not the files they
        // incsrc (KeyBlkDef.txt), and the build failed on them. Fill those in from the folder
        // still beside the project; nothing to do once they are there.
        if (Directory.Exists(p.GpsFolder) && data.GpsFiles.Count > 0)
            foreach (var (rel, text) in GpsInsert.BlockIncludes(p.GpsFolder, data.BlockLibrary))
                if (data.GpsFiles.TryAdd("blocks/" + rel, text)) p.MarkDirty();
        return p;
    }

    /// <summary>null = base copy present and matching; otherwise a user-facing problem.</summary>
    internal string? ValidateBase()
    {
        if (!File.Exists(BaseRomPath))
            return "base.smc is missing from the project folder — locate the base ROM to restore it.";
        return RomHash.HeaderlessSha256File(BaseRomPath) == Data.BaseRom.Sha256 ? null
            : "base.smc does not match the project's pinned base ROM hash.";
    }

    /// <summary>Recovery for a shared bare .pdp: verify a user-located ROM against the
    /// pinned hash and copy it in as base.smc. For prepped projects a raw VANILLA ROM
    /// also works — it's prepped deterministically and must then match the pin.
    /// Returns a problem string or null.</summary>
    internal string? AdoptBase(string romPath)
    {
        string hash = RomHash.HeaderlessSha256File(romPath);
        if (hash == Data.BaseRom.Sha256)
        {
            CopyRomIn(romPath, BaseRomPath, overwrite: true);
            return null;
        }
        if (Data.BaseRom.PrepVersion > 0 && hash == RomHash.VanillaUsSha256)
        {
            if (Data.BaseRom.PrepVersion > RomPrep.Version)
                return $"this project's base was prepared by a newer editor (prep v{Data.BaseRom.PrepVersion}) — update pipe-dream.";
            CopyRomIn(romPath, BaseRomPath, overwrite: true);
            // Prep with the PROJECT'S version — released stamp lists are byte-frozen, so
            // a v1 pin reproduces exactly even after the editor moves to v2.
            if (RomPrep.PrepInPlace(BaseRomPath, Data.BaseRom.PrepVersion) is { } err) { File.Delete(BaseRomPath); return err; }
            if (RomHash.HeaderlessSha256File(BaseRomPath) != Data.BaseRom.Sha256)
            {
                File.Delete(BaseRomPath);
                return "prep of that vanilla ROM did not reproduce the pinned base — the project may need a newer editor.";
            }
            return null;
        }
        return "that ROM's hash does not match this project's pinned base.";
    }

    /// <summary>Whether "upgrade base" applies: a project already on an older prep, or one
    /// whose base is an UNPREPPED verified vanilla. The latter exists because projects created
    /// before prep landed pinned a raw vanilla image — with no LM structures at all, every
    /// feature that needs them (Map16 pages, acts-like, custom palettes, DM16 objects, in-game
    /// GFX) reports "save it in Lunar Magic once first" and there was no way out from the UI.
    /// A PrepVersion-0 base that is NOT vanilla is a foreign/LM ROM: prepping would replace it
    /// with vanilla and throw the hack away, so those are excluded.</summary>
    /// <remarks>The stamp check is the third case and the one that matters during development:
    /// a base at the CURRENT version whose bytes came from an earlier build of that version is
    /// stale in every way that counts, and nothing else notices (see
    /// <see cref="RomPrep.StampSignature"/>).</remarks>
    internal bool CanUpgradeBasePrep =>
        Data.BaseRom.PrepVersion >= 1
        && (Data.BaseRom.PrepVersion < RomPrep.Version
            || Data.BaseRom.PrepStamp != RomPrep.StampSignature)
        || Data.BaseRom.PrepVersion == 0 && File.Exists(BaseRomPath)
           && RomHash.HeaderlessSha256File(BaseRomPath) == RomHash.VanillaUsSha256;

    /// <summary>
    /// Bring the base up to the current prep on open. Called for every project the editor
    /// opens, so the answer to "why won't this feature work" is never an invisible stale
    /// base — a project pinned to a raw vanilla (PrepVersion 0) has no LM structures at all
    /// and refuses Map16 pages, acts-like, palettes, DM16 objects and in-game GFX.
    ///
    /// Returns null when nothing needed doing or it succeeded, else a reason the base was
    /// left alone. A failure is not fatal: the project keeps working on its old base, which
    /// is exactly what it did before.
    /// </summary>
    internal string? PrepareBaseOnOpen(string? vanillaRomPath)
        => CanUpgradeBasePrep ? UpgradeBasePrep(vanillaRomPath) : null;

    /// <summary>Upgrade a project's base to the current prep version: prep a fresh copy of the
    /// user's verified vanilla ROM to a temp file, swap it in as base.smc, and re-pin.
    /// Returns a problem or null.</summary>
    internal string? UpgradeBasePrep(string? vanillaRomPath)
    {
        if (!CanUpgradeBasePrep)
            return Data.BaseRom.PrepVersion == 0
                ? "this project's base is not a verified vanilla ROM — prep would discard it."
                : "base is already at the current prep version.";
        // A v0 base IS the vanilla image, so it can seed its own prep — no configured ROM
        // needed for the case that most needs fixing.
        string? source = vanillaRomPath is not null && File.Exists(vanillaRomPath) &&
                         RomHash.HeaderlessSha256File(vanillaRomPath) == RomHash.VanillaUsSha256
            ? vanillaRomPath
            : Data.BaseRom.PrepVersion == 0 ? BaseRomPath : null;
        if (source is null)
            return "no verified vanilla SMW ROM configured — set one first (first-run prompt / config).";
        string tmp = BaseRomPath + ".upgrade";
        CopyRomIn(source, tmp, overwrite: true);
        if (RomPrep.PrepInPlace(tmp) is { } err) { File.Delete(tmp); return err; }
        File.Move(tmp, BaseRomPath, overwrite: true);
        if (Data.BaseRom.PrepVersion < 32) MoveOwPaletteEditsIntoTable(Rom.Load(BaseRomPath));
        byte[] bytes = File.ReadAllBytes(BaseRomPath);
        Data.BaseRom.Sha256 = RomHash.HeaderlessSha256(bytes);
        Data.BaseRom.Size = bytes.Length;
        Data.BaseRom.PrepVersion = RomPrep.Version;
        Data.BaseRom.PrepStamp = RomPrep.StampSignature;
        Save();
        return null;
    }

    /// <summary>Prep v32 gives the overworld Lunar Magic's palette table, and from then on the
    /// vanilla tables are not read. An edit made before it is keyed by the vanilla word it
    /// changed, so it moves to every table word that word fed — a shared colour to all fourteen
    /// palettes — and the map looks after the upgrade as it did before. A key that is no vanilla
    /// word is kept as it was: the build reports one it cannot place.</summary>
    private void MoveOwPaletteEditsIntoTable(Rom rom)
    {
        var moved = new Dictionary<int, int>();
        foreach (var (at, bgr) in Data.Overworld.Palette)
        {
            var words = Palette.TableWordsFor(rom, at).ToList();
            if (words.Count == 0) moved[at] = bgr;
            foreach (int w in words) moved[w] = bgr;
        }
        Data.Overworld.Palette = moved;
    }

    /// <summary>Debug helper: drop every edit, keeping only the base-ROM pin. Sync is unhooked
    /// first — the whole point is NOT to flush the live editor state back into the file — so the
    /// caller must reopen the project to get a session that matches what is now on disk.</summary>
    internal void ClearEdits()
    {
        SyncBeforeSave = null;
        Data = new ProjectFile { BaseRom = Data.BaseRom };
        Save();
    }

    internal void MarkDirty()
    {
        dirty = true;
        dirtyAtMs = Environment.TickCount64;
    }

    /// <summary>Called once per frame: autosave when edits settled (debounced).</summary>
    internal void Tick()
    {
        if (dirty && Environment.TickCount64 - dirtyAtMs >= AutosaveDebounceMs) Save();
    }

    /// <summary>Atomic write (temp + replace): a crash mid-write must never destroy
    /// the only copy of the project.</summary>
    internal void Save()
    {
        SyncBeforeSave?.Invoke();
        dirty = false;
        string tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, Data.ToJson());
        File.Move(tmp, FilePath, overwrite: true);
    }
}
