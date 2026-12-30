using System.Runtime.InteropServices;
using System.Text;

namespace PipeDream.Music;

/// <summary>The in-process Pulsar compiler built by tools/pulsar. A source-only build
/// can still run the managed compiler. The published app checks the native path in CI.</summary>
internal static class PulsarCompiler
{
    private const string Library = "pipe_pulsar";
    [ThreadStatic] private static byte[]? buffer;
    private static byte[] Output => buffer ??= new byte[65536];

    internal static bool Available { get; } = Probe();

    private static bool Probe()
    {
        try { return Effect("r4", 0, Output, (nuint)Output.Length) > 0; }
        catch (DllNotFoundException) { return false; }
    }

    internal static CompiledSong? TryCompile(MmlSong song, int address, int[] sizes)
    {
        if (!Available || song.Source is not { } source || source.Contains('\0')) return null;

        if (sizes.Length != song.SampleGroups.Count) throw new ArgumentException("Expected one size per sample group.", nameof(sizes));

        // Pulsar indexes groups by lower-case name. The bridge reads NUL-delimited UTF-8.
        var names = Encoding.UTF8.GetBytes(string.Join('\0', song.SampleGroups).ToLowerInvariant() + '\0');
        int length = Song(source, address, names, sizes, sizes.Length, Output, (nuint)Output.Length, out int instruments);
        if (length < 0) return null;
        return new CompiledSong(Output[..length], address, [], instruments, MmlCompiler.UsedSamples(song, sizes.Sum()))
            { CompiledByPulsar = true };
    }

    internal static byte[]? TryEffect(string source, bool noEnd)
    {
        if (!Available || source.Contains('\0')) return null;
        int length = Effect(source, noEnd ? 1 : 0, Output, (nuint)Output.Length);
        return length < 0 ? null : Output[..length];
    }

    [DllImport(Library, EntryPoint = "pd_song", CallingConvention = CallingConvention.Cdecl)]
    private static extern int Song([MarshalAs(UnmanagedType.LPUTF8Str)] string text, int address,
        byte[] names, int[] sizes, int count, [Out] byte[] output, nuint capacity, out int instruments);

    [DllImport(Library, EntryPoint = "pd_effect", CallingConvention = CallingConvention.Cdecl)]
    private static extern int Effect([MarshalAs(UnmanagedType.LPUTF8Str)] string text, int noEnd,
        [Out] byte[] output, nuint capacity);
}
