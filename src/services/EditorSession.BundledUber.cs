namespace PipeDream.Services;

// EditorSession — included UberASM packages. Individual files and assignments live in EditorSession.Uber.
public sealed partial class EditorSession
{
    internal IReadOnlyList<BundledPatchInfo> BundledUberPackages => BundledUber.All.Select(p =>
        new BundledPatchInfo(p.Id, p.Title, p.Description, Installed(p), p.Settings)).ToList();

    private bool Installed(BundledUber pack) =>
        Project is { Data.Uber: var uber } && pack.Files.Keys.All(path =>
            uber.Files.ContainsKey(path) && uber.PatchNames.GetValueOrDefault(path, pack.Title) == pack.Title);

    internal string AddBundledUber(string id, out string? settings)
    {
        settings = null;
        if (Project is null) return Report2("no project open");
        if (BundledUber.All.FirstOrDefault(p => p.Id == id) is not { } pack)
            return Report2($"unknown UberASM package {id}");

        var uber = Project.Data.Uber;
        // Check every path before copying any files. Keep edited copies and assignments intact.
        var existing = uber.Files.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (pack.Files.Keys.FirstOrDefault(existing.Contains) is { } conflict)
            return Report2($"Cannot add {pack.Title}. {conflict} is already in the project.");
        if (uber.GameModes.SelectMany(e => e.Calls).Any(c => c.File.Equals(pack.Entry, StringComparison.OrdinalIgnoreCase)))
            return Report2($"Cannot add {pack.Title}. {pack.Entry} already has an assignment.");

        foreach (var (path, bytes) in pack.Files)
        {
            uber.Files.Add(path, [.. bytes]);
            uber.PatchNames[path] = pack.Title;
        }
        var all = uber.GameModes.Find(e => e.Number == UberEntry.All);
        if (all is null)
        {
            all = new UberEntry { Number = UberEntry.All };
            uber.GameModes.Insert(0, all);
        }
        all.Calls.Add(new UberCall { File = pack.Entry });
        settings = pack.Settings;
        return Report2(Dirty2($"Added {pack.Title} to all game modes. Edit {settings} to customize it."));
    }

    internal BundledUber? PackageForEntry(string path) =>
        BundledUber.All.FirstOrDefault(p => p.Entry == path && Installed(p));

    internal string RemoveBundledUber(BundledUber pack)
    {
        if (!Installed(pack)) return Report2($"{pack.Title} is not in the project");
        DeleteUberFiles(pack.Files.Keys.ToHashSet());
        return Report2(Dirty2($"Removed {pack.Title}"));
    }
}
