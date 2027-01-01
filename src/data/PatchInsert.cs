using System.Text;
using System.Text.RegularExpressions;

namespace PipeDream;

/// <summary>
/// Applies a project's Asar patches (reference/PATCHES.md). Every build starts from a fresh copy
/// of the base ROM, so a patch is applied, never re-applied: disabling or deleting one takes it
/// out at the next build with nothing to clean. Each patch is its own Asar run, so an error
/// names the patch it came from, and each sees only its own included files, laid out beside it
/// in memory as they were beside it on disk.
/// </summary>
public static class PatchInsert
{
    public sealed record Result(bool Ok, string[] Errors, string[] Warnings, Asar.WrittenBlock[] Written);

    /// <summary>Bytes someone already wrote: Pipe Dream's ROM hooks, the block driver, an earlier
    /// patch. <paramref name="Pc"/> is the headerless PC offset, so two SNES mirrors of
    /// one byte compare equal.</summary>
    public readonly record struct Owned(string Owner, int Pc, int Length);

    /// <summary>Where a patch's in-memory folder sits. Nothing is written there: Asar finds memory
    /// files before the disk, and this only gives their paths a folder.</summary>
    private static readonly string VirtualDir = Path.Combine(Path.GetTempPath(), "pipedream-patches");

    /// <summary>Assemble <paramref name="patch"/> onto <paramref name="rom"/>. On an error the ROM
    /// is unchanged. Messages name files relative to the patch, as they were on disk.</summary>
    public static Result Apply(Rom rom, ProjectFile.PatchEntry patch)
    {
        string dir = Path.Combine(VirtualDir, Path.GetFileNameWithoutExtension(patch.Name));
        string root = Path.Combine(dir, patch.Name);
        var mem = patch.Files.ToDictionary(kv => Path.Combine(dir, kv.Key), kv => kv.Value);
        mem[root] = Encoding.UTF8.GetBytes(patch.Source);
        if (rom.Map is Sa1Map)
        {
            // Asar assumes LoROM until a patch names its mapper, and does not read the header. On an
            // SA-1 build that is wrong past 2MB, so the patch is included from a file that says
            // sa1rom first: a mapper of its own still wins, and its lines stay its own.
            string wrapper = Path.Combine(dir, "__sa1rom.asm");
            mem[wrapper] = Encoding.UTF8.GetBytes($"sa1rom\nincsrc \"{patch.Name}\"\n");
            root = wrapper;
        }
        var r = Asar.Patch(rom, root, mem);
        return new Result(r.Ok, Local(r.Errors, dir), Local(r.Warnings, dir), r.Blocks);
    }

    /// <summary>The messages with the in-memory folder taken off their paths. Asar writes them
    /// lowercased and with forward slashes on Windows, so the folder is found that way.</summary>
    private static string[] Local(string[] messages, string dir)
    {
        string folder = Path.GetFullPath(dir).Replace('\\', '/') + "/";
        return [.. messages.Select(m => m.Replace('\\', '/').IndexOf(folder, StringComparison.OrdinalIgnoreCase) is var i and >= 0
                                         ? m.Remove(i, folder.Length) : m)];
    }

    /// <summary>What a patch says it is: its first line, when that is a comment. A comment that is
    /// only the patch's own name (the template's) says nothing the name column doesn't.</summary>
    public static string? Description(string name, string asm)
        => asm.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) is { } first
           && first.StartsWith(';') && first.TrimStart(';').Trim() is { Length: > 0 } d
           && !d.Equals(Path.GetFileNameWithoutExtension(name), StringComparison.OrdinalIgnoreCase)
           && !d.Equals(name, StringComparison.OrdinalIgnoreCase) ? d : null;

    /// <summary>
    /// The files a patch on disk pulls in — incsrc'd text and incbin'd data — by path relative to
    /// the patch, following includes of includes. The build assembles from memory, so whatever the
    /// patch found beside it on disk has to be carried. An include that leaves the patch's folder,
    /// or names a file that is not there (a path built from a define, say), is not carried; those
    /// come back in <paramref name="missing"/>, and the build will say so if Asar needs them.
    /// A sprite may also include from the PIXI folder it is in, <paramref name="top"/>: those keep
    /// their "../". It comes from anywhere, so nothing outside that folder is read for it, not
    /// through a symbolic link either.
    /// </summary>
    public static Dictionary<string, byte[]> Includes(string patchPath, out List<string> missing, string? top = null)
    {
        string full = Path.GetFullPath(patchPath), root = Path.GetDirectoryName(full)!, self = Path.GetFileName(full);
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var scanned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        missing = [];
        var work = new Queue<(string Rel, string Text)>([(self, File.ReadAllText(full))]);
        while (work.TryDequeue(out var file))
            foreach (var (source, named) in Included(file.Text))
            {
                string rel = Collapse($"{Path.GetDirectoryName(file.Rel)}/{named}"), path = Path.GetFullPath(Path.Combine(root, rel));
                bool rooted = Path.IsPathRooted(named);
                if (!rooted && rel.Equals(self, StringComparison.OrdinalIgnoreCase)) continue;
                if (rooted || !files.ContainsKey(rel) && (!Under(top ?? root, path) || !File.Exists(path) || top is not null && !Inside(top, path)))
                {
                    if (!missing.Contains(named)) missing.Add(named);
                    continue;
                }
                // Folders that link to themselves give one file names without end.
                if (files.Count >= 2_000) throw new IOException($"{self} includes more than {files.Count} files");
                if (!files.ContainsKey(rel)) files[rel] = File.ReadAllBytes(path);
                if (source && scanned.Add(rel)) work.Enqueue((rel, Encoding.UTF8.GetString(files[rel])));
            }
        return files;
    }

    /// <summary>The files a source names with incsrc (<c>Source</c>) or incbin, in order, with forward
    /// slashes, wherever Asar takes the command: after labels, and after other commands on the line.</summary>
    internal static IEnumerable<(bool Source, string Path)> Included(string asm)
    {
        // A line for each command: " : " splits one, a comment goes, and text in quotes does neither.
        string commands = Parts.Replace(asm, m => m.Value[0] switch { ';' => "", '"' or '\'' => m.Value, _ => "\n" });
        return Include.Matches(commands).Select(m => (m.Groups[1].Value.Equals("incsrc", StringComparison.OrdinalIgnoreCase),
                                                      (m.Groups[2].Success ? m.Groups[2] : m.Groups[3]).Value.Trim().Replace('\\', '/')));
    }

    private static readonly Regex Parts = new(@"""[^""\r\n]*""|'[^\r\n]'|;[^\r\n]*|[ \t]:(?=[ \t])");

    /// <summary>incsrc / incbin and the file they name, quoted or bare, with any labels before it
    /// (<c>gfx:</c>, <c>.sub</c>, <c>#main</c>, <c>+</c>) or the mark some editors
    /// start a file with. A bare name stops at a colon, which is incbin's range (<c>incbin data.bin:0-100</c>).</summary>
    private static readonly Regex Include = new(@"^[ \t\uFEFF]*(?:(?:[^\s""]+:|[.?#][^\s""]*|\??[+-]+)[ \t]+)*(incsrc|incbin)[ \t]+(?:""([^""\r\n\0]+)""|([^\s;:""\0]+))",
                                                RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    /// <summary>A relative path without "." and with ".." only at its start, by its text alone, as Asar takes
    /// it: a "../mine/x.asm" from the folder mine stays one, since the build's folder has another name.</summary>
    private static string Collapse(string path)
    {
        var parts = new List<string>();
        foreach (string p in path.Replace('\\', '/').Split('/'))
            if (p == ".." && parts.Count > 0 && parts[^1] != "..") parts.RemoveAt(parts.Count - 1);
            else if (p is not ("" or ".")) parts.Add(p);
        return string.Join('/', parts);
    }

    /// <summary>Whether <paramref name="path"/> is a file in <paramref name="folder"/>, wherever links lead.</summary>
    internal static bool Inside(string folder, string path)
        => !path.Contains('\0') && Under(folder, path) && Real(folder) is { } top && Real(path) is { } file && File.Exists(file) && Under(top, file);

    /// <summary>Whether a path is in <paramref name="folder"/> by its text alone: asked first, so that one on
    /// another computer (<c>\\server\share</c>) is not looked for there.</summary>
    internal static bool Under(string folder, string path)
        => Path.GetRelativePath(folder, path) is var rel && !Path.IsPathRooted(rel) && rel.Split('/', '\\')[0] != "..";

    /// <summary>A path with every symbolic link in it followed, a part at a time as the system does: .NET
    /// follows one only in the last part. Null for links that go round in a circle.</summary>
    internal static string? Real(string path)
    {
        path = Path.GetFullPath(path);
        char[] slashes = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];      // a "\" is part of a name but on Windows
        int links = 0;
        string real = Path.GetPathRoot(path)!;
        var rest = new Stack<string>(path[real.Length..].Split(slashes).Reverse());
        while (rest.TryPop(out var part))
        {
            if (part is "" or ".") continue;
            if (part == "..") { real = Path.GetDirectoryName(real) ?? real; continue; }
            string next = Path.Combine(real, part);
            if (new FileInfo(next).LinkTarget is not { } target) { real = next; continue; }
            if (++links > 64) return null;
            if (Path.IsPathRooted(target))
            {
                string root = Path.GetPathRoot(target)!;
                target = target[root.Length..];
                real = Path.IsPathFullyQualified(root) ? root : Path.GetPathRoot(real)!;      // "\x" is on the link's own drive
            }
            foreach (string p in target.Split(slashes).Reverse()) rest.Push(p);
        }
        return real;
    }

    /// <summary>
    /// Where <paramref name="written"/> lands on bytes in <paramref name="owned"/>: one line per
    /// written block and owner, at the first byte they share. Overlaps are reported, not refused —
    /// some patches mean to replace a hook — so an accidental one has to be findable from here.
    /// </summary>
    public static List<string> Overlaps(IReadOnlyList<Owned> owned, Asar.WrittenBlock[] written, RomMap map)
    {
        var lines = new List<string>();
        foreach (var w in written)
        {
            int start = map.SnesToPc(w.Snes), end = start + w.Length;
            // Asar reports its own checksum update after each assembly. RatsWriter
            // replaces these four bytes on save. Keep warnings for adjacent hooks.
            if (start == 0x7FDC && w.Length == 4) continue;
            foreach (var g in owned.Where(o => o.Pc < end && start < o.Pc + o.Length).GroupBy(o => o.Owner))
                lines.Add($"writes ${map.PcToSnes(g.Min(o => Math.Max(o.Pc, start))):X6}, which {g.Key} also writes");
        }
        const int Shown = 5;
        return lines.Count <= Shown ? lines : [.. lines.Take(Shown), $"and {lines.Count - Shown} more overlap(s)"];
    }
}
