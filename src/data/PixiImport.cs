using System.Text.RegularExpressions;

namespace PipeDream;

/// <summary>
/// Reading custom sprites in from disk (reference/PIXI_PORT.md, phase 1): one .json or .cfg with
/// its ASM, or a whole PIXI folder — list.txt's SPRITE: section and the ASM-only ones (CLUSTER:,
/// SMOKE:…) into slots, each listed sprite into the library, and the files every sprite assembles
/// with (routines/, asm/ExtraDefines/, each folder's _header.asm). What it reads is the user's own copy;
/// nothing of PIXI's ships with us.
/// </summary>
internal static class PixiImport
{
    /// <summary>What a folder import found: the sprites by name, the slots that run them, the
    /// shared files, and what could not be read.</summary>
    public sealed record Folder(Dictionary<string, ProjectFile.SpriteEntry> Sprites, Dictionary<string, string> Slots,
                                Dictionary<string, string> Files, List<string> Problems);

    /// <summary>Kinds that are ASM alone, numbered in a list of their own ("cluster 01"): no config,
    /// so not in Lunar Magic's lists or the Sprites catalog. Each is its list.txt section's name in
    /// lower case (MINOREXTENDED:).</summary>
    public static readonly string[] AsmOnlyKinds = ["cluster", "extended", "minorextended", "bounce", "smoke", "spinningcoin", "score"];

    /// <summary>An overworld sprite: ASM alone, in slots "overworld 01"-"overworld 7E", inserted by BOWSIE's system
    /// (<see cref="OwSpriteInsert"/>), not PIXI's driver.</summary>
    public const string Overworld = "overworld";

    /// <summary>Whether a kind has a config (sprites, shooters, generators) rather than ASM alone.</summary>
    public static bool HasConfig(string kind) => !AsmOnlyKinds.Contains(kind) && kind != Overworld;

    /// <summary>Whether a slot is one PIXI's driver runs: any but an overworld sprite's.</summary>
    public static bool IsPixiSlot(string slot) => SlotKind(slot) != Overworld;

    /// <summary>How many list numbers an ASM-only kind has. A custom one's number in the game is its
    /// list number plus SMW's own count; cluster and smoke numbers keep bit 7 for a flag, so theirs
    /// stop short of it, and the rest stop at the driver's 0x80-entry tables.</summary>
    public static int ListLength(string kind) => kind switch { "cluster" => 0x80 - 0x09, "smoke" => 0x80 - 0x06, _ => 0x80 };

    /// <summary>An ASM-only kind as PIXI's defines spell it (!MinorExtendedOffset), which also names
    /// the driver's table for it (MinorExtendedTable).</summary>
    public static string PixiName(string kind) => kind switch
    {
        "minorextended" => "MinorExtended", "spinningcoin" => "SpinningCoin", _ => char.ToUpperInvariant(kind[0]) + kind[1..],
    };

    /// <summary>The kind of sprite a slot holds, or null for a slot that is not one: global 00-BF
    /// sprites, C0-CF shooters, D0-DF generators (PIXI runs nothing custom from E0); "overworld 01"-"overworld 7E"; per-level
    /// "LLL:NN" only B0-BF of levels 000-1FF; "cluster NN", "smoke NN"… within the kind's
    /// <see cref="ListLength"/>.</summary>
    public static string? SlotKind(string slot)
    {
        if (slot.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var ow, var owNum] && ow.Equals(Overworld, StringComparison.OrdinalIgnoreCase))
            return int.TryParse(owNum, System.Globalization.NumberStyles.HexNumber, null, out int o) && o is >= 1 and <= 0x7E ? Overworld : null;
        if (slot.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var k, var num] && AsmOnlyKinds.Contains(k.ToLowerInvariant()))
            return int.TryParse(num, System.Globalization.NumberStyles.HexNumber, null, out int i) && i >= 0 && i < ListLength(k.ToLowerInvariant()) ? k.ToLowerInvariant() : null;
        int colon = slot.IndexOf(':');
        if (!int.TryParse(slot[(colon + 1)..], System.Globalization.NumberStyles.HexNumber, null, out int n)) return null;
        if (colon >= 0)
            return int.TryParse(slot[..colon], System.Globalization.NumberStyles.HexNumber, null, out int level)
                   && level is >= 0 and < 0x200 && n is >= 0xB0 and <= 0xBF ? "sprite" : null;
        return n switch { < 0 => null, < 0xC0 => "sprite", < 0xD0 => "shooter", < 0xE0 => "generator", _ => null };
    }

    /// <summary>A slot as the project keys it: "1A", "105:B0", "cluster 01". Null when it is not a slot.</summary>
    public static string? NormalSlot(string slot)
    {
        slot = slot.Trim();
        if (SlotKind(slot) is not { } kind) return null;
        if (!HasConfig(kind)) return $"{kind} {Convert.ToInt32(slot.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1], 16):X2}";
        int colon = slot.IndexOf(':');
        int n = Convert.ToInt32(slot[(colon + 1)..], 16);
        return colon < 0 ? $"{n:X2}" : $"{Convert.ToInt32(slot[..colon], 16):X3}:{n:X2}";
    }

    /// <summary>The folder PIXI reads a kind's sprites (and its _header.asm) from.</summary>
    public static string FolderOf(string kind) => kind switch
    {
        "shooter" => "shooters", "generator" => "generators", "cluster" => "cluster", "extended" => "extended",
        _ when AsmOnlyKinds.Contains(kind) => "misc_sprites/" + kind,
        _ => "sprites",
    };

    /// <summary>
    /// Read one sprite: its config (a .cfg converts to JSON), the ASM the config names, beside it,
    /// and every file that ASM includes. <paramref name="missing"/> lists includes not found; an
    /// unreadable config or a missing ASM throws <see cref="FormatException"/>. None of it may be from
    /// outside the PIXI folder, <paramref name="pixi"/>: by default the one the sprite is in.
    /// </summary>
    public static ProjectFile.SpriteEntry ReadSprite(string configPath, string kind, out List<string> missing, string? pixi = null)
    {
        if (kind == Overworld && Path.GetExtension(configPath).Equals(".json", StringComparison.OrdinalIgnoreCase))
        {
            configPath = Path.ChangeExtension(configPath, ".asm");      // its look picked: the sprite is the .asm beside it
            if (File.Exists(configPath) && !PatchInsert.Inside(Path.GetDirectoryName(Path.GetFullPath(configPath))!, configPath))
                throw new FormatException($"its {Path.GetFileName(configPath)} is a link to another folder");
        }
        pixi ??= PixiFolderOf(configPath, kind);
        if (!HasConfig(kind)) return ReadAsm(configPath, kind, out missing, pixi);
        string name = Path.GetFileNameWithoutExtension(configPath);
        string text = File.ReadAllText(configPath);
        var config = Path.GetExtension(configPath).Equals(".cfg", StringComparison.OrdinalIgnoreCase)
            ? PixiConfig.FromCfg(text, name)
            : PixiConfig.Parse(text);
        missing = [];
        var entry = new ProjectFile.SpriteEntry { Kind = kind, Config = config.ToJson() };
        if (config.Type == 0) return entry;                  // a tweak has no code
        string asm = Path.Combine(Path.GetDirectoryName(configPath)!, config.AsmFile);
        if (!PatchInsert.Inside(pixi, asm)) throw new FormatException($"its ASM file {config.AsmFile} is not beside it");
        entry.Source = File.ReadAllText(asm);
        entry.Files = PatchInsert.Includes(asm, out missing, pixi);
        return entry;
    }

    /// <summary>The PIXI folder a sprite picked on its own is in: the one holding the nearest sprites/, shooters/,
    /// misc_sprites/smoke/… above it, if it has PIXI's list.txt or routines/ too (Downloads/sprites/ is no reason
    /// to read all of Downloads). Else the sprite's own folder. An overworld sprite has none.</summary>
    private static string PixiFolderOf(string path, string kind)
    {
        string own = Path.GetDirectoryName(Path.GetFullPath(path))!;
        if (kind == Overworld) return own;
        if (KindFolder.Match(own) is not { Success: true } m) return own;
        string pixi = Path.GetFullPath(m.Groups[1].Value + "/");
        return AmkImport.FindFile(pixi, "list.txt") is not null || Directory.Exists(Path.Combine(pixi, "routines")) ? pixi : own;
    }

    private static readonly string Slash = OperatingSystem.IsWindows() ? @"[\\/]" : "/";
    private static readonly Regex KindFolder = new(
        $@"^(.*){Slash}(?:{string.Join('|', ((string[])["sprite", "shooter", "generator", .. AsmOnlyKinds]).Select(k => FolderOf(k).Replace("/", Slash)))})(?:{Slash}|\z)",
        RegexOptions.IgnoreCase);

    /// <summary>An ASM-only sprite (cluster, smoke…): its .asm and what that includes, no config.</summary>
    private static ProjectFile.SpriteEntry ReadAsm(string asm, string kind, out List<string> missing, string pixi)
    {
        missing = [];
        if (!Path.GetExtension(asm).Equals(".asm", StringComparison.OrdinalIgnoreCase))
            throw new FormatException($"a {kind} sprite is an .asm, not {Path.GetFileName(asm)}");
        var entry = new ProjectFile.SpriteEntry { Kind = kind, Source = File.ReadAllText(asm) };
        entry.Files = PatchInsert.Includes(asm, out missing, pixi);
        // An overworld sprite's look: BOWSIE's tooltip JSON, beside its .asm under the same name.
        if (kind == Overworld && Path.ChangeExtension(asm, ".json") is var look && File.Exists(look))
        {
            if (!PatchInsert.Inside(pixi, look)) throw new FormatException($"its {Path.GetFileName(look)} is a link to another folder");
            entry.Config = File.ReadAllText(look);
            try { PipeDream.Overworld.ParseSpriteLook(entry.Config); }
            catch (FormatException e) { throw new FormatException($"its {Path.GetFileName(look)} does not read: {e.Message}"); }
        }
        return entry;
    }

    /// <summary>Use a PIXI folder's existing assignments when present. Otherwise import the
    /// resources by type and leave slot selection to the user.</summary>
    public static Folder ReadFolder(string dir)
    {
        if (AmkImport.FindFile(dir, "list.txt") is not { } list) return ReadUnassigned(dir);
        if (!PatchInsert.Inside(dir, list))
        {
            var unlisted = ReadUnassigned(dir);
            unlisted.Problems.Insert(0, "list.txt: it is outside the PIXI folder");
            return unlisted;
        }
        var result = new Folder([], [], [], []);
        // The same file in two slots is one sprite; keyed by where it lives, named by its file.
        var byPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string section = "SPRITE:";
        int skipped = 0, lineNo = 0;
        foreach (string raw in File.ReadAllLines(list))
        {
            lineNo++;
            string line = (raw.IndexOf(';') is int sc and >= 0 ? raw[..sc] : raw).Trim();
            if (line.Length == 0) continue;
            if (line.EndsWith(':')) { section = line; continue; }
            string? asmKind = AsmOnlyKinds.FirstOrDefault(k => section.Equals(k + ":", StringComparison.OrdinalIgnoreCase));
            if (section != "SPRITE:" && asmKind is null) { skipped++; continue; }
            var m = (asmKind is null ? ListedConfig : ListedAsm).Match(line);
            string number = m.Groups[1].Value, file = m.Groups[2].Value;
            if (!m.Success || NormalSlot(asmKind is null ? number : $"{asmKind} {number}") is not { } slot)
            { result.Problems.Add($"Sprite assignments, line {lineNo}: \"{line}\" is not a slot and {(asmKind is null ? "a .json or .cfg" : "an .asm")} file"); continue; }
            string kind = SlotKind(slot)!;
            string path = Path.Combine(dir, FolderOf(kind), file);
            if (!byPath.TryGetValue(path, out var name))
            {
                name = ReadEntry(result, dir, path, file, kind);
                if (name is null) continue;
                byPath[path] = name;
            }
            result.Slots[slot] = name;
        }
        if (skipped > 0) result.Problems.Add($"{skipped} line(s) skipped under sections that are not PIXI's");
        ReadShared(dir, result);
        return result;
    }

    /// <summary>A list.txt line: the slot, and the file, whose name may have spaces. A trailing
    /// "display"/"nodisplay" (PIXI 1.43) is about LM's lists: dropped.</summary>
    private static readonly Regex ListedConfig = new(@"^(\S+)\s+(.+\.(?:json|cfg))(?:\s+(?:no)?display)?$", RegexOptions.IgnoreCase),
                                  ListedAsm = new(@"^(\S+)\s+(.+\.asm)(?:\s+(?:no)?display)?$", RegexOptions.IgnoreCase);

    private static Folder ReadUnassigned(string dir)
    {
        var result = new Folder([], [], [], []);
        foreach (string kind in new[] { "sprite", "shooter", "generator" }.Concat(AsmOnlyKinds))
            foreach (var (file, path) in Tree(dir, FolderOf(kind), result.Problems))
            {
                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (HasConfig(kind) ? ext is not (".json" or ".cfg")
                    : ext != ".asm" || Path.GetFileName(file).StartsWith('_')) continue;
                ReadEntry(result, dir, path, file, kind);
            }
        if (result.Sprites.Count > 0) ReadShared(dir, result);
        return result;
    }

    /// <summary>The files in a folder of the PIXI folder and in its subfolders. One that may not be read, or that links
    /// out of the PIXI folder, is a problem, and the rest are read; one that links to a folder it is in is that folder again.</summary>
    private static List<(string File, string Path)> Tree(string dir, string folder, List<string> problems)
    {
        var found = new List<(string File, string Path)>();
        string root = Path.Combine(dir, folder), top = PatchInsert.Real(dir)!;
        int folders = 0;
        void Walk(string at, string key, string[] above)
        {
            if (PatchInsert.Real(at) is not { } real || !PatchInsert.Under(top, real)) { problems.Add($"{folder}/{key}: it is outside the PIXI folder"); return; }
            if (above.Contains(real)) return;
            if (++folders > 10_000) throw new IOException($"{folder} has folders without end");
            try
            {
                foreach (string f in Directory.GetFiles(at)) found.Add((key + Path.GetFileName(f), f));
                foreach (string d in Directory.GetDirectories(at)) Walk(d, $"{key}{Path.GetFileName(d)}/", [.. above, real]);
            }
            catch (UnauthorizedAccessException e) { problems.Add($"{folder}/{key}: {e.Message}"); }
        }
        if (Directory.Exists(root)) Walk(root, "", []);
        return [.. found.OrderBy(f => f.Path, StringComparer.Ordinal)];
    }

    private static string? ReadEntry(Folder result, string dir, string path, string file, string kind)
    {
        ProjectFile.SpriteEntry entry;
        List<string> missing;
        try
        {
            if (!PatchInsert.Under(dir, path) || File.Exists(path) && !PatchInsert.Inside(dir, path)) throw new FormatException("it is outside the PIXI folder");
            entry = ReadSprite(path, kind, out missing, dir);
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException or ArgumentException)     // a path with a NUL
        { result.Problems.Add($"{FolderOf(kind)}/{file}: {e.Message}"); return null; }
        string name = UniqueName(result.Sprites, Path.ChangeExtension(file, null).Replace('\\', '/'), kind);
        result.Sprites[name] = entry;
        if (missing.Count > 0) result.Problems.Add($"{name}: not found beside it: {string.Join(", ", missing)}");
        return name;
    }

    /// <summary>A file's name, unless a sprite of another kind already has it (a shooter and a
    /// sprite can share a file name in their two folders).</summary>
    private static string UniqueName(Dictionary<string, ProjectFile.SpriteEntry> sprites, string name, string kind)
        => sprites.ContainsKey(name) ? $"{name} ({kind})" : name;

    /// <summary>routines/ (subfolders and all), asm/ExtraDefines/, and each kind's folder's _header.asm.</summary>
    private static void ReadShared(string dir, Folder result)
    {
        void Add(string path, string key)
        {
            if (!File.Exists(path)) return;
            if (!PatchInsert.Inside(dir, path)) { result.Problems.Add($"{key}: it is outside the PIXI folder"); return; }
            try { result.Files[key] = File.ReadAllText(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { result.Problems.Add($"{key}: {e.Message}"); }
        }
        foreach (var (from, to) in new[] { ("routines", "routines/"), ("asm/ExtraDefines", "ExtraDefines/") })
            foreach (var (file, path) in Tree(dir, from, result.Problems))
                if (file.EndsWith(".asm", StringComparison.OrdinalIgnoreCase)) Add(path, to + file);
        foreach (string kind in (string[])["sprite", "shooter", "generator", .. AsmOnlyKinds])
            Add(Path.Combine(dir, FolderOf(kind), "_header.asm"), FolderOf(kind) + "/_header.asm");
    }
}
