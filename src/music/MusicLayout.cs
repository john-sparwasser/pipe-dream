namespace PipeDream.Music;

/// <summary>One song laid out in ARAM with our engine: what the SNES side uploads and the engine reads.</summary>
/// <param name="Ram">The whole 64 KB as it is to be: engine, song info, sample directory, song, samples.</param>
/// <param name="EchoDelay">The longest echo delay the song asks for ($F1 or $FA $04): its buffer is the top 2 KB x delay.</param>
/// <param name="Free">Bytes left between the last sample and the echo buffer.</param>
public sealed record AramImage(byte[] Ram, int SongBase, int InstrumentTable, int DirPage, int SamplesEnd, int EchoDelay, int Free,
    IReadOnlyList<MmlDiagnostic> Problems)
{
    public bool Ok => Problems.Count == 0;
}

/// <summary>What stays in ARAM whatever song plays: uploaded once at power-on.</summary>
/// <param name="Ram">Engine, effects, the global-song table and the global songs (the rest zero).</param>
/// <param name="LocalBase">Where a local song's sample directory goes: the page after all that.</param>
/// <param name="EchoDelay">The longest echo delay a global song asks for: its buffer must be free whatever local song is in.</param>
/// <param name="Resident">Samples that stay in ARAM (AddmusicK's "important" ones), by their bytes: where each starts. A song's
/// directory points at these instead of uploading them again.</param>
public sealed record BaseImage(byte[] Ram, int LocalBase, int EchoDelay, IReadOnlyList<MmlDiagnostic> Problems,
    IReadOnlyDictionary<string, int>? Resident = null)
{
    public bool Ok => Problems.Count == 0;
    internal bool GlobalsDisableEcho { get; init; }

    /// <summary>The key a sample's bytes are known by in <see cref="Resident"/>.</summary>
    public static string Key(byte[] brr) => Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(brr));
}

/// <summary>
/// Our ARAM map, chosen here rather than copied from AddmusicK (reference/AMK_ENGINE.md):
/// <code>
/// $0000-$00EF  direct page          $0100-$01FF  stack (the sound effects' state at its foot)
/// $0200-$03EF  per-channel state    $03F0        song info: song (word), instrument table (word), directory page
///                                   $03F5        effect info: instruments, $1DF9 table, $1DFC table (words), their sizes
///                                   $03FD        the global-song table (word)
/// $0400        the engine           then         the sound effects (SoundEffects.Place)
///              the global-song table: a count, then six bytes a song (number, song word, instrument table word, directory page)
///              the global songs     then         the resident samples (each song's directory points at them)
///              next page            LocalBase: the local song's sample directory, four bytes a sample
///              the local song       then         its samples, one after another
/// top          the echo buffer: 2 KB a unit of the longest delay a song in ARAM asks for ($FF00 for none)
/// </code>
/// The part up to LocalBase goes in at power-on (Base); a local song's part goes in when it is asked for (Local). A song's
/// samples are its groups' (in order) then its own. Global songs keep their directories across local uploads.
/// </summary>
public static class MusicLayout
{
    private const int GlobalEntrySize = 6;
    public const int EngineBase = 0x0400, SongInfo = 0x03F0, SfxInfo = 0x03F5, GlobalInfo = 0x03FD;

    /// <summary>One local song with nothing global: <see cref="Base"/> then <see cref="Local"/>.</summary>
    public static AramImage Build(byte[] engine, MmlSong song, Func<string, IReadOnlyList<byte[]>?> groupSamples, Func<string, byte[]?> sample,
        SoundEffects? sfx = null)
    {
        var b = Base(engine, sfx, [], groupSamples);
        return b.Ok ? Local(b, song, groupSamples, sample) : new AramImage([], 0, 0, 0, 0, 0, 0, b.Problems);
    }

    /// <param name="engine">The assembled engine, loaded at $0400.</param>
    /// <param name="sfx">The sound effects, placed after the engine (none if null).</param>
    /// <param name="globals">The global songs by number.</param>
    /// <param name="groupSamples">A sample group's samples by name ("default" etc.), or null if there is no such group.</param>
    /// <param name="resident">Samples to keep in ARAM for good (null: none).</param>
    /// <param name="sample">A sample file named by a global song.</param>
    public static BaseImage Base(byte[] engine, SoundEffects? sfx, IReadOnlyList<(int Number, MmlSong Song)> globals,
        Func<string, IReadOnlyList<byte[]>?> groupSamples, IEnumerable<byte[]>? resident = null, Func<string, byte[]?>? sample = null)
    {
        var ram = new byte[0x10000];
        int at = EngineBase + engine.Length;
        BaseImage Overflow() => new([], 0, 0, [new(1, 1, "The global songs and resident samples do not fit in ARAM.")]);
        if (at >= ram.Length || globals.Count > 255) return Overflow();
        Array.Copy(engine, 0, ram, EngineBase, engine.Length);
        if (sfx is not null)
        {
            var (block, info) = sfx.Place(at);
            if (at + block.Length >= ram.Length) return Overflow();
            Array.Copy(block, 0, ram, at, block.Length);
            Array.Copy(info, 0, ram, SfxInfo, info.Length);
            at += block.Length;
        }
        int table = at;
        ram[GlobalInfo] = (byte)table; ram[GlobalInfo + 1] = (byte)(table >> 8);
        ram[table] = (byte)globals.Count;
        at += 1 + GlobalEntrySize * globals.Count;
        if (at >= ram.Length) return Overflow();
        var placed = new Dictionary<string, int>();
        var pages = new Dictionary<string, byte>();
        int delay = 0;
        bool globalsDisableEcho = true;
        for (int i = 0; i < globals.Count; i++)
        {
            var (number, song) = globals[i];
            var compiled = MmlCompiler.Compile(song, at, g => groupSamples(g)?.Count ?? 0);
            if (!compiled.Ok) return new BaseImage([], 0, 0, compiled.Diagnostics.Select(d => d with { Message = $"global song {number:X2}: {d.Message}" }).ToList());
            if (at + compiled.Bytes.Length > 0x10000) return new BaseImage([], 0, 0, [new MmlDiagnostic(1, 1, "The global songs do not fit in ARAM.")]);
            Array.Copy(compiled.Bytes, 0, ram, at, compiled.Bytes.Length);
            int e = table + 1 + GlobalEntrySize * i;
            ram[e] = (byte)number;
            ram[e + 1] = (byte)at; ram[e + 2] = (byte)(at >> 8);
            ram[e + 3] = (byte)compiled.InstrumentTable; ram[e + 4] = (byte)(compiled.InstrumentTable >> 8);
            at += compiled.Bytes.Length;
            var echo = EchoSettings(song);
            delay = Math.Max(delay, echo.Delay);
            globalsDisableEcho &= (compiled.EchoDisabled ?? song.OptionOrder.Contains("amk109hotpatch")) && !echo.UsesEcho;

            var problems = new List<MmlDiagnostic>();
            var (samples, _) = Samples(song, groupSamples, sample ?? (_ => null), problems);
            if (problems.Count > 0) return new([], 0, 0, problems.Select(d => d with { Message = $"global song {number:X2}: {d.Message}" }).ToList());
            var directory = new byte[4 * samples.Count];
            for (int j = 0; j < samples.Count; j++)
            {
                var data = samples[j].Data;
                if (!PlaceResident(data, out int start)) return Overflow();
                WriteEntry(directory, j * 4, start, start + (data[0] | data[1] << 8));
            }
            string key = Convert.ToBase64String(directory);
            if (!pages.TryGetValue(key, out byte page))
            {
                at = (at + 255) & ~255;
                if (at + directory.Length >= ram.Length) return Overflow();
                pages[key] = page = (byte)(at >> 8);
                directory.CopyTo(ram, at);
                at += directory.Length;
            }
            ram[e + 5] = page;
        }
        foreach (var brr in resident ?? [])
            if (!PlaceResident(brr, out _)) return Overflow();
        int localBase = (at + 255) & ~255;
        if (localBase >= 0xFF00) return Overflow();
        return new BaseImage(ram, localBase, delay, [], resident is null && globals.Count == 0 ? null : placed)
            { GlobalsDisableEcho = globalsDisableEcho };

        bool PlaceResident(byte[] data, out int start)
        {
            string key = BaseImage.Key(data);
            if (placed.TryGetValue(key, out start)) return true;
            if (data.Length < 2 || data.Length - 2 > ram.Length - at) return false;
            placed[key] = start = at;
            Array.Copy(data, 2, ram, at, data.Length - 2);
            at += data.Length - 2;
            return true;
        }
    }

    private static void WriteEntry(byte[] ram, int offset, int start, int loop)
    {
        ram[offset] = (byte)start;
        ram[offset + 1] = (byte)(start >> 8);
        ram[offset + 2] = (byte)loop;
        ram[offset + 3] = (byte)(loop >> 8);
    }

    /// <param name="sample">A sample file by the name a song gives it, or null.</param>
    public static AramImage Local(BaseImage b, MmlSong song, Func<string, IReadOnlyList<byte[]>?> groupSamples, Func<string, byte[]?> sample)
    {
        var problems = new List<MmlDiagnostic>(song.Diagnostics);
        var empty = new AramImage([], 0, 0, 0, 0, 0, 0, problems);
        if (problems.Count > 0) return empty;

        var (brrs, groupCount) = Samples(song, groupSamples, sample, problems);
        if (problems.Count > 0) return empty;

        var ram = (byte[])b.Ram.Clone();
        int dir = b.LocalBase;
        int songBase = dir + 4 * brrs.Count;

        var compiled = MmlCompiler.Compile(song, songBase, g => groupSamples(g)?.Count ?? 0);
        if (!compiled.Ok) return empty with { Problems = compiled.Diagnostics };
        if (songBase + compiled.Bytes.Length > 0x10000) return empty with { Problems = [new MmlDiagnostic(1, 1, "The song does not fit in ARAM.")] };
        Array.Copy(compiled.Bytes, 0, ram, songBase, compiled.Bytes.Length);

        int at = songBase + compiled.Bytes.Length;
        for (int i = 0; i < brrs.Count; i++)
        {
            var data = brrs[i].Data;
            int len = data.Length - 2;
            if (b.Resident is not null && i < groupCount && compiled.UsedSamples?.Contains(i) == false
                && !b.Resident.ContainsKey(BaseImage.Key(data)))
            {
                // A group's sample that is neither important (resident) nor named: no data, its entry where the next one starts, as
                // AddmusicK leaves it. (Without a resident set nothing says what is important, so everything goes up.)
                WriteEntry(ram, dir + 4 * i, at, at);
                continue;
            }
            if (b.Resident?.TryGetValue(BaseImage.Key(data), out int start) != true)
            {
                start = at;                                        // the song's own copy, uploaded with it
                if (start + len <= 0x10000) Array.Copy(data, 2, ram, start, len);
                at += len;
            }
            int loop = start + (data[0] | data[1] << 8);
            WriteEntry(ram, dir + 4 * i, start, loop);
        }

        var echo = EchoSettings(song);
        int delay = Math.Max(echo.Delay, b.EchoDelay);
        // A zero delay still writes at $FF00 unless every song here disables echo.
        bool disabled = b.GlobalsDisableEcho && (compiled.EchoDisabled ?? song.OptionOrder.Contains("amk109hotpatch")) && !echo.UsesEcho;
        int echoStart = delay == 0 && !disabled ? 0xFF00 : 0x10000 - delay * 0x800;
        if (at > echoStart)
            return empty with { Problems = [new MmlDiagnostic(1, 1, $"Echo buffer exceeded total space in ARAM. (The song and its samples end at ${at:X4}; the echo buffer starts at ${echoStart:X4}.)")] };

        ram[SongInfo] = (byte)songBase; ram[SongInfo + 1] = (byte)(songBase >> 8);
        ram[SongInfo + 2] = (byte)compiled.InstrumentTable; ram[SongInfo + 3] = (byte)(compiled.InstrumentTable >> 8);
        ram[SongInfo + 4] = (byte)(dir >> 8);
        return new AramImage(ram, songBase, compiled.InstrumentTable, dir >> 8, at, delay, echoStart - at, []);
    }

    private static (List<(string Name, byte[] Data)> Samples, int GroupCount) Samples(MmlSong song,
        Func<string, IReadOnlyList<byte[]>?> groupSamples, Func<string, byte[]?> sample, List<MmlDiagnostic> problems)
    {
        // The samples, in the order the compiler numbers them.
        var groups = song.SampleGroups.Count > 0 || song.SamplesDeclared ? song.SampleGroups : ["default"];
        var brrs = new List<(string Name, byte[] Data)>();
        foreach (var g in groups)
        {
            if (groupSamples(g) is not { } list) { problems.Add(new MmlDiagnostic(1, 1, $"There is no sample group \"{g}\".")); continue; }
            brrs.AddRange(list.Select((b, i) => ($"{g} {i}", b)));
        }
        int groupCount = brrs.Count;
        foreach (var name in song.Samples)
        {
            var data = (song.Path is { Length: > 0 } p ? sample(p.TrimEnd('/') + "/" + name) : null) ?? sample(name);
            if (data is null) { problems.Add(new MmlDiagnostic(1, 1, $"The sample \"{name}\" is not in the project.")); continue; }
            brrs.Add((name, data));
        }
        foreach (var (name, data) in brrs)
            if (data.Length < 11 || (data.Length - 2) % 9 != 0) problems.Add(new MmlDiagnostic(1, 1, $"\"{name}\" is not a BRR sample (its length is not 2 + a multiple of 9)."));
        if (brrs.Count > 256) problems.Add(new(1, 1, "The song uses more than 256 samples."));
        return (brrs, groupCount);
    }

    public static int EchoDelay(MmlSong song) => EchoSettings(song).Delay;

    // $FA $04 $80 disables echo. A raw DSP write can enable it again, even with zero delay.
    internal static (int Delay, bool UsesEcho) EchoSettings(MmlSong song)
    {
        int max = 0;
        bool usesEcho = false;
        song.VisitCommands(c =>
        {
            if (c is not HexCmd { Bytes: var bytes }) return;
            switch (bytes)
            {
                case [0xFA, 4, 0x80]: return;
                case [0xF1, var d, ..]: max = Math.Max(max, d); break;
                case [0xFA, 4, var d]: max = Math.Max(max, d); break;
                case [0xF6, 0x7D, var d]: max = Math.Max(max, d & 15); break;
                case [0xEF or 0xF2 or 0xF5 or 0xF6, ..] or [0xF4, 3]: break;
                default: return;
            }
            usesEcho = true;
        });
        return (max, usesEcho);
    }
}
