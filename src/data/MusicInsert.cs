using System.Text;
using PipeDream.Music;

namespace PipeDream;

/// <summary>
/// Inserts a project's music at build (reference/AMK_PORT.md, phase 5), AddmusicK's job done our way: our engine, the sound
/// effects and the global songs go to the SPC at power-on; each local song is laid out with its samples and uploaded when the
/// game asks for it in $1DFB. data/musicdriver/snes.asm is the main CPU's side; the block lists it reads are made here. SMW's own
/// samples and sound effects come from the base ROM unless the project has its own.
/// </summary>
public static class MusicInsert
{
    public sealed record Result(bool Ok, string[] Errors, string[] Warnings, Asar.WrittenBlock[] Written, int Songs,
        IReadOnlyDictionary<string, int> Labels);

    /// <summary>Where the in-memory files sit. Nothing is written there; see PatchInsert.</summary>
    private static readonly string VirtualDir = Path.Combine(Path.GetTempPath(), "pipedream-music");

    /// <summary>A block's bytes at most: well under a LoROM bank, with room for its RATS tag.</summary>
    private const int MaxBlock = 0x7000;

    public static Result Insert(Rom rom, ProjectFile data)
    {
        var m = data.Music;
        var warnings = new List<string>();
        Result Fail(params string[] e) => new(false, e, [.. warnings], [], 0, new Dictionary<string, int>());
        var slots = m.SongList.Where(s => s.Number is > 0 and < 0xFF).OrderBy(s => s.Number).ToList();
        var (levelAsm, highSong, levelError) = LevelMusic.Source(rom, data, warnings);
        if (levelError is not null) return Fail(levelError);
        if (slots.Count == 0)                                     // SMW's own music, though a level may choose among it
        {
            if (levelAsm.Length == 0) return new(true, [], [.. warnings], [], 0, new Dictionary<string, int>());
            string path = Path.Combine(VirtualDir, "level.asm");
            var l = Asar.Patch(rom, path, new Dictionary<string, byte[]> { [path] = Encoding.UTF8.GetBytes(levelAsm) });
            return l.Ok ? new(true, [], [.. warnings], l.Blocks, 0, l.Labels) : Fail([.. l.Errors.Select(e => "the levels' songs: " + e)]);
        }

        if (ForeignSoundCode(rom) is { } at)
            return Fail([$"the ROM's sound code at ${at:X6} is not SMW's (AddmusicK or another music patch already in it?): build from a ROM without one"]);
        var (image, resident, Group, Sample, songs, globals, errs) = Prepare(rom, m, slots, warnings);
        if (errs.Length > 0) return Fail(errs);

        // Power-on: the base, and SMW's samples (with an empty song) so effects and global songs sound before a local song comes.
        var silence = ParseSong("#amk 2\n#0 r1", m);
        var boot = MusicLayout.Local(resident, silence, Group, Sample);
        if (!boot.Ok) (resident, boot) = (image, MusicLayout.Local(image, silence, Group, Sample));
        if (!boot.Ok) return Fail([.. boot.Problems.Select(p => "the power-on samples: " + p)]);
        var bootRam = boot.Ram;
        bootRam[MusicLayout.SongInfo] = 0; bootRam[MusicLayout.SongInfo + 1] = 0;          // no local song yet
        var bootBlocks = Blocks(bootRam, MusicLayout.EngineBase, boot.SamplesEnd).Append(Block(bootRam, MusicLayout.SongInfo, 0x10)).ToList();

        var (lists, errors) = LocalSongs(image, resident, slots.Where(s => !s.Global && songs.ContainsKey(s.Number)), songs, Group, Sample, warnings);
        if (errors.Count > 0) return Fail([.. errors]);

        // The patch, with every block an in-memory file of its own in its own free space. Songs share a block they both have.
        var mem = new Dictionary<string, byte[]>();
        var labels = new Dictionary<byte[], string>(ReferenceEqualityComparer.Instance);
        void Put(string name, byte[] bytes) => mem[Path.Combine(VirtualDir, name)] = bytes;
        var asm = new StringBuilder($"!HighSong = ${highSong:X2}\n").Append(MusicEngine.Source("snes.asm"));
        void List(string label, List<byte[]> blocks, string prefix)
        {
            var fresh = Enumerable.Range(0, blocks.Count).Where(i => labels.TryAdd(blocks[i], $"{prefix}_{i}")).ToList();
            asm.Append($"\nfreedata\n{label}:\n    db {blocks.Count + 1}\n");
            foreach (var block in blocks) asm.Append($"    dl {labels[block]}\n");
            asm.Append($"    dl {prefix}_jump\n");
            foreach (int i in fresh)
            {
                Put($"{prefix}_{i}.bin", blocks[i]);
                asm.Append($"freedata\n{prefix}_{i}:\n    incbin \"{prefix}_{i}.bin\"\n");
            }
            asm.Append($"freedata\n{prefix}_jump:\n    dw $0000, ${MusicLayout.EngineBase:X4}\n");      // length 0: start the engine
        }
        List("BootList", bootBlocks, "Boot");
        foreach (var (n, blocks) in lists) List($"Song{n:X2}", blocks, $"S{n:X2}");
        asm.Append("\nfreedata\nSongLists:\n");
        for (int n = 0; n < 256; n++) asm.Append(lists.ContainsKey(n) ? $"    dl Song{n:X2}\n" : "    dl $000000\n");
        asm.Append("Global:\n");
        for (int n = 0; n < 256; n++) asm.Append($"    db {(globals.Any(g => g.Number == n) ? 1 : 0)}\n");
        Renumber(rom, asm, warnings);
        asm.Append(levelAsm);
        Put("music.asm", Encoding.UTF8.GetBytes(asm.ToString()));

        var r = Asar.Patch(rom, Path.Combine(VirtualDir, "music.asm"), mem);
        if (!r.Ok) return Fail([.. r.Errors.Select(e => "music: " + e)]);
        return new(true, [], [.. warnings], r.Blocks, songs.Count, r.Labels);
    }

    /// <summary>The blocks each local song uploads. The effects' samples stay in ARAM between songs (<paramref name="resident"/>) as
    /// long as every song leaves them room. One that does not is laid out over them (<paramref name="image"/>), and then the songs
    /// that count on them bring them back: AddmusicK's way, a slower song change, but only in a project with such a song.</summary>
    private static (Dictionary<int, List<byte[]>> Lists, List<string> Errors) LocalSongs(BaseImage image, BaseImage resident,
        IEnumerable<MusicState.SongSlot> slots, Dictionary<int, MmlSong> songs, Func<string, IReadOnlyList<byte[]>?> group, Func<string, byte[]?> sample, List<string> warnings)
    {
        var lists = new Dictionary<int, List<byte[]>>();
        var errors = new List<string>();
        var counting = new List<int>();
        foreach (var slot in slots)
        {
            var (on, local) = LayOut(image, resident, songs[slot.Number], group, sample);
            if (ReferenceEquals(on, resident)) counting.Add(slot.Number);
            if (!local.Ok) { errors.AddRange(local.Problems.Select(p => $"song {slot.Number:X2} ({slot.Path}): {p}")); continue; }
            if (local.Shortened > 0)
                warnings.Add($"song {slot.Number:X2} ({slot.Path}) {ShortenedNote(local)}");
            lists[slot.Number] = [.. Blocks(local.Ram, on.Directories, on.DirectoriesEnd), .. Blocks(local.Ram, on.LocalBase, local.SamplesEnd), Block(local.Ram, MusicLayout.SongInfo, 5)];
        }
        if (counting.Count < lists.Count)
        {
            var back = Blocks(resident.Ram, image.LocalBase, resident.LocalBase).ToList();
            foreach (int n in counting) lists[n].InsertRange(0, back);
        }
        return (lists, errors);
    }

    /// <summary>A local song in ARAM, and what it is laid out on: the effects' samples left where they are if it fits so, else over them.</summary>
    private static (BaseImage On, AramImage Local) LayOut(BaseImage image, BaseImage resident, MmlSong song,
        Func<string, IReadOnlyList<byte[]>?> group, Func<string, byte[]?> sample)
    {
        var local = MusicLayout.Local(resident, song, group, sample);
        return local.Ok && local.Shortened == 0 ? (resident, local) : (image, MusicLayout.Local(image, song, group, sample));
    }

    private static string ShortenedNote(AramImage local)
        => $"leaves little room: {local.Shortened} bytes are cut from the ends of sound effect samples while it plays";

    /// <summary>What every local song is laid out on: the engine, the effects and the global songs (Image), and that with the effects'
    /// samples kept in ARAM too (Resident); and the project's songs in the list, parsed.</summary>
    private static (BaseImage Image, BaseImage Resident, Func<string, IReadOnlyList<byte[]>?> Group, Func<string, byte[]?> Sample,
        Dictionary<int, MmlSong> Songs, List<(int Number, MmlSong Song)> Globals, string[] Errors)
        Prepare(Rom rom, MusicState m, List<MusicState.SongSlot> slots, List<string> warnings)
    {
        var (engine, _, asmErrors) = MusicEngine.Assemble();
        if (asmErrors.Length > 0) return (null!, null!, null!, null!, [], [], ["the music engine: " + string.Join("; ", asmErrors)]);
        var stock = SmwSound.StockSamples(rom);
        var songs = new Dictionary<int, MmlSong>();
        foreach (var slot in slots)
        {
            if (!m.Songs.TryGetValue(slot.Path, out var text)) { warnings.Add($"song {slot.Number:X2} names {slot.Path}, which is not in the project"); continue; }
            songs[slot.Number] = ParseSong(text, m);
        }
        var globals = slots.Where(s => s.Global && songs.ContainsKey(s.Number)).Select(s => (s.Number, songs[s.Number])).ToList();
        var (group, sample) = (Groups(m, stock), Samples(m, stock));
        var effects = Effects(rom, m, warnings);
        var image = MusicLayout.Base(engine, effects, globals, group, sample: sample);
        var resident = MusicLayout.Base(engine, effects, globals, group,
            EffectSamples(songs.Where(s => globals.All(g => g.Number != s.Key)).Select(s => s.Value), effects, group, sample), sample);
        return (image, resident.Ok ? resident : image, group, sample, songs, globals, [.. image.Problems.Select(p => p.ToString())]);
    }

    /// <summary>How much of the ARAM a local song may use <paramref name="mml"/> takes, laid out as the build lays it out: from where
    /// local songs start to the echo buffer. The song stands in for any of the project's (a global one is counted as if local).</summary>
    public static (int Used, int Room, string? Error) Aram(Rom rom, ProjectFile data, string mml)
    {
        var m = data.Music;
        var slots = m.SongList.Where(s => s.Number is > 0 and < 0xFF).ToList();
        var (image, resident, group, sample, _, _, errs) = Prepare(rom, m, slots, []);
        if (errs.Length > 0) return (0, 0, errs[0]);
        var (_, local) = LayOut(image, resident, ParseSong(mml, m), group, sample);
        if (!local.Ok) return (0, 0, local.Problems[0].Message);
        return (local.SamplesEnd - image.LocalBase, local.SamplesEnd + local.Free - image.LocalBase, null);
    }

    /// <summary>The first place data/musicdriver/snes.asm hooks that does not hold SMW's own code, or null. On an SA-1 build the
    /// pack has moved the NMI's `LDA $1DFB` to $7DFB, its home there.</summary>
    private static int? ForeignSoundCode(Rom rom)
    {
        byte songHigh = rom.Map is Sa1Map ? (byte)0x7D : (byte)0x1D;
        (int At, byte[] Smw)[] hooks =
        [
            (0x0080E8, [0xA9, 0x00, 0x8D]), (0x0080FD, [0xA9, 0x00, 0x8D]), (0x00810E, [0xA9, 0xB1, 0x8D]),
            (0x008148, [0xA9, 0xD6, 0x8D]), (0x008159, [0xA9, 0x00, 0x8D]), (0x008179, [0xAD, 0xFB, songHigh]),
        ];
        foreach (var (at, smw) in hooks)
            if (!rom.Data.AsSpan(rom.FileOffset(at), smw.Length).SequenceEqual(smw)) return at;
        return null;
    }

    // ---- SMW's song numbers as AddmusicK's ----

    /// <summary>SMW numbers its songs per music bank (the level's, which also holds the songs every level shares; the map's; the
    /// ending's); AddmusicK numbers them once, in its default list, and a project's songs keep those numbers. The pairs were found
    /// by playing each of SMW's songs in its own engine against AddmusicK's originals compiled by ours. SMW's $2E-$34 (the Bowser
    /// fight's pauses) start no song in SMW and are no song here either, so the music fades.</summary>
    public static readonly IReadOnlyDictionary<int, int> LevelSongs = new Dictionary<int, int>
    {
        [0x01] = 0x0A, [0x02] = 0x0B, [0x03] = 0x0C, [0x04] = 0x0D, [0x05] = 0x0E, [0x06] = 0x0F, [0x07] = 0x10, [0x08] = 0x11,
        [0x09] = 0x01, [0x0A] = 0x02, [0x0B] = 0x03, [0x0C] = 0x04, [0x0D] = 0x05, [0x0E] = 0x06, [0x0F] = 0x07, [0x10] = 0x07,
        [0x11] = 0x08, [0x12] = 0x12, [0x13] = 0x13, [0x14] = 0x09, [0x15] = 0x14, [0x16] = 0x0D, [0x17] = 0x24, [0x18] = 0x23,
        [0x19] = 0x1F, [0x1A] = 0x20, [0x1B] = 0x21, [0x1C] = 0x25, [0x1D] = 0x22,
    };
    private static readonly IReadOnlyDictionary<int, int> MapSongs = new Dictionary<int, int>
    {
        [0x01] = 0x15, [0x02] = 0x17, [0x03] = 0x18, [0x04] = 0x19, [0x05] = 0x1A, [0x06] = 0x1B, [0x07] = 0x1C, [0x08] = 0x16, [0x09] = 0x1D,
    };
    private static readonly IReadOnlyDictionary<int, int> EndingSongs = new Dictionary<int, int> { [0x09] = 0x26, [0x0A] = 0x27, [0x0B] = 0x28 };

    /// <summary>Every place SMW's code or tables name a song for $1DFB (reference/smw-disasm), with the number SMW has there.</summary>
    private static readonly (int At, int Vanilla, IReadOnlyDictionary<int, int> Bank)[] SongSites =
    [
        (0x0094B3, 0x15, LevelSongs), (0x009737, 0x16, LevelSongs), (0x00C526, 0x14, LevelSongs), (0x00C9BD, 0x11, LevelSongs),
        (0x00D0DE, 0x0A, LevelSongs), (0x00E304, 0x0E, LevelSongs), (0x00EEC3, 0x0C, LevelSongs), (0x00F60B, 0x09, LevelSongs),
        (0x018784, 0x0B, LevelSongs), (0x01AB08, 0x0E, LevelSongs), (0x01C0F0, 0x0C, LevelSongs), (0x01C586, 0x0D, LevelSongs),
        (0x01D04F, 0x0B, LevelSongs), (0x01E216, 0x10, LevelSongs), (0x01FB2E, 0x0B, LevelSongs), (0x028968, 0x0E, LevelSongs),
        (0x03809D, 0x0B, LevelSongs), (0x0398E7, 0x0B, LevelSongs), (0x03A702, 0x17, LevelSongs), (0x03A7A8, 0x1D, LevelSongs),
        (0x03A7C2, 0x18, LevelSongs), (0x03ABF4, 0x1B, LevelSongs), (0x03AC53, 0x1C, LevelSongs), (0x03CE9A, 0x0B, LevelSongs),
        (0x03A849, 0x19, LevelSongs), (0x03A84A, 0x1A, LevelSongs),                                   // BowserSoundMusic's songs
        (0x0584DB, 0x02, LevelSongs), (0x0584DC, 0x06, LevelSongs), (0x0584DD, 0x01, LevelSongs), (0x0584DE, 0x08, LevelSongs),
        (0x0584DF, 0x07, LevelSongs), (0x0584E0, 0x03, LevelSongs), (0x0584E1, 0x05, LevelSongs), (0x0584E2, 0x12, LevelSongs),
        (0x0096C7, 0x01, MapSongs), (0x0483D2, 0x08, MapSongs),                                       // the title; Bowser's valley
        .. new[] { 0x02, 0x03, 0x04, 0x06, 0x07, 0x09, 0x05 }.SelectMany((v, i) => new[] { (0x048D8A + i, v, MapSongs), (0x04DBC8 + i, v, MapSongs) }),
        (0x0C9447, 0x09, EndingSongs), (0x0CA40C, 0x0A, EndingSongs), (0x0CA5C2, 0x0B, EndingSongs),
    ];

    /// <summary>SMW's song numbers rewritten as AddmusicK's, where the ROM still has SMW's own (a patch that changed one keeps it).</summary>
    private static void Renumber(Rom rom, StringBuilder asm, List<string> warnings)
    {
        asm.Append('\n');
        foreach (var (at, vanilla, bank) in SongSites)
        {
            int now = rom.ReadByte(at);
            if (now == vanilla) asm.Append($"org ${at:X6}\n    db ${bank[vanilla]:X2}\n");
            else if (now != bank[vanilla]) warnings.Add($"${at:X6} asks for song {now:X2}, not SMW's {vanilla:X2}: left as it is");
        }
    }

    internal static MmlSong ParseSong(string text, MusicState? music)
    {
        var song = MmlParser.Parse(text);
        foreach (var name in song.SampleGroups)
            if (FindGroup(music, name) is { } files) song.GroupFiles[name] = files;
        return song;
    }

    // ---- samples by name: the project's, or SMW's own from the ROM under the names AddmusicK's library has them ----

    /// <summary>Whether a song can name this sample without the project having it.</summary>
    internal static bool IsStockSample(string path) => IsEmptySample(path) || SmwSound.StockIndex(AmkImport.Normal(path)) >= 0;

    /// <summary>AddmusicK's EMPTY.brr: no sample, only a place in the table.</summary>
    private static bool IsEmptySample(string path) => AmkImport.Normal(path).Split('/')[^1].Equals("EMPTY.brr", StringComparison.OrdinalIgnoreCase);

    private static Func<string, byte[]?> Samples(MusicState music, List<byte[]> stock) => name =>
    {
        name = AmkImport.Normal(name);                            // "../optimized/x" beside a song's #path folder is optimized/x
        if (music.Samples.GetValueOrDefault(name) is { } bytes && (bytes.Length > 0 || !IsEmptySample(name))) return bytes;
        if (IsEmptySample(name)) return [0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0];                 // one silent end block
        return SmwSound.StockIndex(name) is >= 0 and var i ? stock[i] : null;
    };

    /// <summary>The files of a sample group: the project's when it has them all, else AddmusicK's own three.</summary>
    internal static string[]? FindGroup(MusicState? music, string name)
    {
        if (OwnGroup(music, name) is { } own) return own;
        return name.ToLowerInvariant() switch
        {
            "default" or "optimized" => [.. SmwSound.StockNames.Select(n => $"{name.ToLowerInvariant()}/{n}")],
            "amm" => [.. Enumerable.Repeat("EMPTY.brr", MmlCompiler.StockGroupSize(name))],
            _ => null,
        };
    }

    /// <summary>The files of a group the project itself has, all of them; null for one of AddmusicK's.</summary>
    internal static string[]? OwnGroup(MusicState? music, string name)
    {
        var group = music?.Groups.FirstOrDefault(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return group is not null && group.Samples.All(e => music!.Samples.ContainsKey(AmkImport.Normal(e.Path)) || IsStockSample(e.Path))
            ? [.. group.Samples.Select(e => e.Path)] : null;
    }

    /// <summary>A group's samples. AddmusicK's own groups are SMW's from the ROM, whatever a song brought along under such a name: every
    /// other song plays them.</summary>
    private static Func<string, IReadOnlyList<byte[]>?> Groups(MusicState m, List<byte[]> stock) => name =>
    {
        var sample = Samples(OwnGroup(m, name) is null ? new MusicState() : m, stock);
        return FindGroup(m, name)?.Select(file => sample(file)!).ToList();
    };

    /// <summary>SMW's own sample of this name, or null.</summary>
    internal static byte[]? StockSample(Rom rom, string name) => Samples(new MusicState(), SmwSound.StockSamples(rom))(name);

    /// <summary>A song as an .spc, laid out with the project's samples, effects and global songs as the build lays a local song out: the
    /// engine at its start and port 2 asking for the song, so a player boots it as the game would. ID666 tags from its #SPC block and
    /// #length. Beside an .spc, Errors is what the build would warn of.</summary>
    public static (SpcFile? Spc, string[] Errors) Spc(Rom rom, ProjectFile data, string name, string mml)
    {
        var m = data.Music;
        var (_, labels, asmErrors) = MusicEngine.Assemble();
        if (asmErrors.Length > 0) return (null, asmErrors);
        // The song itself may be a global one: it stands in for a local one here, so not both.
        var slots = m.SongList.Where(s => s.Number is > 0 and < 0xFF && !(s.Global && s.Path == name)).OrderBy(s => s.Number).ToList();
        var (shared, resident, group, sample, _, globals, errs) = Prepare(rom, m, slots, []);
        if (errs.Length > 0) return (null, errs);
        var song = ParseSong(mml, m);
        var (_, image) = LayOut(shared, resident, song, group, sample);
        if (!image.Ok) return (null, [.. image.Problems.Select(p => p.ToString())]);
        var f = new SpcFile { Pc = labels["Start"], Sp = 0xEF, Dumper = "Pipe Dream" };
        image.Ram.CopyTo(f.Ram, 0);
        f.Ram[0xF6] = (byte)Enumerable.Range(1, 0xFE).First(n => globals.All(g => g.Number != n));      // port 2: the local song, any number no global one has
        f.Title = song.Spc.GetValueOrDefault("title") ?? Path.GetFileNameWithoutExtension(name);
        f.Game = song.Spc.GetValueOrDefault("game") ?? "";
        f.Artist = song.Spc.GetValueOrDefault("author") ?? "";
        f.Comment = song.Spc.GetValueOrDefault("comment") ?? "";
        if (song.Length?.Split(':') is [var min, var sec] && int.TryParse(min, out int mi) && int.TryParse(sec, out int se)) f.Seconds = mi * 60 + se;
        return (f, image.Shortened > 0 ? [ShortenedNote(image)] : []);
    }

    /// <summary>The samples worth keeping in ARAM between songs: the ones the effects play, as most of the local songs have them. The
    /// effects play from the song's own table, so songs with another #optimized, say, have others.</summary>
    private static IEnumerable<byte[]> EffectSamples(IEnumerable<MmlSong> locals, SoundEffects effects,
        Func<string, IReadOnlyList<byte[]>?> group, Func<string, byte[]?> sample)
        => locals.Select(song => MusicLayout.Samples(song, group, sample, []).Select(s => s.Data).Where((_, i) => effects.Samples.Contains(i)).ToList())
                 .GroupBy(set => string.Concat(set.Select(BaseImage.Key)))
                 .OrderByDescending(g => g.Count()).FirstOrDefault()?.First() ?? [];

    /// <summary>ARAM [from, to) as upload blocks: a length, the address, the bytes, none longer than <see cref="MaxBlock"/>.</summary>
    private static IEnumerable<byte[]> Blocks(byte[] ram, int from, int to)
    {
        for (int at = from; at < to; at += MaxBlock) yield return Block(ram, at, Math.Min(MaxBlock, to - at));
    }

    private static byte[] Block(byte[] ram, int at, int length)
    {
        var b = new byte[4 + length];
        b[0] = (byte)length; b[1] = (byte)(length >> 8); b[2] = (byte)at; b[3] = (byte)(at >> 8);
        Array.Copy(ram, at, b, 4, length);
        return b;
    }

    /// <summary>SMW's sound effects from the ROM, with the project's own ($1DF9 and $1DFC lists and their sources) in the slots it
    /// fills. Their instruments are SMW's either way.</summary>
    private static SoundEffects Effects(Rom rom, MusicState m, List<string> warnings)
    {
        var instruments = SoundEffects.SmwInstruments(rom);
        var smw = SmwSound.Effects(rom, instruments);
        if (m.Sfx1DF9.Count == 0 && m.Sfx1DFC.Count == 0) return smw;
        IReadOnlyList<byte[]?> Port(List<MusicState.SfxSlot> slots, string folder, IReadOnlyList<byte[]?> theirs)
        {
            var list = new byte[]?[Math.Max(theirs.Count, slots.Count == 0 ? 0 : slots.Max(s => s.Slot) + 1)];
            for (int i = 0; i < theirs.Count; i++) list[i] = theirs[i];
            var byFile = new Dictionary<string, byte[]>();
            foreach (var s in slots.Where(s => s.Flag != "*"))
            {
                if (!m.SfxSources.TryGetValue($"{folder}/{s.File}", out var text)) { warnings.Add($"sound effect {folder} {s.Slot:X2}: {s.File} is not in the project"); continue; }
                var (bytes, problems) = SfxCompiler.Compile(text, s.Flag == "?");
                warnings.AddRange(problems.Select(p => $"sound effect {folder} {s.Slot:X2}: {p}"));
                list[s.Slot] = byFile[s.File] = bytes;
            }
            foreach (var s in slots.Where(s => s.Flag == "*")) list[s.Slot] = byFile.GetValueOrDefault(s.File);
            return list;
        }
        return new SoundEffects(instruments, Port(m.Sfx1DF9, "1DF9", smw.Port1DF9), Port(m.Sfx1DFC, "1DFC", smw.Port1DFC));
    }
}
