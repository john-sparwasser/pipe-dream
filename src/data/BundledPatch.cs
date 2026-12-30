namespace PipeDream;

/// <summary>Standalone Asar patches shipped with the editor. The first two comment lines
/// supply the title and description. Projects keep their own editable copy of the source.</summary>
internal sealed record BundledPatch(string Name, string Title, string Description, string Source)
{
    public static IReadOnlyList<BundledPatch> All { get; } = Load();

    private static List<BundledPatch> Load()
    {
        const string prefix = "patches/";
        var assembly = typeof(BundledPatch).Assembly;
        var patches = new List<BundledPatch>();
        foreach (string path in assembly.GetManifestResourceNames().Where(n => n.StartsWith(prefix, StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(path)!);
            string source = reader.ReadToEnd();
            using var header = new StringReader(source);
            string title = header.ReadLine()!.TrimStart(';', ' ');
            string description = header.ReadLine()!.TrimStart(';', ' ');
            patches.Add(new(path[prefix.Length..], title, description, source));
        }
        return patches.OrderBy(p => p.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
