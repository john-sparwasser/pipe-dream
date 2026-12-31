using PipeDream.Music;
using Xunit;

namespace PipeDream.Tests;

/// <summary>Songs laid out in ARAM with their samples (music/MusicLayout.cs), and SMW's own samples read from a ROM.</summary>
public class MusicLayoutTests
{
    private static (byte[] Code, IReadOnlyDictionary<string, int> Labels) Engine() => MusicEngineTests.AssembleEngine();

    /// <summary>A sample's bytes in an ARAM image: the directory entry's start, up to the block marked last, and its loop offset.</summary>
    private static (byte[] Data, int Loop) SampleAt(byte[] ram, int dirPage, int index)
    {
        int e = dirPage * 0x100 + 4 * index;
        int start = ram[e] | ram[e + 1] << 8, loop = ram[e + 2] | ram[e + 3] << 8, end = start;
        while ((ram[end] & 1) == 0) end += 9;
        return (ram[start..(end + 9)], loop - start);
    }

    [AsarFact]
    public void empty_brr_reserves_a_silent_slot_without_accepting_other_empty_samples()
    {
        if (!File.Exists(ReferenceRoms.Vanilla)) return;
        var rom = Rom.Load(ReferenceRoms.Vanilla);
        var data = new ProjectFile();
        data.Music.Samples["EMPTY.brr"] = [];
        data.Music.Samples["bad.brr"] = [];
        const string mml = "#amk 4\n#samples { \"EMPTY.brr\" }\n#0 @0 r4";
        var (spc, errors) = MusicInsert.Spc(rom, data, "test", mml);
        Assert.Empty(errors);
        Assert.NotNull(spc);
        var bad = MusicInsert.Spc(rom, data, "test", mml.Replace("EMPTY", "bad"));
        Assert.Null(bad.Spc);
        Assert.Contains(bad.Errors, e => e.Contains("not a BRR sample"));
    }

    [AsarFact]
    public void embedded_driver_applies_direct_gain_after_variable_length_commands()
    {
        var (engine, labels, errors) = MusicEngine.Assemble();
        Assert.Empty(errors);
        var song = MmlParser.Parse("#amk 4\n#option amk109hotpatch\n#0 @0 $FA$FE$FF$00 $FD $FE $FC$20$01$FF$00 c1");
        byte[] silent = [0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0];
        var image = MusicLayout.Build(engine, song, _ => Enumerable.Repeat(silent, 20).ToList(), _ => null);
        Assert.True(image.Ok, string.Join(", ", image.Problems));
        var cpu = new Spc700 { Pc = labels["Start"], Sp = 0xEF };
        image.Ram.CopyTo(cpu.Ram, 0);
        cpu.Run(40000);
        cpu.FromCpu[2] = 1;
        cpu.Run(100000);
        Assert.Equal(0x20, cpu.Dsp[0x07]);
        Assert.Equal(0, cpu.Dsp[0x05] & 0x80);
    }

    [AsarFact]
    public void global_songs_keep_their_own_sample_directory_after_a_local_upload()
    {
        var (engine, labels) = Engine();
        var global = MmlParser.Parse("#amk 4\n#samples { \"a.brr\" }\n#0 @0 r4");
        var local = MmlParser.Parse("#amk 4\n#samples { \"b.brr\" }\n#0 @0 r4");
        byte[] sample = [0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9];
        var globals = Enumerable.Range(1, 45).Select(i => (i, global)).ToList();
        var b = MusicLayout.Base(engine, null, globals, _ => [], sample: name => name == "a.brr" ? sample : null);
        Assert.True(b.Ok, string.Join(", ", b.Problems));
        var image = MusicLayout.Local(b, local, _ => [], _ => [0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0]);
        Assert.True(image.Ok, string.Join(", ", image.Problems));
        int table = image.Ram[MusicLayout.GlobalInfo] | image.Ram[MusicLayout.GlobalInfo + 1] << 8;
        int page = image.Ram[table + 6];
        Assert.Equal(page, image.Ram[table + 6 * 45]);
        Assert.NotEqual(image.DirPage, page);
        Assert.Equal(sample[2..], SampleAt(image.Ram, page, 0).Data);

        var cpu = new Spc700 { Pc = labels["Start"], Sp = 0xEF };
        image.Ram.CopyTo(cpu.Ram, 0);
        cpu.Run(40000);
        cpu.FromCpu[2] = 45; // The final six-byte record crosses the first 256 bytes.
        cpu.Run(100000);
        Assert.Equal(page, cpu.Dsp[0x5D]);
    }

    [Fact]
    public void the_last_page_is_available_only_when_every_song_disables_echo()
    {
        const string dry = "#amk 4\n#option amk109hotpatch\n";
        var local = MmlParser.Parse(dry + "#pad FB00\n#0 r4");
        var image = MusicLayout.Build([], local, _ => [], _ => null);
        Assert.True(image.Ok);
        Assert.Equal(65536, image.SamplesEnd);
        var shared = MusicLayout.Base([], null, [(1, MmlParser.Parse("#amk 2\n#0 r4"))], _ => []);
        Assert.True(shared.Ok);
        var padded = MmlParser.Parse(dry + $"#pad {65536 - shared.LocalBase:X4}\n#0 r4");
        var unsafeImage = MusicLayout.Local(shared, padded, _ => [], _ => null);
        Assert.False(unsafeImage.Ok);
        Assert.Contains("echo buffer", unsafeImage.Problems[0].Message);
    }

    [Fact]
    public void echo_disable_does_not_mask_a_later_delay_or_raw_dsp_write()
    {
        var song = MmlParser.Parse("#amk 4\n#0 $FA $04 $80 $F1 $03 $00 $01 $F6 $7D $06 r4");
        Assert.Empty(song.Diagnostics);
        Assert.Equal(6, MusicLayout.EchoDelay(song));
    }

    [Fact]
    public void a_group_sample_neither_important_nor_named_is_left_out_as_addmusick_leaves_it()
    {
        if (!File.Exists(ReferenceRoms.Vanilla)) return;
        var stock = SmwSound.StockSamples(Rom.Load(ReferenceRoms.Vanilla));
        var (code, _) = MusicEngineTests.AssembleEngine();
        IReadOnlyList<byte[]>? Group(string g) => g == "default" ? stock : null;
        var b = MusicLayout.Base(code, null, [], Group, stock.Where((_, i) => i is not (0x0D or 0x0F or 0x11)));
        int[] Kept(string mml)
        {
            var image = MusicLayout.Local(b, MmlParser.Parse("#amk 2\n" + mml), Group, _ => null);
            Assert.True(image.Ok, string.Join("; ", image.Problems));
            int Start(int i) => image.Ram[image.DirPage * 256 + 4 * i] | image.Ram[image.DirPage * 256 + 4 * i + 1] << 8;
            return [.. new[] { 0x0D, 0x0F, 0x11 }.Where(i => image.Ram.AsSpan(Start(i), stock[i].Length - 2).SequenceEqual(stock[i].AsSpan(2)))];
        }
        Assert.Empty(Kept("#0 @0 c4"));                                          // measured: AddmusicK uploads none of the three
        Assert.Equal([0x0D], Kept("#0 @0 c4 @14"));                              // an instrument set, even after the last note
        Assert.Equal([0x0D], Kept("#instruments { @14 $8F $E0 $00 $03 $00 }\n#0 @0 c4"));   // or only defined
        Assert.Equal([0x0F, 0x11], Kept("#0 $DA $15 c4 @17 c4"));
    }

    [Fact]
    public void smws_samples_come_from_the_rom_as_addmusick_ships_them()
    {
        if (!File.Exists(ReferenceRoms.Vanilla) || AmkOracle.Root is not { } root) return;
        var stock = SmwSound.StockSamples(Rom.Load(ReferenceRoms.Vanilla));
        var files = Directory.GetFiles(Path.Combine(root, "samples", "default"), "*.brr").OrderBy(f => f, StringComparer.Ordinal).ToList();
        Assert.Equal(files.Count, stock.Count);
        for (int i = 0; i < stock.Count; i++) Assert.Equal(File.ReadAllBytes(files[i]), stock[i]);
    }

    [AsarFact]
    public void the_map_is_engine_directory_song_samples_with_room_for_the_echo()
    {
        var (code, _) = Engine();
        var image = MusicLayout.Build(code, MmlParser.Parse("#amk 2\n#0 $F1 $04 $40 $01 c4"), MusicEngineTests.GroupSamples, MusicEngineTests.SampleFile);
        Assert.True(image.Ok, string.Join("; ", image.Problems));
        Assert.Equal((MusicLayout.EngineBase + code.Length + 0xFF) >> 8, image.DirPage);
        Assert.Equal(image.DirPage * 0x100 + 4 * 20, image.SongBase);          // twenty #default samples, then the song
        Assert.Equal(4, image.EchoDelay);
        Assert.Equal(0x10000 - 4 * 0x800, image.SamplesEnd + image.Free);
        Assert.Equal(image.SongBase, image.Ram[MusicLayout.SongInfo] | image.Ram[MusicLayout.SongInfo + 1] << 8);
        Assert.Equal(image.DirPage, image.Ram[MusicLayout.SongInfo + 4]);
    }

    [AsarFact]
    public void a_song_and_samples_too_big_for_its_echo_are_refused_as_addmusick_does()
    {
        var (code, _) = Engine();
        var big = Enumerable.Range(0, 20).Select(_ => new byte[2 + 9 * 300]).ToList();     // 54 KB of samples
        for (int i = 0; i < 20; i++) { big[i][3] = (byte)i; big[i][^9] = 1; }                      // no two the same
        var image = MusicLayout.Build(code, MmlParser.Parse("#amk 2\n#0 $F1 $0F $40 $01 " + string.Concat(Enumerable.Range(0, 20).Select(i => $"$F3 ${i:X2} $04 c4 "))), g => big, _ => null);
        Assert.False(image.Ok);
        Assert.StartsWith("Echo buffer exceeded total space in ARAM.", image.Problems[0].Message);
    }

    [Fact]
    public void effects_past_a_songs_own_samples_are_silent_and_a_cut_sample_ends()
    {
        static byte[] Brr(params byte[] headers) => [0, 0, .. headers.SelectMany(h => new byte[] { h, 1, 2, 3, 4, 5, 6, 7, 8 })];
        var instruments = new byte[9 * 9];
        instruments[9 * 7 + 4] = 1;                                                 // the effects' samples: 1 and 3
        instruments[9 * 8 + 4] = 3;
        var effects = new SoundEffects(instruments, [], []);
        AramImage Song(int pad) => MusicLayout.Build([], MmlParser.Parse($"#amk 2\n#samples {{ \"a.brr\" \"b.brr\" }}\n#pad ${pad:X4}\n#0 @0 r4"), _ => [],
            name => name == "a.brr" ? Brr(1) : Brr(0, 0, 2, 1), effects);
        var easy = Song(0x1000);
        Assert.True(easy.Ok, string.Join("; ", easy.Problems));
        Assert.Equal(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0, 0 }, SampleAt(easy.Ram, easy.DirPage, 3).Data);
        var tight = Song(0x1000 + easy.Free + 9);
        Assert.Equal(9, tight.Shortened);
        Assert.Equal(1, SampleAt(tight.Ram, tight.DirPage, 1).Data[^9]);            // it ends there; it does not loop
    }

    [AsarFact]
    public void a_preview_is_refused_when_the_build_would_refuse_the_song()
    {
        if (!File.Exists(ReferenceRoms.Vanilla)) return;
        var rom = Rom.Load(ReferenceRoms.Vanilla);
        var p = new ProjectFile();
        p.Music.Songs["star.mml"] = "#amk 2\n#0 $F1 $0F $40 $01 @0 c4";                // the longest echo, whatever local song is in
        p.Music.Songs["long.mml"] = "#amk 2\n#pad $9000\n#0 @0 c4";
        Assert.NotNull(MusicInsert.Spc(rom, p, "long.mml", p.Music.Songs["long.mml"]).Spc);
        p.Music.SongList.Add(new MusicState.SongSlot { Number = 1, Path = "star.mml", Global = true });
        p.Music.SongList.Add(new MusicState.SongSlot { Number = 0x0A, Path = "long.mml" });
        Assert.StartsWith("line 1: Echo buffer exceeded", MusicInsert.Spc(rom, p, "long.mml", p.Music.Songs["long.mml"]).Errors.Single());
        Assert.False(MusicInsert.Insert(rom, p).Ok);

        // A preview asks for a number no global song has.
        var (spc, _) = MusicInsert.Spc(rom, p, "new.mml", "#amk 2\n#0 @1 c4");
        Assert.Equal(2, spc!.Ram[0xF6]);
    }

    [AsarFact]
    public void a_song_that_almost_fits_shortens_the_samples_only_effects_play()
    {
        if (!File.Exists(ReferenceRoms.Vanilla)) return;
        var rom = Rom.Load(ReferenceRoms.Vanilla);
        var (code, _) = Engine();
        var stock = SmwSound.StockSamples(rom);
        var effects = SmwSound.Effects(rom, SoundEffects.SmwInstruments(rom));
        AramImage Song(int blocks)
        {
            var own = new byte[2 + 9 * blocks];
            own[^9] = 1;
            return MusicLayout.Build(code, MmlParser.Parse("#amk 2\n#samples { #default \"own.brr\" }\n#0 @0 c4 $F3 $14 $04 c4"), _ => stock, _ => own, effects);
        }
        var easy = Song(1);
        int room = easy.Free / 9;
        Assert.Equal(0, Song(1 + room).Shortened);

        var tight = Song(1 + room + 200);
        Assert.True(tight.Ok, string.Join("; ", tight.Problems));
        Assert.InRange(tight.Shortened, 1, 1800);
        // The longest, thunder, has lost its end: it is the same up to there, and still at least half of it is left.
        var (whole, _) = SampleAt(easy.Ram, easy.DirPage, 0x13);
        var (cut, _) = SampleAt(tight.Ram, tight.DirPage, 0x13);
        Assert.InRange(cut.Length, whole.Length / 2, whole.Length - 9);
        Assert.Equal(whole[..(cut.Length - 9)], cut[..^9]);
        // What the song itself plays is whole.
        Assert.Equal(SampleAt(easy.Ram, easy.DirPage, 0).Data, SampleAt(tight.Ram, tight.DirPage, 0).Data);

        Assert.False(Song(1 + room + 1000).Ok);
    }

    [AsarFact]
    public void a_sample_nothing_plays_takes_no_room_and_the_same_bytes_are_kept_once()
    {
        var (code, _) = Engine();
        var brrs = Enumerable.Range(0, 20).Select(i => { var b = new byte[2 + 90]; b[3] = (byte)(i / 2); b[^9] = 1; return b; }).ToList();     // pairs
        AramImage Song(string mml) => MusicLayout.Build(code, MmlParser.Parse("#amk 2\n#0 " + mml), _ => brrs, _ => null);
        int none = Song("r4").SamplesEnd;
        Assert.Equal(90, Song("$F3 $02 $04 c4").SamplesEnd - none - 3);                                     // 3: the text's own bytes
        Assert.Equal(90, Song("$F3 $02 $04 c4 $F3 $03 $04 c4").SamplesEnd - none - 7);
        Assert.Equal(180, Song("$F3 $02 $04 c4 $F3 $04 $04 c4").SamplesEnd - none - 7);
    }

    [AsarFact]
    public void a_missing_sample_or_group_is_named()
    {
        var (code, _) = Engine();
        var image = MusicLayout.Build(code, MmlParser.Parse("#amk 2\n#samples { #nosuch \"gone.brr\" }\n#0 c4"), _ => null, _ => null);
        Assert.Contains(image.Problems, p => p.Message.Contains("\"nosuch\""));
        Assert.Contains(image.Problems, p => p.Message.Contains("\"gone.brr\""));
    }

    /// <summary>The numbering, end to end: every sample a corpus song's instruments can name is, in our ARAM, the same bytes with the
    /// same loop point as in AddmusicK's.</summary>
    [AmkFact]
    public void every_sample_index_holds_the_sample_addmusick_puts_there()
    {
        var (code, _) = Engine();
        var spcs = AmkOracle.Compile(AmkOracle.Root!, "dv.mml", "ek.mml", "ct_fanfare_2.opt.mml", "click.mml");
        int compared = 0;
        foreach (var (name, spc) in spcs)
        {
            var song = MmlParser.Parse(File.ReadAllText(Path.Combine(AmkOracle.Root!, "music", name + (name.EndsWith(".opt") ? ".mml" : ".mml"))));
            var image = MusicLayout.Build(code, song, MusicEngineTests.GroupSamples, MusicEngineTests.SampleFile);
            Assert.True(image.Ok, name + ": " + string.Join("; ", image.Problems));
            // The samples its custom instruments name (AddmusicK leaves unused ones out, so their entries mean nothing).
            var used = Enumerable.Range(0, song.Instruments.Count).Select(k => (int)image.Ram[image.InstrumentTable + 6 * k])
                .Where(srcn => srcn < 0x80).Distinct().ToList();
            compared += used.Count;
            foreach (int i in used)
            {
                var ours = SampleAt(image.Ram, image.DirPage, i);
                var theirs = SampleAt(spc.Ram, spc.Dsp[0x5D], i);
                Assert.True(ours.Data.SequenceEqual(theirs.Data) && ours.Loop == theirs.Loop, $"{name}: sample {i} differs ({ours.Data.Length} bytes vs {theirs.Data.Length})");
            }
        }
        Assert.True(compared > 20, $"only {compared} samples compared");
    }
}
