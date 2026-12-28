using PipeDream.Services;
using Xunit;

namespace PipeDream.Tests;

/// <summary>A level's own song (data/LevelMusic.cs, data/musicdriver/level.asm): SMW's header code, hooked, in the 65816 emulator,
/// and the session that picks it.</summary>
public class LevelMusicTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "pdlevelmusic-" + Guid.NewGuid().ToString("N")[..8]);
    public void Dispose() { try { Directory.Delete(dir, recursive: true); } catch { } }

    private static ProjectFile WithSongs(params int[] numbers)
    {
        var p = new ProjectFile();
        foreach (int n in numbers)
        {
            p.Music.Songs[$"s{n:X2}.mml"] = "#amk 2\n#0 t60 @0 o4 c4 d4";
            p.Music.SongList.Add(new MusicState.SongSlot { Number = n, Path = $"s{n:X2}.mml" });
        }
        return p;
    }

    /// <summary>SMW's header decoder (CODE_0584E3) on a level's own header, as the level loads: what $0DDA is after.</summary>
    private static int Load(Cpu65816 cpu, Rom rom, int level)
    {
        int header = rom.Layer1Pointer(level);
        (cpu.At(0x65), cpu.At(0x66), cpu.At(0x67)) = ((byte)header, (byte)(header >> 8), (byte)(header >> 16));
        (cpu.At(0x010B), cpu.At(0x010C)) = ((byte)level, (byte)(level >> 8));
        cpu.PresetWidths(true, true);
        cpu.PresetDbr(0);
        cpu.CallNear(0x0584E3);
        return cpu.At(0x0DDA);
    }

    [AsarFact]
    public void without_project_music_a_level_plays_any_of_smws_songs()
    {
        if (PreppedRom.Path is not { } path) return;
        var rom = Rom.Load(path);
        var p = new ProjectFile();
        p.Level(0x105).Song = 0x1F;                              // SMW's $19
        p.Level(0x103).Song = 0x29;                              // no such song in SMW
        var r = MusicInsert.Insert(rom, p);
        Assert.True(r.Ok, string.Join("\n", r.Errors));
        Assert.Contains("103", Assert.Single(r.Warnings));
        Assert.Equal(0xA9, rom.ReadByte(0x0080E8));               // SMW's own engine is left alone

        var cpu = new Cpu65816(rom);
        Assert.Equal(0x19, Load(cpu, rom, 0x105));
        Assert.Equal(0x59, Load(cpu, rom, 0x105));                // the same song: bit 6, do not start it again
        Assert.Equal(0x02, Load(cpu, rom, 0x106));                // no song of its own: the header's
        Assert.Equal(0x01, Load(cpu, rom, 0x103));                // nor one the ROM lacks
    }

    /// <summary>On LoROM, and on a ROM with the SA-1 Pack in, where the RAM moves.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void a_song_numbered_40_or_more_goes_by_a_free_number_until_the_nmi(bool sa1)
    {
        string? path = sa1 ? ReferenceRoms.Sa1LevelSave : PreppedRom.Path;
        if (!Asar.Available || !File.Exists(path)) return;
        var rom = Rom.Load(path);
        Assert.Equal(sa1, rom.Map is Sa1Map);
        var p = WithSongs(0x0B, 0x3F, 0x50, 0x51);
        (p.Level(0x105).Song, p.Level(0x103).Song, p.Level(0x102).Song) = (0x50, 0x51, 0x3F);
        var r = MusicInsert.Insert(rom, p);
        Assert.True(r.Ok, string.Join("\n", r.Errors));

        const int High = 0x3E;                                    // $3F is a song's
        var cpu = new Cpu65816(rom);
        Assert.Equal(High, Load(cpu, rom, 0x105));
        Assert.Equal(0x50, cpu.At(0x1DFF));
        Assert.Equal(High | 0x40, Load(cpu, rom, 0x105));         // the same song goes on
        cpu.At(0x0DDA) &= 0xBF;                                   // (as $00973B leaves it)
        Assert.Equal(High, Load(cpu, rom, 0x103));                // another level's high song is a new one
        Assert.Equal(0x51, cpu.At(0x1DFF));
        cpu.At(0x0DDA) |= 0x80;                                   // the star plays: the new song waits under it
        Assert.Equal(High | 0x80, Load(cpu, rom, 0x105));
        Assert.Equal(High | 0xC0, Load(cpu, rom, 0x105));
        cpu.At(0x0DDA) = 0;
        Assert.Equal(0x3F, Load(cpu, rom, 0x102));                // and a low one goes as itself
        Assert.Equal(0x0B, Load(cpu, rom, 0x106));
    }

    [AsarFact]
    public void the_nmi_uploads_the_level_song_the_free_number_stands_for()
    {
        if (PreppedRom.Path is not { } path) return;
        var rom = Rom.Load(path);
        var p = WithSongs(0x0B, 0x50);
        p.Level(0x105).Song = 0x50;
        var r = MusicInsert.Insert(rom, p);
        Assert.True(r.Ok, string.Join("\n", r.Errors));
        var spc = Spc700.PoweredOn();
        var cpu = MusicSnesTests.Wired(rom, spc);
        cpu.CallNear(0x0080E8);
        spc.Run(40_000);
        cpu.Ram7E[0x1DFB] = (byte)Load(cpu, rom, 0x105);           // $009738
        for (int f = 0; f < 60; f++)
        {
            cpu.PresetWidths(true, true);
            cpu.PresetDbr(0);
            cpu.CallLong(r.Labels["Nmi"]);
            spc.Run(17_066);
        }
        Assert.Equal((0x50, 0), (cpu.Ram7E[0x1DFD], cpu.Ram7E[0x1DFE]));      // in ARAM, and the engine has echoed it
    }

    [AsarFact]
    public void a_hook_that_cannot_go_in_is_said_and_changes_nothing()
    {
        if (PreppedRom.Path is not { } path) return;
        var p = new ProjectFile();
        p.Level(0x105).Song = 0x1F;
        var taken = Rom.Load(path);
        taken.Data[taken.FileOffset(0x058551)] = 0x22;
        var before = taken.Data.ToArray();
        Assert.Contains("$058551", Assert.Single(MusicInsert.Insert(taken, p).Warnings));
        Assert.Equal(before, taken.Data);
        Assert.Contains("level's number", Assert.Single(MusicInsert.Insert(Rom.Load(ReferenceRoms.Vanilla), p).Warnings));

        var full = WithSongs([0x1E, .. Enumerable.Range(0x29, 0x40 - 0x29), 0x50]);
        full.Level(0x105).Song = 0x50;
        var r = MusicInsert.Insert(Rom.Load(path), full);
        Assert.False(r.Ok);
        Assert.Contains("29 to 3F", Assert.Single(r.Errors));
    }

    // ---- the session ----

    private EditorSession? Session()
    {
        if (!File.Exists(ReferenceRoms.Vanilla)) return null;
        var s = new EditorSession();
        Assert.True(s.NewProject(Path.Combine(dir, "proj"), ReferenceRoms.Vanilla), s.Status);
        s.ShowLevel(0x105);
        return s;
    }

    [Fact]
    public void picking_a_song_uses_the_header_when_it_can()
    {
        if (Session() is not { } s) return;
        var state = () => s.Project!.Data.Level(0x105);
        Assert.Equal(0x0B, s.LevelSong);
        Assert.Equal(27, s.LevelSongChoices.Count);               // SMW's 29 level songs, two of them twice
        Assert.Contains((0x1F, "19 — Bowser fight, 1"), s.LevelSongChoices);

        s.SetLevelSong(0x1F);
        Assert.Equal((0x1F, 0x1F), (state().Song, s.LevelSong));
        Assert.False(s.HasHeaderOverride);
        Assert.NotEmpty(state().Objects);                         // the entry is the whole level, not a bare one

        s.SetLevelSong(0x0B);                                     // the header has it already
        Assert.Null(state().Song);
        Assert.False(s.HasHeaderOverride);

        s.SetLevelSong(0x1F);
        s.SetLevelSong(0x0F);
        Assert.Null(state().Song);
        Assert.Equal((1, 0x0F), (s.Header!.Value.Music, s.LevelSong));

        s.SetLevelSong(0x1F);
        s.ApplyHeader(s.Header!.Value with { Time = 1 });         // another header field leaves it
        Assert.Equal(0x1F, s.LevelSong);
        s.ApplyHeader(s.Header!.Value with { Music = 3 });        // the header's music takes over
        Assert.Equal((null, 0x11), (state().Song, s.LevelSong));
    }

    [Fact]
    public void a_projects_songs_are_the_choices_and_a_new_number_follows()
    {
        if (Session() is not { } s) return;
        s.NewSong("tune", out var tune);
        s.NewSong("loose", out _);                                // no number: not in the ROM, so not a choice
        s.SetSongNumber(tune!, 0x50, global: false);
        Assert.Equal(["0B — not in the project (the music fades)", "50 — tune"], s.LevelSongChoices.Select(c => c.Label));
        s.SetLevelSong(0x50);
        s.SetSongNumber(tune!, 0x2A, global: false);
        Assert.Equal(0x2A, s.LevelSong);
        Assert.Equal("2A — tune", s.LevelOwnSongLabel);
    }
}
