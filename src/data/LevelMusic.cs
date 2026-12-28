using System.Text;
using PipeDream.Music;

namespace PipeDream;

/// <summary>
/// Which song a level plays when it is not one of its header's eight: Lunar Magic's music bypass, with a hook and a table of our own
/// (data/musicdriver/level.asm). A level's song (<see cref="ProjectFile.LevelState.Song"/>) is always AddmusicK's number, the
/// one the Music window shows, so it means the same song before and after a project gets music of its own; a project without any
/// has SMW's engine, and the build writes SMW's number for it.
/// </summary>
public static class LevelMusic
{
    /// <summary>What SMW plays each of its level songs for, by AddmusicK's number; the ROM has no names. From the levels whose
    /// headers ask for them and the code that does (<see cref="MusicInsert.LevelSongs"/>).</summary>
    private static readonly IReadOnlyDictionary<int, string> Names = new Dictionary<int, string>
    {
        [0x01] = "death", [0x02] = "game over", [0x03] = "boss beaten", [0x04] = "level cleared", [0x05] = "star", [0x06] = "P-switch",
        [0x07] = "keyhole", [0x08] = "iris out", [0x09] = "bonus game won", [0x0A] = "athletic", [0x0B] = "overworld level", [0x0C] = "underwater",
        [0x0D] = "Bowser", [0x0E] = "boss", [0x0F] = "underground", [0x10] = "ghost house", [0x11] = "castle", [0x12] = "switch palace",
        [0x13] = "intro", [0x14] = "egg rescued", [0x1F] = "Bowser fight, 1", [0x20] = "Bowser fight, 2", [0x21] = "Bowser fight, 3",
        [0x22] = "Bowser fight, 4", [0x23] = "Bowser fight, 5", [0x24] = "Bowser fight, 6", [0x25] = "Peach rescued",
    };

    /// <summary>The song at <paramref name="index"/> of the header's eight, by AddmusicK's number.</summary>
    public static int HeaderSong(Rom rom, int index)
        => rom.ReadByte(0x0584DB + index) is var n ? MusicInsert.LevelSongs.GetValueOrDefault(n, n) : 0;

    /// <summary>The songs a level can play: the project's numbered ones, or SMW's when it has none.</summary>
    public static IEnumerable<int> Available(ProjectFile data)
        => HasMusic(data) ? data.Music.SongList.Where(s => s.Number is > 0 and < 0xFF && data.Music.Songs.ContainsKey(s.Path)).Select(s => s.Number)
                          : Names.Keys;

    /// <summary>A song as a list shows it: the number the game will ask for, and the project's file or what SMW plays it for.</summary>
    public static string Label(ProjectFile? data, int song)
    {
        if (data is null || !HasMusic(data)) return $"{SmwNumber(song) ?? song:X2} — {Names.GetValueOrDefault(song, "not in the ROM")}";
        return $"{song:X2} — " + (data.Music.SongList.FirstOrDefault(s => s.Number == song) is { } slot
            ? Path.GetFileNameWithoutExtension(slot.Path) : "not in the project (the music fades)");
    }

    /// <summary>Whether the build puts our engine in, as <see cref="MusicInsert.Insert"/> decides it.</summary>
    private static bool HasMusic(ProjectFile data) => data.Music.SongList.Any(s => s.Number is > 0 and < 0xFF);

    /// <summary>SMW's own number for one of AddmusicK's, or null. Two pairs of SMW's are one song; either number plays it.</summary>
    private static int? SmwNumber(int song) => MusicInsert.LevelSongs.Where(kv => kv.Value == song).Select(kv => (int?)kv.Key).FirstOrDefault();

    // ---- the build ----

    public static bool Any(ProjectFile data) => data.Levels.Values.Any(l => l.Song is not null);

    /// <summary>The hook and its table as Asar source, "" when no level needs them, and the number songs from $40 up go by (level.asm;
    /// 0: none does). What cannot be done is a warning, and the level plays its header's song.</summary>
    public static (string Asm, int HighSong, string? Error) Source(Rom rom, ProjectFile data, List<string> warnings)
    {
        var none = ("", 0, (string?)null);
        if (!Any(data)) return none;
        if (!rom.Data.AsSpan(rom.FileOffset(0x058551), 4).SequenceEqual((byte[])[0xBF, 0xDB, 0x84, 0x05]))
        {
            warnings.Add("the levels' own songs are left out: $058551 is not SMW's code (Lunar Magic's music bypass, or a patch, is there)");
            return none;
        }
        if (rom.ReadByte(0x05D8E2) != 0x22)                       // the prep's, or Lunar Magic's: the level's number to $010B
        {
            warnings.Add("the levels' own songs are left out: the base does not keep the level's number (it needs Pipe Dream's prep or a level saved in Lunar Magic)");
            return none;
        }
        var table = Table(data, warnings);
        int high = 0;
        if (table.Any(n => n >= 0x40))
        {
            // Under $40 and no one's: past SMW's numbers, or $1E, the one of those nothing in SMW asks for.
            var taken = data.Music.SongList.Select(s => s.Number).ToHashSet();
            high = Enumerable.Range(0x29, 0x40 - 0x29).Reverse().Append(0x1E).FirstOrDefault(n => !taken.Contains(n));
            if (high == 0) return ("", 0, "a level plays a song numbered 40 or more, which needs one number from 29 to 3F with no song: give one of those songs a higher number");
        }
        var asm = new StringBuilder($"\n!HighSong = ${high:X2}\n").Append(MusicEngine.Source("level.asm")).Append("\nfreedata\nLevelSongs:\n");
        foreach (var row in table.Chunk(16)) asm.Append("    db ").AppendJoin(",", row.Select(n => $"${n:X2}")).Append('\n');
        return (asm.ToString(), high, null);
    }

    /// <summary>A byte per level: the number the ROM's engine knows the level's song by, 0 for the header's.</summary>
    private static byte[] Table(ProjectFile data, List<string> warnings)
    {
        var table = new byte[0x200];
        var have = Available(data).ToHashSet();
        foreach (var (key, state) in data.Levels.OrderBy(l => l.Key, StringComparer.Ordinal))
        {
            if (state.Song is not { } song || !RomBuilder.IsLevelKey(key, out int level) || level >= table.Length) continue;
            if (have.Contains(song)) table[level] = (byte)(HasMusic(data) ? song : SmwNumber(song)!.Value);
            else warnings.Add($"level {key} plays song {song:X2}, which the project does not have: it plays its header's");
        }
        return table;
    }
}
