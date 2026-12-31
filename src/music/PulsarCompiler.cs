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
        try
        {
            return Expand("r4", Output, (nuint)Output.Length) == 2
                && Effect("r4", 0, Output, (nuint)Output.Length) > 0;
        }
        catch (EntryPointNotFoundException) { return false; }
        catch (DllNotFoundException) { return false; }
    }

    internal static string? TryExpand(string source)
    {
        if (!Available || source.Contains('\0')) return null;
        var bytes = Output;
        int length = Expand(source, bytes, (nuint)bytes.Length);
        if (length > bytes.Length)
        {
            bytes = new byte[length];
            length = Expand(source, bytes, (nuint)bytes.Length);
        }
        return length < 0 ? null : Encoding.UTF8.GetString(bytes, 0, length);
    }

    internal static CompiledSong? TryCompile(MmlSong song, int address, int[] sizes)
    {
        if (!Available || song.Source is not { } source || source.Contains('\0')) return null;

        if (sizes.Length != song.SampleGroups.Count) throw new ArgumentException("Expected one size per sample group.", nameof(sizes));

        // Each group has a NUL-terminated name and a presence flag. When set,
        // the flag is followed by exactly sizes[i] NUL-terminated BRR filenames.
        var entries = new StringBuilder();
        for (int i = 0; i < sizes.Length; i++)
        {
            string group = song.SampleGroups[i];
            if (group.Contains('\0')) return null;
            entries.Append(group.ToLowerInvariant()).Append('\0');
            if (song.GroupFiles.TryGetValue(group, out var files) && files.Length == sizes[i])
            {
                entries.Append('\x01');
                foreach (var file in files)
                {
                    if (file.Contains('\0')) return null;
                    entries.Append(file).Append('\0');
                }
            }
            else entries.Append('\0');
        }
        var names = Encoding.UTF8.GetBytes(entries.ToString());
        int length = Song(source, address, names, sizes, sizes.Length, Output, (nuint)Output.Length,
            out int instruments, out int echoDisabled);
        if (length < 0) return null;
        return new CompiledSong(Output[..length], address, [], instruments, MmlCompiler.UsedSamples(song, sizes.Sum()))
            { CompiledByPulsar = true, EchoDisabled = echoDisabled != 0 };
    }

    internal static byte[]? TryEffect(string source, bool noEnd)
    {
        if (!Available || source.Contains('\0')) return null;
        int length = Effect(source, noEnd ? 1 : 0, Output, (nuint)Output.Length);
        return length < 0 ? null : Output[..length];
    }

    [DllImport(Library, EntryPoint = "pd_expand", CallingConvention = CallingConvention.Cdecl)]
    private static extern int Expand([MarshalAs(UnmanagedType.LPUTF8Str)] string text, [Out] byte[] output, nuint capacity);

    [DllImport(Library, EntryPoint = "pd_song_v1", CallingConvention = CallingConvention.Cdecl)]
    private static extern int Song([MarshalAs(UnmanagedType.LPUTF8Str)] string text, int address,
        byte[] names, int[] sizes, int count, [Out] byte[] output, nuint capacity, out int instruments, out int echoDisabled);

    [DllImport(Library, EntryPoint = "pd_effect", CallingConvention = CallingConvention.Cdecl)]
    private static extern int Effect([MarshalAs(UnmanagedType.LPUTF8Str)] string text, int noEnd,
        [Out] byte[] output, nuint capacity);
}
