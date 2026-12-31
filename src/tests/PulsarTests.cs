using PipeDream.Music;
using Xunit;

namespace PipeDream.Tests;

public class PulsarTests
{
    [PulsarFact]
    public void native_compiler_matches_the_reference_bytes_without_managed_fallback()
    {
        foreach (var row in MmlTests.Golden.Concat(MmlTests.Newer))
        {
            var song = MmlParser.Parse((string)row[0]);
            var result = MmlCompiler.Compile(song, 0x238D);
            Assert.True(result.CompiledByPulsar, $"Pulsar did not compile {row[0]}");
            Assert.Equal(((string)row[1]).ToUpperInvariant(), Convert.ToHexString(result.Bytes));
        }
    }

    [PulsarFact]
    public void hotpatch_reaches_pulsar_and_sets_the_driver_flags()
    {
        var song = MmlParser.Parse("#amk 4\r\n#option amk109hotpatch\r\n#0 $F4$01c8");
        var result = MmlCompiler.CompileForEditor(song, 0x238D);
        Assert.True(result.CompiledByPulsar);
        Assert.True(result.ChannelBytes![0] > 0);
        Assert.Equal("FA0480FA0601FA7F01F401", Convert.ToHexString(result.Bytes, 22, 11));
    }

    [Fact]
    public void amk4_shorthand_reaches_the_compiler_and_matches_its_expansion()
    {
        void Check(string source, string expanded)
        {
            var actual = MmlCompiler.CompileForEditor(MmlParser.Parse("#amk=4\n" + source), 0x238D);
            var expected = MmlCompiler.Compile(MmlParser.Parse("#amk 4\n" + expanded), 0x238D);
            Assert.True(actual.Ok, string.Join(", ", actual.Diagnostics));
            Assert.True(expected.Ok);
            Assert.Equal(PulsarCompiler.Available, actual.CompiledByPulsar);
            Assert.Equal(expected.Bytes, actual.Bytes);
            Assert.True(actual.ChannelBytes![0] > 0);
        }
        Check("#0 l=15. R", "#0 r=22");
        Check("#0 l8. C", "#0 c=36");
        Check("#0 v8,80 w12,120 t16,40 r4", "#0 $E8$08$50 $E1$0C$78 $E3$10$28 r4");
        Check("#0 (!!0) (!!-1) (!!1) r4", "#0 $FC$00$00$00$00 $FC$00$00$08$00 $FC$00$00$07$00 r4");
        Check("#tempoimmunity\n#0 r4", "#option tempoimmunity\n#0 r4");
        Check("#halvetempo\n#halvetempo\n#0 r4", "#option dividetempo 4\n#0 r4");
        Check("#option nspcvtable\n#0 $FA$7F$01 $F1 $00 $00 $00 R4", "#0 $FA $06 $01 $FA $7F $01 $F1 $00 $00 $00 r4");
    }

    [PulsarFact]
    public void editor_expands_nested_definitions_and_reads_the_version_at_the_end()
    {
        var song = MmlParser.Parse("""
            "dyn = \"VOL=40\""
            dyn
            #0 vVOL | y10,1,2 R4
            #amk 4
            """);
        var actual = MmlCompiler.CompileForEditor(song, 0x238D);
        var expected = MmlCompiler.Compile(MmlParser.Parse("#amk 4\n#0 v40 $DB $8A r4"), 0x238D);
        Assert.True(actual.CompiledByPulsar, string.Join(", ", actual.Diagnostics));
        Assert.Equal(expected.Bytes, actual.Bytes);
        Assert.True(actual.ChannelBytes![0] > 0);
    }

    [PulsarFact]
    public void extended_mask_and_off_commands_leave_the_next_command_aligned()
    {
        var song = MmlParser.Parse("#amk 4\n#0 $FA$FE$84$00 $FD $FE n5 c4 $DD $00 $04 o5 C r4");
        var result = MmlCompiler.CompileForEditor(song, 0x238D);
        Assert.True(result.CompiledByPulsar, string.Join(", ", result.Diagnostics));
        Assert.Contains("FAFE8400FDFEF805", Convert.ToHexString(result.Bytes));
        Assert.Contains("DD0004B0", Convert.ToHexString(result.Bytes));
    }

    [PulsarFact]
    public void manual_echo_disable_only_frees_the_final_page_as_the_first_command()
    {
        void Check(string source, bool dry)
        {
            var song = MmlParser.Parse("#amk 4\n" + source);
            var result = MmlCompiler.Compile(song, 0x238D);
            Assert.True(result.CompiledByPulsar);
            Assert.Equal(dry, result.EchoDisabled);
            Assert.Equal(dry ? 0x80 : 0, result.Bytes[26]);
            var image = MusicLayout.Build([], song, _ => [], _ => null);
            Assert.True(image.Ok);
            Assert.Equal(dry ? 0x10000 : 0xFF00, image.SamplesEnd + image.Free);
        }
        Check("#option nspcvtable\n#0 $FA$7F$01 r4", true);
        Check("#0 $FA$06$01 $FA$7F$01 r4", false);
        Check("#0 $FA$FE$A0$01 r4", true);
        Check("#0 $FA$7F$01 $F1$00$00$00 r4", false);
    }

    [Fact]
    public void editor_resolves_a_named_instrument_inside_a_project_sample_group()
    {
        var music = new MusicState();
        music.Samples["kit/one.brr"] = [0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0];
        music.Samples["kit/two.brr"] = [0, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0];
        music.Groups.Add(new() { Name = "my-kit", Samples = [new() { Path = "kit/one.brr" }, new() { Path = "kit/two.brr" }] });
        var song = MusicInsert.ParseSong("""
            #amk 4
            #path "kit"
            #samples { #my-kit }
            #instruments { "two.brr" $FF $E0 $00 $03 $00 }
            #0 @30 r4
            """, music);
        var result = MmlCompiler.CompileForEditor(song, 0x238D);
        Assert.True(result.Ok, string.Join(", ", result.Diagnostics));
        Assert.Equal(PulsarCompiler.Available, result.CompiledByPulsar);
        Assert.Equal(1, result.Bytes[6]);
        Assert.Contains(1, result.UsedSamples!);
        Assert.True(result.ChannelBytes![0] > 0);
    }

    [Theory]
    [InlineData("#amk 3\n#0 r4")]
    [InlineData("#amk 5\n#0 r4")]
    [InlineData("#amk 4\n#0 $FA$FE$80$02 r4")]
    [InlineData("#amk 4\n#0 $FA$7F$08 r4")]
    [InlineData("#amk 4\n#0 $FC$00$01$05$00 r4")]
    [InlineData("#amk 3\n#option amk109hotpatch\n#0 r4")]
    [InlineData("#amk 4\n#0 r4\n#option amk109hotpatch")]
    [InlineData("#amk 4\n#0 $FA $7F $FF r4")]
    [InlineData("#amk 4\n#0 t5,0 r4")]
    public void invalid_commands_cannot_slip_through_the_fallback(string source)
        => Assert.False(MmlCompiler.Compile(MmlParser.Parse(source), 0x238D).Ok);

    [PulsarFact]
    public void project_groups_and_instrument_pointers_follow_the_load_address()
    {
        var song = MmlParser.Parse("""
            #amk 2
            #samples { #Kit "mine.brr" }
            #instruments { "mine.brr" $FF $E0 $B8 $04 $00 }
            #0 [@2 r4]2 $DA $05 @30 r4
            """);
        var result = MmlCompiler.Compile(song, 0x4100, _ => 7);
        Assert.True(result.CompiledByPulsar);
        Assert.Equal(0x4106, result.InstrumentTable);
        Assert.Equal(7, result.Bytes[6]);
        Assert.True(result.UsedSamples!.SetEquals([2, 7]));
    }

    [PulsarFact]
    public void editor_and_layout_use_pulsar_padding_and_preserve_channel_sizes()
    {
        var song = MmlParser.Parse("#amk 2\n#pad 0100\n#0 r4");
        var editor = MmlCompiler.CompileForEditor(song, 0x238D);
        Assert.True(editor.CompiledByPulsar);
        Assert.Equal(256, editor.Bytes.Length);
        Assert.True(editor.ChannelBytes![0] > 0);
        var image = MusicLayout.Build([], song, _ => [], _ => null);
        Assert.True(image.Ok);
        Assert.Equal(256, image.SamplesEnd - image.SongBase);
    }

    [PulsarFact]
    public void native_effect_respects_the_no_end_flag()
    {
        Assert.Equal(new byte[] { 48, 0xC7 }, PulsarCompiler.TryEffect("r4", true));
        Assert.Equal(new byte[] { 48, 0xC7, 0 }, PulsarCompiler.TryEffect("r4", false));
    }

    [Fact]
    public void padding_must_fit_at_the_actual_load_address()
    {
        var song = MmlParser.Parse("#amk 2\n#pad 0100\n#0 r4");
        Assert.Equal(256, MmlCompiler.Compile(song, 0xFF00).Bytes.Length);
        Assert.False(MmlCompiler.Compile(song, 0xFF01).Ok);
    }

    [Fact]
    public void editor_keeps_the_position_of_a_bad_command()
    {
        var result = MmlCompiler.CompileForEditor(MmlParser.Parse("#amk 2\n#0 o7 r4"), 0x238D);
        Assert.False(result.Ok);
        Assert.Equal((2, 4), (result.Diagnostics[0].Line, result.Diagnostics[0].Column));
    }
}

public sealed class PulsarFactAttribute : FactAttribute
{
    public PulsarFactAttribute()
    {
        if (!PulsarCompiler.Available) Skip = "Build the native compiler with sh tools/pulsar/build.sh";
    }
}
