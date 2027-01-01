using PipeDream.Ui.Tests;
using Xunit;

namespace PipeDream.Tests;

/// <summary>
/// What a custom sprite sees in each status (reference/PIXI_PORT.md, "Status entry points"): a built
/// ROM's status dispatch ($018127) run in <see cref="Cpu65816"/>, noting which of SMW's code for the
/// status, MAIN and a printed KICKED ran, in what order, and the registers each was entered with.
/// </summary>
public class SpriteStatusTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("pdstatus-").FullName;
    public void Dispose() { try { Directory.Delete(dir, recursive: true); } catch { } }

    private const int Slot = 3, Dispatch = 0x018127;

    // Each entry opens with a NOP, after which the registers are still what it was entered with.
    private const string Plain = "print \"INIT \",pc\n    NOP\n    RTL\nprint \"MAIN \",pc\n    NOP\n    RTL\n";
    private const string Kicked = Plain + "print \"KICKED \",pc\n    NOP\n    RTL\n";

    /// <summary>One entry that ran, and A and X on entry to it.</summary>
    private sealed record Entered(string What, int A, int X);

    [AsarRomFact]
    public void each_status_runs_smws_code_then_main_on_lorom() => EachStatus(sa1: false);

    [Sa1BuildFact]
    public void each_status_runs_smws_code_then_main_on_sa1()
    {
        Assert.True(TestConfigDir.SeedSa1());
        EachStatus(sa1: true);
    }

    private void EachStatus(bool sa1)
    {
        var rom = Build("plain", Plain, sa1);
        foreach (var (status, prop2, want) in new[]
        {
            (0x07, 0x00, "SMW"),       (0x07, 0x40, "SMW MAIN"), (0x07, 0x80, "MAIN"),
            (0x08, 0x00, "MAIN"),      (0x08, 0x40, "MAIN"),     (0x08, 0x80, "MAIN"),
            (0x09, 0x00, "SMW MAIN"),  (0x09, 0x40, "SMW MAIN"), (0x09, 0x80, "MAIN"),
            (0x0A, 0x00, "SMW MAIN"),  (0x0A, 0x40, "SMW MAIN"), (0x0A, 0x80, "MAIN"),
            (0x0C, 0x00, "SMW MAIN MAIN"),                       // SMW's code for 0C runs MAIN itself ($0185C3)
        })
            Holds(rom, status, prop2, want);
        Assert.Equal(new Entered("INIT", 0x01, Slot), Assert.Single(Run(rom, 0x01, 0x00).Ran));

        // SMW's code for 09 makes a springboard (2F) normal again: MAIN is still told 09.
        var (ran, after) = Run(rom, 0x09, 0x00, actsLike: 0x2F);
        Assert.Equal(0x08, after);
        Assert.Equal(new Entered("MAIN", 0x09, Slot), ran[^1]);

        // The sprite's own entry runs alone, whatever bit 6 says; bit 7 still puts MAIN in its place.
        var kicked = Build("kicked", Kicked, sa1);
        foreach (var (status, prop2, want) in new[]
                 { (0x0A, 0x00, "KICKED"), (0x0A, 0x40, "KICKED"), (0x0A, 0x80, "MAIN"), (0x09, 0x00, "SMW MAIN") })
            Holds(kicked, status, prop2, want);

        // X is the slot even when SMW's code leaves another there: LDX #$05 : RTS in place of 0A's.
        byte[] clobber = [0xA2, 0x05, 0x60];
        clobber.CopyTo(rom.Data, rom.FileOffset(SmwsCode(rom, 0x0A)));
        Holds(rom, 0x0A, 0x00, "SMW MAIN");
    }

    private static void Holds(Rom rom, int status, int prop2, string want)
    {
        var ran = Run(rom, status, prop2).Ran;
        string at = $"status {status:X2} prop2 {prop2:X2}: ";
        Assert.Equal(at + want, at + string.Join(" ", ran.Select(e => e.What)));
        foreach (var main in ran.Where(e => e.What == "MAIN"))
            Assert.Equal($"{at}A {status:X2} X {Slot}", $"{at}A {main.A:X2} X {main.X}");
    }

    /// <summary>The dispatch run once for the sprite in <see cref="Slot"/>; also the status it left.</summary>
    private static (List<Entered> Ran, int Status) Run(Rom rom, int status, int prop2, int actsLike = 0x36)
    {
        int entry = rom.ReadValue(0x02FFEE, 3) + 0x1A * 0x10;
        var marks = new Dictionary<int, string>
        {
            [rom.ReadValue(entry + 8, 3) & 0x7FFFFF] = "INIT",
            [rom.ReadValue(entry + 11, 3) & 0x7FFFFF] = "MAIN",
        };
        if (status != 0x01) marks[SmwsCode(rom, status)] = "SMW";
        if (SpriteInsertTests.StatusTableOf(rom) + 0x1A * 0x10 is var own && rom.ReadValue(own + 3, 3) is > 0 and var kicked)
            marks[kicked & 0x7FFFFF] = "KICKED";

        var cpu = new Cpu65816(rom);
        cpu.RunAsSa1Cpu();
        cpu.PresetDbr(0x01);
        cpu.PresetRegs(0, Slot, 0);
        bool sa1 = rom.Map is Sa1Map;
        void Own(int lorom, int onSa1, int v) { if (sa1) cpu.Bus(0, onSa1 + Slot) = (byte)v; else cpu.Ram7F[lorom + Slot] = (byte)v; }
        Own(0xAB10, 0x6040, 0x08);                                         // !extra_bits: custom
        Own(0xAB34, 0x606D, prop2);                                        // !extra_prop_2
        Own(0xAB9E, 0x6083, 0x1A);                                         // !new_sprite_num
        cpu.At(0x7E15E9) = Slot;
        cpu.Sprite(0x14C8, Slot) = (byte)status;
        cpu.Sprite(0x9E, Slot) = (byte)actsLike;
        if (sa1) (cpu.Iram[0xB4], cpu.Iram[0xB5]) = (Slot, 0x32);             // the pack's pointer to $9E,x, set by its sprite loop

        var ran = new List<Entered>();
        void Note()                                                        // the instruction just run, if it is an entry's first
        {
            if (!marks.TryGetValue(cpu.RecentPcs.LastOrDefault() & 0x7FFFFF, out string? what)) return;
            var g = cpu.Registers;
            ran.Add(new(what, g.A & 0xFF, g.X));
            if (what == "MAIN") Assert.Equal((0x30, 0x01), (g.P & 0x30, g.DBR));
        }
        cpu.EachStep = Note;
        int sp = cpu.Registers.SP;
        cpu.CallNear(Dispatch, 200_000);
        Note();                                                            // status 07's code is the last RTS itself
        Assert.Equal(sp, cpu.Registers.SP);
        return (ran, cpu.Sprite(0x14C8, Slot));
    }

    /// <summary>Where SMW's dispatch goes for a status: its table after the JSL at $018133, but for 08,
    /// which jumps to $0185C3 (the driver's hook; SMW's own goes on at $0185C8).</summary>
    private static int SmwsCode(Rom rom, int status) => status == 0x08 ? 0x0185C8 : 0x010000 | rom.ReadValue(0x018137 + 2 * status, 2);

    private Rom Build(string name, string source, bool sa1)
    {
        var pack = BuiltinPatches.Sa1;
        var (status, rom) = SpriteInsertTests.Build(Path.Combine(dir, name), source, more: (d, _, _) =>
        {
            if (sa1) d.BuiltinPatches.Add(new() { Id = pack.Id, Version = pack.Version, Sha256 = pack.Sha256 });
        });
        Assert.True(rom is not null, status);
        Assert.Equal(sa1, rom!.Map is Sa1Map);
        return rom;
    }

    /// <summary>Every shared routine we ship assembles on an SA-1 ROM, where table addresses are longer
    /// and a branch that just reaches on LoROM may not.</summary>
    [AsarRomFact]
    public void every_builtin_routine_assembles_on_sa1()
    {
        var rom = Rom.Load(ReferenceRoms.Sa1LevelSave);
        Assert.IsType<Sa1Map>(rom.Map);
        var files = SpriteInsert.BuiltinRoutines();
        var at = SpriteInsert.AssembleRoutines(rom, files, out string? error);
        Assert.True(error is null, error);
        Assert.Equal(files.Count, at.Count);
    }
}
