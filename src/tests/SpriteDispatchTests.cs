using PipeDream.Ui.Tests;
using Xunit;

namespace PipeDream.Tests;

/// <summary>The bundled sprite dispatch patch against the game's own chain of comparisons at $03A118, for all
/// 256 sprite numbers.</summary>
public class SpriteDispatchTests
{
    private const int Start = 0x03A118, Bowser = 0x03A259;

    [AsarRomFact]
    public void every_number_reaches_its_routine_on_lorom() => SameRoutines(ReferenceRoms.Vanilla);

    [AsarRomFact]
    public void every_number_reaches_its_routine_on_sa1() => SameRoutines(ReferenceRoms.Sa1LevelSave);

    private static void SameRoutines(string path)
    {
        var (original, patched) = (Rom.Load(path), Patched(path));
        Assert.Equal(path == ReferenceRoms.Sa1LevelSave, original.Map is Sa1Map);
        // Every routine the chain calls (JSR, then PLB : RTL) returns at once; Bowser's, at its end, pulls the bank itself.
        foreach (int at in Enumerable.Range(Start, Bowser - Start - 4).Where(a => original.ReadByte(a) == 0x20 && original.ReadValue(a + 3, 2) == 0x6BAB).ToList())
            foreach (var rom in new[] { original, patched }) rom.Data[rom.FileOffset(0x030000 | original.ReadValue(at + 1, 2))] = 0x60;
        foreach (var rom in new[] { original, patched }) (rom.Data[rom.FileOffset(Bowser)], rom.Data[rom.FileOffset(Bowser + 1)]) = (0xAB, 0x6B);

        var routines = new HashSet<int>();
        for (int number = 0; number < 0x100; number++)
            foreach (int slot in new[] { 0, 7 })
            {
                var (was, steps) = Dispatch(original, number, slot);
                var (now, fewer) = Dispatch(patched, number, slot);
                Assert.Equal((number, was), (number, now));
                Assert.Equal((slot, 0x01), (now.X, now.Dbr));
                if (number is >= 0xA0 and <= 0xC8) Assert.InRange(fewer, 1, 22);
                routines.Add(was.Routine);
            }
        Assert.Equal(35, routines.Count);                             // 36 sprites, of which two pairs share one, and Bowser
    }

    private static ((int Routine, int X, int Dbr, int Sp) End, int Steps) Dispatch(Rom rom, int number, int slot)
    {
        var cpu = new Cpu65816(rom);
        cpu.RunAsSa1Cpu();
        cpu.Sprite(0x9E, slot) = (byte)number;
        if (rom.Map is Sa1Map) (cpu.Iram[0xB4], cpu.Iram[0xB5]) = ((byte)slot, 0x32);   // the pack's pointer to $9E,x, set by its sprite loop
        int steps = 0;
        cpu.EachStep = () => steps++;
        cpu.PresetDbr(0x01);
        cpu.PresetP(0x30);
        cpu.PresetRegs(0, slot, 0);
        cpu.CallLong(Start, 200);
        int routine = cpu.RecentPcs.Select(pc => pc & 0x7FFFFF).FirstOrDefault(pc => pc is < Start or >= Bowser);
        return ((routine, cpu.Registers.X, cpu.Registers.DBR, cpu.Registers.SP), steps);
    }

    /// <summary>A and Y differ when a routine starts, so each also runs from random RAM: it must leave the same behind.</summary>
    [AsarRomFact]
    public void the_routines_do_as_they_did()
    {
        var (original, patched) = (Rom.Load(ReferenceRoms.Vanilla), Patched(ReferenceRoms.Vanilla));
        int ran = 0;
        for (int number = 0; number < 0x100; number++)
        {
            var (was, now) = (Run(original, number), Run(patched, number));
            Assert.Equal((number, was is null), (number, now is null));
            if (was is null || now is null) continue;                  // random RAM sent it astray, in both
            ran++;
            var (a, b) = (was.Registers, now.Registers);
            Assert.Equal((number, a.A, a.X, a.P, a.SP, a.DBR), (number, b.A, b.X, b.P, b.SP, b.DBR));
            foreach (var cpu in new[] { was, now }) Array.Clear(cpu.Ram7E, 0x100, a.SP - 0xFF);   // what it pushed and pulled for itself
            Assert.True(was.Ram7E.AsSpan().SequenceEqual(now.Ram7E) && was.Ram7F.AsSpan().SequenceEqual(now.Ram7F), $"sprite {number:X2} left other RAM");
        }
        Assert.True(ran > 200, $"only {ran} came back");
    }

    private static Cpu65816? Run(Rom rom, int number)
    {
        var random = new Random(number);
        var cpu = new Cpu65816(rom);
        random.NextBytes(cpu.Ram7E);
        random.NextBytes(cpu.Ram7F);
        int slot = number % 12;
        cpu.Ram7E[0x9E + slot] = (byte)number;
        cpu.PresetDbr(0x01);
        cpu.PresetCallerFrames(3);
        cpu.PresetP(0x30);
        cpu.PresetRegs(random.Next(0x10000), slot, random.Next(0x100));
        try { cpu.CallLong(Start, 100_000, anyBank: true); return cpu; }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException) { return null; }
    }

    /// <summary>It and the collision patch go in beside each other in either order, and it refuses code that is not the game's.</summary>
    [AsarRomFact]
    public void it_goes_in_beside_the_collision_patch_but_not_over_other_code()
    {
        foreach (string path in new[] { ReferenceRoms.Vanilla, ReferenceRoms.Sa1LevelSave })
        {
            foreach (string[] order in new string[][] { ["sprite-dispatch.asm", "sprite-collision.asm"], ["sprite-collision.asm", "sprite-dispatch.asm"] })
            {
                var rom = Rom.Load(path);
                foreach (string name in order) Assert.Empty(Apply(rom, name).Errors);
                Assert.Contains(Apply(rom, "sprite-dispatch.asm").Errors, e => e.Contains("Unexpected"));
            }
        }
    }

    [AsarRomFact]
    public void it_builds_with_custom_sprites_on_lorom() => Builds(sa1: false);

    [Sa1BuildFact]
    public void it_builds_with_custom_sprites_on_sa1() => Builds(sa1: true);

    private static void Builds(bool sa1)
    {
        string dir = Directory.CreateTempSubdirectory("pddispatch-").FullName;
        try
        {
            if (sa1) Assert.True(TestConfigDir.SeedSa1());
            var pack = BuiltinPatches.Sa1;
            var (status, rom) = SpriteInsertTests.Build(dir, more: (d, _, _) =>
            {
                if (sa1) d.BuiltinPatches.Add(new() { Id = pack.Id, Version = pack.Version, Sha256 = pack.Sha256 });
                foreach (string name in new[] { "sprite-collision.asm", "sprite-dispatch.asm" })
                    d.Patches.Add(new() { Name = name, Source = BundledPatch.All.Single(p => p.Name == name).Source });
            });
            Assert.True(rom is not null, status);
            Assert.DoesNotContain("which patch", status);                                // over the pack on purpose, never each other
            Assert.Equal(sa1, rom!.Map is Sa1Map);
            rom.Data[rom.FileOffset(0x039517)] = 0x60;                                  // Rex's routine, which returns at once
            var (end, steps) = Dispatch(rom, 0xAB, 3);
            Assert.Equal(0x039517, end.Routine);
            Assert.InRange(steps, 1, 22);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static Rom Patched(string path)
    {
        var rom = Rom.Load(path);
        Assert.Empty(Apply(rom, "sprite-dispatch.asm").Errors);
        return rom;
    }

    private static PatchInsert.Result Apply(Rom rom, string name)
        => PatchInsert.Apply(rom, new() { Name = name, Source = BundledPatch.All.Single(p => p.Name == name).Source });
}
