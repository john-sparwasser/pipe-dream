using System.IO.Compression;

namespace PipeDream;

/// <summary>An offline UberASM package. Each project gets ordinary editable files and a list entry.</summary>
internal sealed record BundledUber(string Id, string Title, string Description, string Entry, string Settings)
{
    internal static readonly BundledUber[] All =
    [
        new("retry-system", "Retry System v2.2.0",
            "Retry a level after death or exit to the overworld. KevinM’s defaults include a retry prompt, infinite lives and SRAM saves.",
            "gamemode/retry_gm.asm", "retry_config/settings_global.asm")
    ];

    internal IReadOnlyDictionary<string, byte[]> Files { get; } = ReadFiles(Id);

    private static Dictionary<string, byte[]> ReadFiles(string id)
    {
        using var stream = typeof(BundledUber).Assembly.GetManifestResourceStream($"uberpacks/{id}.zip")!;
        using var zip = new ZipArchive(stream);
        var files = new Dictionary<string, byte[]>();
        foreach (var entry in zip.Entries)
        {
            using var input = entry.Open();
            var bytes = new byte[entry.Length];
            input.ReadExactly(bytes);
            files.Add(entry.FullName, bytes);
        }
        return files;
    }
}
