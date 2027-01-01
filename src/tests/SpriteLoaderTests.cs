using PipeDream.Ui.Tests;
using Xunit;

namespace PipeDream.Tests;

/// <summary>
/// The level's sprite loader and the shooters and generators it starts, with the driver in
/// (reference/PIXI_PORT.md, phase 2): SMW's own code at each hook run in <see cref="Cpu65816"/>.
/// </summary>
public class SpriteLoaderTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("pdloader-").FullName;
    public void Dispose() { try { Directory.Delete(dir, recursive: true); } catch { } }

    private const int ShooterLoop = 0x02B387;
    private static readonly int[] Shooters = [0xC0, 0xC7, 0xCF];

    // ---- The shooter loop ----

    [AsarRomFact]
    public void shooters_run_as_smws_loop_runs_them_on_lorom() => ShootersRun(sa1: false);

    [Sa1BuildFact]
    public void shooters_run_as_smws_loop_runs_them_on_sa1() => ShootersRun(sa1: true);

    /// <summary>SMW's Bullet Bill (1) and Torpedo Ted (2) shooters leave what the same ROM without the
    /// driver leaves: the timer, the shot and its sound. A custom one runs its MAIN every frame, its
    /// timer counted down every other frame.</summary>
    private void ShootersRun(bool sa1)
    {
        var rom = Build(sa1);
        var stock = Rom.Load(sa1 ? ReferenceRoms.Sa1LevelSave : ReferenceRoms.Vanilla);
        foreach (int timer in (int[])[0, 1, 9])
            foreach (int frame in (int[])[6, 7])
            {
                foreach (int kind in (int[])[1, 2])
                {
                    var (want, _) = RunShooter(stock, kind, timer, frame);
                    var (got, mains) = RunShooter(rom, kind, timer, frame);
                    Assert.Empty(mains);
                    Assert.Equal($"{kind} {timer} {frame}: {Left(want)}", $"{kind} {timer} {frame}: {Left(got)}");
                    Assert.Equal(timer - (timer == 0 ? 0 : frame & 1) == 0, Left(got).Contains("sprite"));   // on screen: it fires when due
                }
                var (cpu, ran) = RunShooter(rom, 0xC0, timer, frame);
                Assert.Equal([0xC0], ran);
                Assert.Equal(timer == 0 ? 0 : timer - (frame & 1), cpu.At(0x7E17AB + 2));
            }
    }

    /// <summary>The loop once, with shooter <paramref name="value"/> ($1783) in slot 2, on screen and
    /// away from the player; and the custom shooters whose MAIN ran.</summary>
    private static (Cpu65816 Cpu, List<int> Mains) RunShooter(Rom rom, int value, int timer, int frame)
    {
        var cpu = new Cpu65816(rom);
        cpu.RunAsSa1Cpu();
        cpu.At(0x7E0013) = (byte)frame;
        cpu.At(0x7E0094) = 0x10;
        cpu.At(0x7E1783 + 2) = (byte)value;
        cpu.At(0x7E178B + 2) = 0x60;
        cpu.At(0x7E179B + 2) = 0x80;
        cpu.At(0x7E17AB + 2) = (byte)timer;
        return (cpu, Mains(rom, cpu, ShooterLoop, Shooters));
    }

    /// <summary>What a shooter left: its timer, the sound, and the sprites.</summary>
    private static string Left(Cpu65816 cpu)
        => $"timer {cpu.At(0x7E17AB + 2)} sound {cpu.At(0x7E1DFC)}" + string.Concat(Enumerable.Range(0, cpu.SpriteSlots)
            .Where(i => cpu.Sprite(0x14C8, i) != 0)
            .Select(i => $", sprite {cpu.Sprite(0x9E, i):X2} at {cpu.Sprite(0xE4, i):X2} {cpu.Sprite(0xD8, i):X2}"));

    // ---- Shared ----

    /// <summary>Call <paramref name="entry"/> as SMW does in bank 02, the stack coming back as it was;
    /// the numbers among <paramref name="numbers"/> whose MAIN ran, in order.</summary>
    private static List<int> Mains(Rom rom, Cpu65816 cpu, int entry, int[] numbers)
    {
        int table = rom.ReadValue(0x02FFEE, 3);
        var marks = rom.ReadValue(0x02FFE2, 4) == 0x44535453                         // "STSD": the driver is in
            ? numbers.ToDictionary(n => rom.ReadValue(table + n * 0x10 + 11, 3) & 0x7FFFFF) : [];
        var ran = new List<int>();
        cpu.EachStep = () => { if (marks.TryGetValue(cpu.RecentPcs.LastOrDefault() & 0x7FFFFF, out int n)) ran.Add(n); };
        cpu.PresetDbr(0x02);
        cpu.PresetP(0x30);
        int sp = cpu.Registers.SP;
        cpu.CallNear(entry, 200_000);
        Assert.Equal(sp, cpu.Registers.SP);
        cpu.EachStep = null;
        return ran;
    }

    private static void AddSprites(ProjectFile d)
    {
        foreach (int n in Shooters) Add(d, "shooter", n);
    }

    /// <summary>A custom sprite of its own in slot <paramref name="n"/>, with code that only returns.</summary>
    private static void Add(ProjectFile d, string kind, int n, int extraBytes = 0, int extraBytesSet = 0)
    {
        var config = new PixiConfig { Type = kind == "sprite" ? 1 : 2, ActLike = 0x36, AsmFile = $"s{n:X2}.asm", ExtraBytes = extraBytes, ExtraBytesSet = extraBytesSet };
        d.Sprites[$"s{n:X2}"] = new() { Kind = kind, Config = config.ToJson(), Source = "print \"INIT \",pc\n    NOP\n    RTL\nprint \"MAIN \",pc\n    NOP\n    RTL\n" };
        d.SpriteSlots[$"{n:X2}"] = $"s{n:X2}";
    }

    private Rom Build(bool sa1)
    {
        var pack = BuiltinPatches.Sa1;
        if (sa1) Assert.True(TestConfigDir.SeedSa1());
        var (status, rom) = SpriteInsertTests.Build(dir, more: (d, _, _) =>
        {
            AddSprites(d);
            if (sa1) d.BuiltinPatches.Add(new() { Id = pack.Id, Version = pack.Version, Sha256 = pack.Sha256 });
        });
        Assert.True(rom is not null, status);
        Assert.DoesNotContain("also writes", status);
        Assert.Equal(sa1, rom!.Map is Sa1Map);
        return rom;
    }
}
