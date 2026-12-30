using System.Text;

namespace PipeDream.Services;

// EditorSession — UberASM: the project's resources, library and assignments (ProjectFile.Uber, reference/UBERASM_PORT.md). Each
// operation returns a status line; edits mark the project dirty and are not undoable. Inserting is RomBuilder's.
public sealed partial class EditorSession
{
    /// <summary>One file as the UberASM window lists it, where it runs, and for an .asm its SA-1
    /// badge and why (EditorSession.Sa1).</summary>
    public sealed record UberFileInfo(string Path, int Bytes, string RunsIn, string? Sa1 = null, string? Sa1Tip = null);

    internal sealed record UberPatchInfo(string Name, IReadOnlyList<UberFileInfo> Files, BundledUber? Package);

    internal IReadOnlyList<UberPatchInfo> UberPatches
    {
        get
        {
            if (Project is null) return [];
            var names = Project.Data.Uber.PatchNames;
            // Older projects have no labels. Recognize a complete included package before falling back to file names.
            var packages = BundledUber.All.Where(Installed).ToArray();
            var rows = new List<UberPatchInfo>();
            var loose = new List<UberFileInfo>();
            var files = UberFiles;
            foreach (var pack in packages)
                rows.Add(new(pack.Title, files.Where(f => pack.Files.ContainsKey(f.Path)).ToList(), pack));
            foreach (var file in files)
                if (!packages.Any(p => p.Files.ContainsKey(file.Path))) loose.Add(file);
            foreach (var group in loose.GroupBy(f => names.GetValueOrDefault(f.Path, Path.GetFileNameWithoutExtension(f.Path)),
                         StringComparer.OrdinalIgnoreCase))
                rows.Add(new(group.Key, group.ToList(), null));
            return rows.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public IReadOnlyList<UberFileInfo> UberFiles
    {
        get
        {
            if (Project is null) return [];
            var u = Project.Data.Uber;
            return [.. u.Files.OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase).Select(f =>
            {
                var (sa1, tip) = f.Key.EndsWith(".asm", StringComparison.OrdinalIgnoreCase) ? Sa1Badge(Sa1Report.Uber(u, f.Key)) : (null, null);
                return new UberFileInfo(f.Key, f.Value.Length, RunsIn(u, f.Key), sa1, tip);
            })];
        }
    }

    internal bool HasUberFile(string path) => Project?.Data.Uber.Files.ContainsKey(path) == true;

    // The assignment picker needs labels and paths, without running the ASM analysis for each file.
    internal IReadOnlyDictionary<string, string> UberResourceNames
    {
        get
        {
            var names = new Dictionary<string, string>();
            if (Project is null) return names;
            var u = Project.Data.Uber;
            var packages = BundledUber.All.Where(Installed).ToArray();
            var resources = u.Files.Keys.Where(path => path.EndsWith(".asm", StringComparison.OrdinalIgnoreCase)
                && path.Split('/')[0] is "level" or "gamemode" or "overworld");
            foreach (var group in resources.GroupBy(path => packages.FirstOrDefault(p => p.Entry == path)?.Title
                         ?? u.PatchNames.GetValueOrDefault(path, Path.GetFileNameWithoutExtension(path)), StringComparer.OrdinalIgnoreCase))
                foreach (string path in group)
                    names[path] = group.Count() == 1 ? group.Key : $"{group.Key} · {path}";
            return names;
        }
    }

    private static string RunsIn(UberState u, string path)
    {
        var where = new List<string>();
        foreach (var (kind, entries) in new[] { ("level", u.Levels), ("game mode", u.GameModes), ("map", u.Overworlds) })
            foreach (var e in entries.Where(e => e.Calls.Any(c => c.File == path && !c.Skip)))
                where.Add(e.Number == UberEntry.All ? $"All {kind}s" : $"{kind} {e.Number:X}");
        return string.Join(", ", where);
    }

    /// <summary>The resources a level, game mode or map runs (kind "level", "gamemode", "overworld"); <see cref="UberEntry.All"/>
    /// for <c>*</c>. Empty when it has none.</summary>
    public IReadOnlyList<UberCall> UberCalls(string kind, int number)
        => Project is null ? [] : Section(Project.Data.Uber, kind)?.Find(e => e.Number == number)?.Calls ?? [];

    /// <summary>Set what a level, game mode or map runs, in order; an empty selection clears its assignments.</summary>
    public string SetUberCalls(string kind, int number, IEnumerable<UberCall> calls)
    {
        if (Project is null) return Report2("no project open");
        if (Section(Project.Data.Uber, kind) is not { } section) return Report2($"\"{kind}\" is not level, gamemode or overworld");
        var list = calls.ToList();
        if (list.Find(c => !Project.Data.Uber.Files.ContainsKey(c.File)) is { } missing) return Report2($"{missing.File} is not in the project");
        section.RemoveAll(e => e.Number == number);
        if (list.Count > 0) section.Add(new UberEntry { Number = number, Calls = list });
        section.Sort((a, b) => a.Number.CompareTo(b.Number));
        string where = number == UberEntry.All ? "all " + kind + "s" : $"{kind} {number:X}";
        return Report2(Dirty2(list.Count == 0 ? $"Cleared assignments for {where}" : $"Updated assignments for {where}"));
    }

    /// <summary>Add <paramref name="file"/> at the end of what each of <paramref name="numbers"/> runs ("105 106 *": hex numbers or
    /// <c>*</c>, space or comma separated); its kind is its folder's (level/, gamemode/, overworld/). One a number already runs
    /// (without extra bytes) is left as it is.</summary>
    public string RunUberFileIn(string file, string numbers)
    {
        if (Project is null) return Report2("no project open");
        string kind = file.Split('/')[0];
        if (Section(Project.Data.Uber, kind) is not { } section) return Report2($"{file} is not in level/, gamemode/ or overworld/, so nothing runs it by number");
        var targets = new List<int>();
        foreach (string t in numbers.Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            int max = kind switch { "level" => 0x1FF, "gamemode" => 0xFF, _ => 6 };
            if (t == "*") targets.Add(UberEntry.All);
            else if (int.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out int n) && n <= max) targets.Add(n);
            else return Report2($"\"{t}\" is not a {kind} number (hex) or *");
        }
        if (targets.Count == 0) return Report2($"which {kind}s? A number (hex), several, or *");
        foreach (int n in targets)
        {
            var calls = UberCalls(kind, n).ToList();
            if (!calls.Any(c => c.File == file && !c.Skip && c.Bytes.Length == 0)) calls.Add(new UberCall { File = file });
            SetUberCalls(kind, n, calls);
        }
        return Report2(Dirty2($"{file} runs in {kind} {string.Join(", ", targets.Select(n => n == UberEntry.All ? "*" : n.ToString("X")))}"));
    }

    /// <summary>The numbers the list has a line for, in order (<see cref="UberEntry.All"/> first).</summary>
    public IReadOnlyList<int> UberNumbers(string kind)
        => Project is null ? [] : Section(Project.Data.Uber, kind)?.Select(e => e.Number).Order().ToList() ?? [];

    /// <summary>What a level, game mode or map runs as a list line without its number: "a.asm : 12 34, star.asm".</summary>
    public string UberLine(string kind, int number) => UberImport.FormatCalls(kind, UberCalls(kind, number));

    /// <summary>Set what a level, game mode or map runs from a list line without its number, read as list.txt reads it.</summary>
    public string SetUberLine(string kind, int number, string line)
    {
        if (Project is null) return Report2("no project open");
        if (line.Trim().Length == 0) return SetUberCalls(kind, number, []);
        var parsed = new UberState();
        var problems = new List<string>();
        UberImport.ParseList($"{kind}:\n{(number == UberEntry.All ? "*" : number.ToString("X"))} {line}", parsed, problems);
        if (problems.Count > 0) return Report2(problems[0].Replace("UberASM assignments, line 2: ", ""));
        return SetUberCalls(kind, number, Section(parsed, kind)!.SelectMany(e => e.Calls));
    }

    private static List<UberEntry>? Section(UberState u, string kind)
        => kind switch { "level" => u.Levels, "gamemode" => u.GameModes, "overworld" => u.Overworlds, _ => null };

    public string? UberText(string path)
        => Project?.Data.Uber.Files.TryGetValue(path, out var b) == true ? Encoding.UTF8.GetString(b) : null;

    public void SetUberText(string path, string text)
    {
        var files = Project?.Data.Uber.Files;
        if (files is null || !files.TryGetValue(path, out var old) || Encoding.UTF8.GetString(old) == text) return;
        files[path] = Encoding.UTF8.GetBytes(text);
        Report(Dirty2($"saved {path}"));
    }

    /// <summary>A new resource or library file (a path under one of UberASM Tool's folders, "level/waves.asm") with a main: that
    /// returns, ready to edit.</summary>
    public string NewUberFile(string path, out string? made)
    {
        made = null;
        if (Project is null) return Report2("no project open");
        path = path.Trim().Replace('\\', '/');
        if (!path.EndsWith(".asm", StringComparison.OrdinalIgnoreCase)) path += ".asm";
        string folder = path.Split('/')[0];
        if (!AmkImport.SafePath(path) || !path.Contains('/') || folder is not ("level" or "gamemode" or "overworld" or "library" or "routines" or "other"))
            return Report2("a file is in level/, gamemode/, overworld/, library/, routines/ or other/ (\"level/waves.asm\")");
        if (Project.Data.Uber.Files.ContainsKey(path)) return Report2($"{path} is already in the project");
        string body = folder is "library" or "routines" ? "    RTL\n" : "init:\n    RTL\n\nmain:\n    RTL\n";
        Project.Data.Uber.Files[path] = Encoding.UTF8.GetBytes(body);
        Project.Data.Uber.PatchNames[path] = Path.GetFileNameWithoutExtension(path);
        made = path;
        return Report2(Dirty2($"added {path}"));
    }

    /// <summary>Add a file from disk under a folder of UberASM Tool's ("level", "library" …), replacing one of that name.</summary>
    public string ImportUberFile(string file, string folder, out string? made, string? patchName = null)
    {
        made = null;
        if (Project is null) return Report2("no project open");
        if (folder is not ("level" or "gamemode" or "overworld" or "library" or "routines" or "other")) return Report2($"\"{folder}\" is not one of UberASM's folders");
        byte[]? bytes = null;
        if (!Guard("read the file", () => bytes = File.ReadAllBytes(file), file)) return Status;
        made = $"{folder}/{Path.GetFileName(file)}";
        Project.Data.Uber.Files[made] = bytes!;
        Project.Data.Uber.PatchNames[made] = string.IsNullOrWhiteSpace(patchName)
            ? Path.GetFileNameWithoutExtension(file) : patchName.Trim();
        return Report2(Dirty2($"added {made}"));
    }

    /// <summary>Take a file out of the project, and out of every list entry that ran it.</summary>
    public string DeleteUberFile(string path)
    {
        if (Project is null) return Report2("no project open");
        if (!Project.Data.Uber.Files.ContainsKey(path)) return Report2($"{path} is not in the project");
        DeleteUberFiles([path]);
        return Report2(Dirty2($"deleted {path}"));
    }

    internal string RemoveUberPatch(string name)
    {
        var patch = UberPatches.FirstOrDefault(p => p.Package is null && p.Name == name);
        if (patch is null) return Report2($"{name} is not in the project");
        DeleteUberFiles(patch.Files.Select(f => f.Path).ToHashSet());
        return Report2(Dirty2($"Removed {name}"));
    }

    private void DeleteUberFiles(HashSet<string> paths)
    {
        var u = Project!.Data.Uber;
        foreach (string path in paths)
        {
            u.Files.Remove(path);
            u.PatchNames.Remove(path);
        }
        foreach (var section in new[] { u.Levels, u.GameModes, u.Overworlds })
        {
            foreach (var e in section) e.Calls.RemoveAll(c => paths.Contains(c.File));
            section.RemoveAll(e => e.Calls.Count == 0);
        }
    }

    /// <summary>Read an UberASM Tool folder into the project: its files (not the tool's own asm/), and the list, whose entries
    /// replace the project's for the same numbers. Files of the same path are replaced.</summary>
    public string ImportUberFolder(string dir, string? patchName = null)
    {
        if (Project is null) return Report2("no project open");
        UberImport.Folder? f;
        try { f = UberImport.ReadFolder(dir); }
        catch (FileNotFoundException) { return Report2("Choose an UberASM folder or use Import file for individual patches."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Report2($"could not read the UberASM folder: {e.Message}"); }
        var (src, dst) = (f.Uber, Project.Data.Uber);
        string name = string.IsNullOrWhiteSpace(patchName) ? new DirectoryInfo(dir).Name : patchName.Trim();
        foreach (var (k, v) in src.Files)
        {
            dst.Files[k] = v;
            dst.PatchNames[k] = name;
        }
        Merge(dst.Levels, src.Levels);
        Merge(dst.GameModes, src.GameModes);
        Merge(dst.Overworlds, src.Overworlds);
        if (f.HasSettings)
            (dst.Global, dst.StatusBar, dst.MacroLib, dst.FreeRam) = (src.Global, src.StatusBar, src.MacroLib, src.FreeRam);
        int entries = src.Levels.Count + src.GameModes.Count + src.Overworlds.Count;
        string status = $"imported {src.Files.Count} file(s) and {entries} assignment{(entries == 1 ? "" : "s")}";
        if (f.Problems.Count > 0) status += "; " + string.Join("; ", f.Problems.Take(5)) + (f.Problems.Count > 5 ? $"; and {f.Problems.Count - 5} more" : "");
        return Report2(Dirty2(status));

        static void Merge(List<UberEntry> into, List<UberEntry> from)
        {
            into.RemoveAll(e => from.Any(n => n.Number == e.Number));
            into.AddRange(from);
            into.Sort((a, b) => a.Number.CompareTo(b.Number));
        }
    }
}
