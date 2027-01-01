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

    private const int ShooterLoop = 0x02B387, GeneratorRun = 0x02AFFE;
    private static readonly int[] Shooters = [0xC0, 0xC7, 0xCF], Generators = [0xD0, 0xD7, 0xDF];

    /// <summary>Custom sprites 20-24 by their extra byte count with extra bits 2; 12 less it with 3.</summary>
    private static readonly int[] ExtraBytes = [0, 1, 4, 5, 12];

    /// <summary>Custom sprites whose $190F bit 6 is set and clear, where SMW's for the number is the opposite.</summary>
    private const int Spared = 0x26, Coined = 0x29;

    /// <summary>One whose INIT spawns the custom sprite numbered at $0F5E, a tweak of SMW's Goomba without code,
    /// and a number with no sprite.</summary>
    private const int Spawner = 0x30, Tweaked = 0x31, Empty = 0x32;

    /// <summary>Custom sprites that print only one of the two.</summary>
    private const int OnlyInit = 0x33, OnlyMain = 0x34;

    // ---- The record after a spawn ----

    /// <summary>A record's column, and where the camera puts the loader: screen 3, column 2.</summary>
    private const int Column = 0x23, Camera = 0x0200, GoalTape = 0x7B, Goomba = 0x0F;

    [AsarRomFact]
    public void the_record_after_a_spawn_is_read_where_it_starts_on_lorom() => RecordsAfterSpawns(Build(sa1: false));

    [Sa1BuildFact]
    public void the_record_after_a_spawn_is_read_where_it_starts_on_sa1() => RecordsAfterSpawns(Build(sa1: true));

    /// <summary>The same on a base without Lunar Magic's loader: the driver straight onto SMW.</summary>
    [AsarRomFact]
    public void the_record_after_a_spawn_is_read_where_it_starts_on_smws_loader() => RecordsAfterSpawns(SmwsLoader(sa1: false));

    /// <summary>
    /// A spawned record with extra bytes, then a Goomba in the same column: both spawn, under their own
    /// numbers and record indexes, and nothing else does. The extra bytes are shaped as records of that
    /// column, so reading from among them spawns something. Records of another column come first, as many
    /// as put the spawned one on each side of Y = $80, where Lunar Magic's step rebases $CE.
    /// </summary>
    private static void RecordsAfterSpawns(Rom rom)
    {
        bool lm = rom.ReadByte(0x02A830) == 0x5C;
        foreach (bool vertical in (bool[])[false, true])
            foreach (int mode in lm ? (int[])[0x00, 0x80] : [0x00])              // $0BF4: $80 starts at LM's index of the screen
                foreach (bool levelLoad in (bool[])[false, true])
                    foreach (int before in levelLoad ? (int[])[0, 41] : [0, .. Enumerable.Range(36, 8)])
                    {
                        void Holds(params (int Number, int Extra)[] spawned)
                        {
                            var list = spawned.Append((Number: Goomba, Extra: 0)).ToList();
                            string at = $"vertical {vertical} mode {mode:X2} level load {levelLoad} after {before}: ";
                            var want = list.Select((s, i) => $"{s.Number:X2} #{before + i}").Order();
                            var (cpu, _) = Load(rom, list, before, vertical, mode, levelLoad);
                            Assert.Equal(at + string.Join(", ", want), at + string.Join(", ", Spawned(cpu).Order()));
                        }
                        for (int i = 0; i < ExtraBytes.Length; i++) { Holds((0x20 + i, 2)); Holds((0x20 + i, 3)); }
                        foreach (int shooter in Shooters) { Holds((shooter, 2)); Holds((shooter, 3)); }
                        Holds((0xC9, 0));                                      // SMW's own, no extra bytes
                        Holds((0x0D, 0));
                        Holds((0x24, 2), (0xC7, 2), (0x21, 2), (0x23, 2));
                    }
        // The goal tape's record: Lunar Magic's work for it ($01839C) still runs, then the next record.
        var (goal, ranTape) = Load(rom, [(GoalTape, 0), (Goomba, 0)], 0, vertical: false, mode: 0, levelLoad: false);
        Assert.Equal(["0F #1", "7B #0"], Spawned(goal).Order());
        Assert.Equal(lm, ranTape);
    }

    [AsarRomFact]
    public void without_extra_bytes_the_loaders_own_step_stays_on_lorom() => PlainRecords(sa1: false);

    [Sa1BuildFact]
    public void without_extra_bytes_the_loaders_own_step_stays_on_sa1() => PlainRecords(sa1: true);

    /// <summary>When no sprite takes extra bytes the driver leaves the loader's step between records as it was,
    /// and custom sprites, shooters and SMW's own still load, past any number of records.</summary>
    private void PlainRecords(bool sa1)
    {
        // Install the custom driver alone. A full project now always has long vanilla records.
        var p = Project.Create(dir, TestRom.RealRomPath);
        var rom = Rom.Load(p.BaseRomPath);
        if (sa1)
        {
            var (errors, _) = new Sa1Target(ReferenceRoms.Sa1Pack).Install(rom, p.Data.BaseRom.PrepVersion);
            Assert.Empty(errors);
        }
        Add(p.Data, "sprite", 0x20);
        Add(p.Data, "shooter", 0xC7);
        var driver = SpriteInsert.Insert(rom, p.Data);
        Assert.True(driver.Ok, string.Join("; ", driver.Errors));
        Assert.Equal(0x5C, rom.ReadByte(0x02A846));
        Assert.Equal(0xC8C8E8, rom.ReadValue(rom.ReadValue(0x02A847, 3), 3));         // Lunar Magic's INX : INY : INY
        foreach (bool vertical in (bool[])[false, true])
            foreach (bool levelLoad in (bool[])[false, true])
                foreach (int before in (int[])[0, 41, 42, 43, 84])
                {
                    var (cpu, _) = Load(rom, [(0x20, 2), (0x0D, 0), (0x20, 3), (0xC7, 2), (Goomba, 0)], before, vertical, mode: 0, levelLoad);
                    Assert.Equal(new[] { $"20 #{before}", $"0D #{before + 1}", $"20 #{before + 2}", $"C7 #{before + 3}", $"0F #{before + 4}" }.Order(), Spawned(cpu).Order());
                }
    }

    [AsarRomFact]
    public void long_and_plain_records_are_passed_in_any_order_on_lorom() => PassedRecords(Build(sa1: false));

    [Sa1BuildFact]
    public void long_and_plain_records_are_passed_in_any_order_on_sa1() => PassedRecords(Build(sa1: true));

    /// <summary>Records of other columns, some with extra bytes, before the one that spawns.</summary>
    private static void PassedRecords(Rom rom)
    {
        Assert.NotEqual(0xC8C8E8, rom.ReadValue(rom.ReadValue(0x02A847, 3), 3));
        foreach (var passed in new (int, int)[][] { [(0x24, 2)], [(0x24, 2), (Goomba, 0)], [(Goomba, 0), (0x21, 3), (0x0D, 0), (0x23, 2)], [(0x20, 2), (0x24, 2), (Goomba, 1)] })
            foreach (bool vertical in (bool[])[false, true])
                foreach (int before in Enumerable.Range(1, 40))
                {
                    var (cpu, _) = Load(rom, [(0x22, 2), (Goomba, 0)], before, vertical, mode: 0, levelLoad: false, passed: passed);
                    Assert.Equal([$"0F #{before + 1}", $"22 #{before}"], Spawned(cpu).Order());
                }
    }

    /// <summary>Every sprite and shooter a load left: its number and the index of its record.</summary>
    private static List<string> Spawned(Cpu65816 cpu)
    {
        var all = new List<string>();
        for (int i = 0; i < cpu.SpriteSlots; i++)
            if (cpu.Sprite(0x14C8, i) != 0)
                all.Add($"{((Own(cpu, 0xAB10, 0x6040, i) & 8) != 0 ? Own(cpu, 0xAB9E, 0x6083, i) : cpu.Sprite(0x9E, i)):X2} #{cpu.Sprite(0x161A, i)}");
        for (int i = 0; i < 8; i++)
            if (cpu.At(0x7E1783 + i) is > 0 and var v) all.Add($"{ShooterNumber(v):X2} #{cpu.At(0x7E17B3 + i)}");
        return all;
    }

    /// <summary>The number in a shooter's $1783: SMW's from C9 as 1, a custom one's from C0 as 81 (C1 with
    /// the extra bit).</summary>
    private static int ShooterNumber(int v) => v < 0x80 ? v + 0xC8 : (v & 0x3F) + 0xBF;

    /// <summary>
    /// The ROM's loader over <paramref name="before"/> records of another column (Goombas, or <paramref name="passed"/>
    /// over and over) and then
    /// <paramref name="list"/> in <see cref="Column"/>: one scrolling step ($02A7FC), or a level load's
    /// pass over every column round the screen ($02AC5C). Also whether the goal tape's $01839C ran.
    /// </summary>
    private static (Cpu65816 Cpu, bool Tape) Load(Rom rom, List<(int Number, int Extra)> list, int before, bool vertical, int mode, bool levelLoad,
                                                  Action<Cpu65816>? given = null, (int Number, int Extra)[]? passed = null)
    {
        passed ??= [(Goomba, 0)];
        var cpu = new Cpu65816(rom);
        cpu.RunAsSa1Cpu();
        var bytes = new List<byte> { 0 };                                      // the header
        void Record(int first, int column, int number, int extra)
        {
            bytes.AddRange([(byte)(first | extra << 2), (byte)column, (byte)number]);
            int length = rom.SpriteEntrySize(extra, number) - 3;
            for (int i = 0; i < length; i++) bytes.Add(i % 3 == 0 ? (byte)0x80 : i % 3 == 1 ? (byte)Column : (byte)0x0D);
        }
        // Another column of the same screen, or for a level load, which passes those too, of screen 1.
        for (int i = 0; i < before; i++) Record(0x50, levelLoad ? 0x01 : 0x03, passed[i % passed.Length].Number, passed[i % passed.Length].Extra);
        foreach (var (number, extra) in list) Record(0x80, Column, number, extra);
        for (int i = 0; i < 0x80; i++) bytes.Add(0xFF);
        bytes.CopyTo(cpu.Ram7F, 0x0100);
        cpu.At(0x7E00CE) = 0x00; cpu.At(0x7E00CF) = 0x01; cpu.At(0x7E00D0) = 0x7F;

        int axis = vertical ? 0x7E001C : 0x7E001A;
        cpu.At(axis + 1) = Camera >> 8;
        cpu.At(0x7E005B) = (byte)(vertical ? 1 : 0);
        cpu.At(0x7E0BF4) = (byte)mode;
        cpu.At(0x7E13D7) = 0xB0; cpu.At(0x7E13D8) = 0x01;
        given?.Invoke(cpu);
        cpu.PresetDbr(0x02);
        if (rom.ReadByte(0x02ACA4) == 0x22) cpu.CallLong(rom.ReadValue(0x02ACA5, 3), 400_000);   // LM's sprite init, as a level load runs it
        cpu.PresetP(0x30);
        cpu.At(0x7E0055) = 2;                                                  // scrolling right: the column at the camera + $120
        bool tape = false;
        cpu.EachStep = () => tape |= (cpu.RecentPcs.LastOrDefault() & 0x7FFFFF) == 0x01839C;
        if (list[0].Number != GoalTape) cpu.EachStep = null;
        cpu.CallNear(levelLoad ? 0x02AC5C : 0x02A7FC, 2_000_000);
        return (cpu, tape);
    }

    // ---- Vanilla behavior bits, with and without a custom sprite driver ----

    [AsarRomFact]
    public void vanilla_behaviors_load_on_lorom() => VanillaBehaviors(false);

    [Sa1BuildFact]
    public void vanilla_behaviors_load_on_sa1() => VanillaBehaviors(true);

    private void VanillaBehaviors(bool sa1)
    {
        var p = Project.Create(Path.Combine(dir, "vanilla"), ReferenceRoms.Vanilla);
        if (sa1)
        {
            Assert.True(TestConfigDir.SeedSa1());
            var pack = BuiltinPatches.Sa1;
            p.Data.BuiltinPatches.Add(new() { Id = pack.Id, Version = pack.Version, Sha256 = pack.Sha256 });
        }
        var (status, path) = RomBuilder.Build(p);
        Assert.True(path != null, status);
        Assert.DoesNotContain("vanilla sprite behaviors:", status);
        var plain = Rom.Load(path!);
        Assert.False(plain.HasPixiSpriteHook);
        if (sa1)
        {
            // The pack changes the list header, but every placement should
            // still have exactly the behavior shown in the editor.
            var editor = p.LoadBase();
            for (int level = 0; level < Rom.LevelCount; level++)
                Assert.Equal(SpriteData.Parse(editor, level).Sprites, SpriteData.Parse(plain, level).Sprites);
        }
        var custom = Build(sa1, d => Add(d, "sprite", 0x4C, extraBytes: 2, extraBytesSet: 3));
        Assert.Equal(5, custom.SpriteEntrySize(2, 0x4C));
        Assert.Equal(6, custom.SpriteEntrySize(3, 0x4C));
        CheckVariants(plain);
        CheckVariants(custom);
        foreach (var rom in new[] { plain, custom })
        foreach (int bit in new[] { 0, 1 })
        {
            foreach (bool vertical in new[] { false, true })
            {
                var (cpu, _) = Load(rom, [(0x3E, bit)], 0, vertical, 0, false);
                int slot = Assert.Single(Enumerable.Range(0, cpu.SpriteSlots), i => cpu.Sprite(0x14C8, i) != 0);
                Assert.Equal(bit << 2, Own(cpu, 0xAB10, 0x6040, slot));
                Assert.Equal(vertical ? 0 : 3, cpu.Sprite(0x14E0, slot));
                Assert.Equal(vertical ? 3 : 0, cpu.Sprite(0x14D4, slot));
                cpu.PresetDbr(1);
                cpu.PresetP(0x30);
                cpu.PresetX(slot);
                cpu.CallNear(0x01844E, 2000);
                Assert.Equal(bit, cpu.Sprite(0x151C, slot));
                Assert.Equal(bit == 0 ? 6 : 2, cpu.Sprite(0x15F6, slot));
            }
            // The test column is even. Memory 01 must still reserve slot 7 for a long rope.
            var (rope, _) = Load(rom, [(0x64, bit)], 0, false, 0, false, cpu => cpu.At(0x7E1692) = 1);
            Assert.Equal(0x64, rope.Sprite(0x9E, bit == 1 ? 7 : 5));
            var (group, _) = Load(rom, [(0xE0, bit)], 0, false, 0, false);
            var children = Enumerable.Range(0, group.SpriteSlots).Where(i => group.Sprite(0x14C8, i) != 0).ToList();
            Assert.Equal(3, children.Count);
            foreach (int slot in children)
            {
                Assert.Equal(0xA3, group.Sprite(0x9E, slot));
                Assert.Equal(bit << 2, Own(group, 0xAB10, 0x6040, slot));
            }
        }
    }

    // Put every variant on the same column, followed by another record. Exercise
    // the high byte of the SA-1 index and Lunar Magic's stream rebasing on LoROM.
    private static void CheckVariants(Rom rom)
    {
        foreach (int number in new[] { 0x4C, 0x83, 0x84, 0x9D, 0xBC })
        foreach (byte value in new byte[] { 0, 1, 2, 3 })
        foreach (bool vertical in new[] { false, true })
        {
            int extra = value & 1;
            int before = rom.Map is Sa1Map ? 86 : 42;
            Assert.Equal(4, rom.SpriteEntrySize(extra, number));
            var (cpu, _) = Load(rom, [(number, extra), (Goomba, 0)], before, vertical, 0, false,
                c => c.Ram7F[0x100 + 1 + before * 3 + 3] = value);
            int slot = Assert.Single(Enumerable.Range(0, cpu.SpriteSlots),
                i => cpu.Sprite(0x14C8, i) != 0 && cpu.Sprite(0x9E, i) == number);
            Assert.Contains($"0F #{before + 1}", Spawned(cpu));
            Assert.Equal(value, Own(cpu, 0xAB40, 0x6099, slot));
            cpu.PresetRegs(0, slot, 0);
            cpu.PresetP(0x30);
            cpu.PresetDbr(1);
            int init = number switch { 0x4C => 0x0183A4, 0x9D => 0x018564, 0xBC => 0x018314, _ => 0x01AD59 };
            cpu.CallNear(init, 10000);
            int expected = number == 0x4C ? new[] { 0x15, 0x0F, 0x00, 0x04 }[value] : value;
            Assert.Equal(expected, cpu.Sprite(number is 0x83 or 0x84 ? 0x151C : 0xC2, slot));
        }
    }

    // ---- The goal tape ----

    [AsarRomFact]
    public void a_placed_7b_is_the_goal_tape_on_lorom()
    {
        GoalTapes(Build(sa1: false));
        GoalTapes(SmwsLoader(sa1: false));
    }

    [Sa1BuildFact]
    public void a_placed_7b_is_the_goal_tape_on_sa1()
    {
        GoalTapes(Build(sa1: true));
        GoalTapes(SmwsLoader(sa1: true));
    }

    /// <summary>With a custom sprite in slot 7B, a placed 7B still runs SMW's INIT and MAIN, and passing it
    /// opens the exit its extra bits name ($141C, from $187B). SMW's own loader keeps those bits in the
    /// Y position, which a vertical level has none of.</summary>
    private static void GoalTapes(Rom rom)
    {
        bool lm = rom.ReadByte(0x02A830) == 0x5C;
        foreach (bool vertical in lm ? (bool[])[false, true] : [false])
            foreach (bool levelLoad in (bool[])[false, true])
                foreach (bool silver in (bool[])[false, true])
                    for (int extra = 0; extra < 4; extra++)
                    {
                        string at = $"lm {lm} vertical {vertical} level load {levelLoad} silver {silver} extra bits {extra}: ";
                        var (cpu, _) = Load(rom, [(GoalTape, extra), (Spared, 2)], 0, vertical, mode: 0, levelLoad,
                                            given: c => c.At(0x7E14AE) = (byte)(silver ? 1 : 0));
                        Assert.Equal(at + $"{Spared:X2} #1, 7B #0", at + string.Join(", ", Spawned(cpu).Order()));
                        int slot = Enumerable.Range(0, cpu.SpriteSlots).Single(i => cpu.Sprite(0x14C8, i) != 0 && cpu.Sprite(0x161A, i) == 0);
                        int high = cpu.Sprite(0x14D4, slot) & (vertical ? 0xFF : 0x01);
                        Assert.Equal(["SMW INIT"], Turn(rom, cpu, slot, GoalTape));
                        Assert.Equal((at, 0x08, GoalTape), (at, cpu.Sprite(0x14C8, slot), cpu.Sprite(0x9E, slot)));
                        Assert.Equal((at, extra, high), (at, cpu.Sprite(0x187B, slot) >> 2, cpu.Sprite(0x14D4, slot)));
                        Assert.Equal(["SMW MAIN"], Turn(rom, cpu, slot, GoalTape));
                    }
    }

    /// <summary>One sprite's turn in SMW's loop (the status dispatch, $018127): which of the custom INIT and
    /// MAIN of <paramref name="number"/> and SMW's for its $9E ran; "RTL" for an entry without code.</summary>
    private static List<string> Turn(Rom rom, Cpu65816 cpu, int slot, int number)
    {
        int entry = Entry(rom, cpu, number);
        var ran = new List<string>();
        cpu.EachStep = () =>
        {
            int pc = cpu.RecentPcs.LastOrDefault() & 0x7FFFFF;
            if (pc == 0x018021) ran.Add("RTL");
            else if (pc == (rom.ReadValue(entry + 8, 3) & 0x7FFFFF))
            {
                ran.Add("INIT");
                Assert.Equal((0x01, slot, 0x08), (cpu.Registers.A & 0xFF, cpu.Registers.X, cpu.Sprite(0x14C8, slot)));
            }
            else if (pc == (rom.ReadValue(entry + 11, 3) & 0x7FFFFF)) ran.Add("MAIN");
            else if (pc is 0x018179 or 0x0185C8)                                // SMW's JSL to jump by A, for each
            {
                ran.Add(pc == 0x018179 ? "SMW INIT" : "SMW MAIN");
                Assert.Equal(cpu.Sprite(0x9E, slot), cpu.Registers.A & 0xFF);
            }
        };
        cpu.At(0x7E15E9) = (byte)slot;
        // The pack's sprite loop points these at the slot's $9E, $D8 and $E4, and keeps its $9E in $87.
        if (rom.Map is Sa1Map)
        {
            foreach (var (pointer, table) in new[] { (0xB4, 0x3200), (0xCC, 0x3216), (0xEE, 0x322C) })
                (cpu.Iram[pointer], cpu.Iram[pointer + 1]) = ((byte)(table + slot), (byte)(table >> 8));
            cpu.Iram[0x87] = cpu.Sprite(0x9E, slot);
        }
        cpu.PresetDbr(0x01);
        cpu.PresetP(0x30);
        cpu.PresetRegs(0, slot, 0);
        int sp = cpu.Registers.SP;
        cpu.CallNear(0x018127, 200_000);
        Assert.Equal(sp, cpu.Registers.SP);
        cpu.EachStep = null;
        return ran;
    }

    /// <summary>A number's entry in the driver's table, in the level at $010B: 105 has its own B0-BF, after the
    /// global 100.</summary>
    private static int Entry(Rom rom, Cpu65816 cpu, int number)
        => rom.ReadValue(0x02FFEE, 3) + 0x10 * (cpu.At(0x7E010B) == 0x05 && number is >= 0xB0 and <= 0xBF ? 0x100 + number - 0xB0 : number);

    // ---- Sprites spawned by sprites ----

    [AsarRomFact]
    public void a_spawned_sprite_gets_its_tables_before_its_init_on_lorom() => SpawnedSprites(Build(sa1: false));

    [Sa1BuildFact]
    public void a_spawned_sprite_gets_its_tables_before_its_init_on_sa1() => SpawnedSprites(Build(sa1: true));

    /// <summary>A child %SpawnSprite() made, and one whose spawner set only its number and the custom bit: each
    /// has its own tables when its INIT runs, and a tweak-only one is SMW's from there on. A number the
    /// project has no sprite for does nothing, as before.</summary>
    private static void SpawnedSprites(Rom rom)
    {
        void Holds(int number, int level, bool routine, string init, string main)
        {
            var cpu = new Cpu65816(rom);
            cpu.RunAsSa1Cpu();
            cpu.At(0x7E010B) = (byte)level; cpu.At(0x7E010C) = (byte)(level >> 8);
            cpu.At(0x7E0F5E) = (byte)number;
            int slot = cpu.SpriteSlots - 1, had = 0x36;
            string at = $"{number:X2} level {level:X3} {(routine ? "%SpawnSprite()" : "by hand")}: ";
            if (routine)
            {
                Own(cpu, 0xAB10, 0x6040, 3) = 0x08;
                Own(cpu, 0xAB9E, 0x6083, 3) = Spawner;
                cpu.Sprite(0x14C8, 3) = 0x01;
                Assert.Equal(["INIT"], Turn(rom, cpu, 3, Spawner));
            }
            else
            {
                cpu.Sprite(0x14C8, slot) = 0x01;
                cpu.Sprite(0x9E, slot) = (byte)had;
                Own(cpu, 0xAB9E, 0x6083, slot) = (byte)number;
            }
            Own(cpu, 0xAB10, 0x6040, slot) = 0x0C;                                         // custom, with the extra bit
            Own(cpu, 0xAB40, 0x6099, slot) = 0x5A;
            string ran = string.Join(" ", Turn(rom, cpu, slot, number));
            Assert.Equal(at + init, at + ran);

            bool empty = init == "RTL", smws = init == "SMW INIT";
            int entry = Entry(rom, cpu, number);
            var tables = new[] { 0x9E, 0x1656, 0x1662, 0x166E, 0x167A, 0x1686, 0x190F }.Select(t => (int)cpu.Sprite(t, slot))
                .Append(Own(cpu, 0xAB28, 0x6057, slot)).Append(Own(cpu, 0xAB34, 0x606D, slot));
            var want = new[] { 1, 2, 3, 4, 5, 6, 7, 14, 15 }.Select(i => (int)rom.ReadByte(entry + i));
            if (empty && !routine) want = [had, 0, 0, 0, 0, 0, 0, 0, 0];
            Assert.Equal(at + string.Join(" ", want), at + string.Join(" ", tables));
            Assert.Equal((at, smws ? 0x04 : 0x0C, 0x5A, 0x08),
                         (at, Own(cpu, 0xAB10, 0x6040, slot), Own(cpu, 0xAB40, 0x6099, slot), cpu.Sprite(0x14C8, slot)));
            if (rom.Map is Sa1Map) Assert.Equal((at, cpu.Sprite(0x9E, slot)), (at, cpu.Iram[0x87]));
            Assert.Equal(at + main, at + string.Join(" ", Turn(rom, cpu, slot, number)));
        }
        foreach (bool routine in (bool[])[true, false])
            foreach (int number in (int[])[Empty, 0xFF])
                Holds(number, 0x105, routine, "RTL", "RTL");
        foreach (bool routine in (bool[])[true, false])
        {
            Holds(Tweaked, 0x105, routine, "SMW INIT", "SMW MAIN");
            Holds(Spared, 0x105, routine, "INIT", "MAIN");
            Holds(OnlyInit, 0x105, routine, "INIT", "RTL");
            Holds(OnlyMain, 0x105, routine, "RTL", "MAIN");
            Holds(GoalTape, 0x105, routine, "INIT", "MAIN");                                 // spawned, 7B is the project's
            Holds(0xB0, 0x105, routine, "INIT", "MAIN");                                     // 105's own, then the global one
            Holds(0xB0, 0x106, routine, "INIT", "MAIN");
        }
    }

    // ---- The silver P-switch ----

    [AsarRomFact]
    public void a_silver_switch_reads_a_custom_records_own_byte_on_lorom()
    {
        SilverSwitch(Build(sa1: false));
        SilverSwitch(SmwsLoader(sa1: false));
    }

    [Sa1BuildFact]
    public void a_silver_switch_reads_a_custom_records_own_byte_on_sa1()
    {
        SilverSwitch(Build(sa1: true));
        SilverSwitch(SmwsLoader(sa1: true));
    }

    /// <summary>With the switch running, a record is SMW's silver coin unless bit 6 of its $190F byte is set:
    /// a custom one's own byte (a level's own sprite's in its level), SMW's table's for the rest.</summary>
    private static void SilverSwitch(Rom rom)
    {
        foreach (bool levelLoad in (bool[])[false, true])
        {
            void Holds(int level, int number, int extra, bool coin)
            {
                var (cpu, _) = Load(rom, [(number, extra), (Spared, 2)], 0, vertical: false, mode: 0, levelLoad, given: c =>
                {
                    c.At(0x7E14AE) = 0x40;
                    c.At(0x7E010B) = (byte)level; c.At(0x7E010C) = (byte)(level >> 8);
                });
                string at = $"level {level:X3} {number:X2} extra bits {extra} level load {levelLoad}: ";
                int slot = Enumerable.Range(0, cpu.SpriteSlots).Single(i => cpu.Sprite(0x14C8, i) != 0 && cpu.Sprite(0x161A, i) == 0);
                bool custom = extra >= 2 && !coin;
                string want = coin ? "21 status 08 palette 2 extra bits 0" : $"{(custom ? 0x36 : number):X2} status 01 extra bits {extra << 2}";
                Assert.Equal(at + want, at + $"{cpu.Sprite(0x9E, slot):X2} status {cpu.Sprite(0x14C8, slot):X2}"
                    + (coin ? $" palette {cpu.Sprite(0x15F6, slot) & 0x0E}" : "") + $" extra bits {Own(cpu, 0xAB10, 0x6040, slot)}");
                if (custom) Assert.Equal((at, number, 0x80), (at, Own(cpu, 0xAB9E, 0x6083, slot), Own(cpu, 0xAB40, 0x6099, slot)));
                Assert.Contains($"{Spared:X2} #1", Spawned(cpu));                          // and the list goes on
            }
            foreach (int extra in (int[])[2, 3])
            {
                Assert.Equal((0, 0x40), (rom.ReadByte(0x07F659 + Spared) & 0x40, rom.ReadByte(0x07F659 + Coined) & 0x40));   // SMW's say the opposite
                Holds(0x105, Spared, extra, coin: false);
                Holds(0x105, Coined, extra, coin: true);
                Holds(0x105, 0xB0, extra, coin: false);                                     // 105's own B0, then the global one
                Holds(0x106, 0xB0, extra, coin: true);
            }
            foreach (int number in (int[])[0x00, Goomba, 0x1E, Spared, Coined, 0x35, 0x5F, 0xB0, 0xC8])
                foreach (int extra in (int[])[0, 1])
                    Holds(0x105, number, extra, coin: (rom.ReadByte(0x07F659 + number) & 0x40) == 0);
        }
    }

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
                var (cpu, ran) = RunShooter(rom, 0x81, timer, frame);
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

    // ---- What a shooter's and a generator's MAIN reads ----

    [AsarRomFact]
    public void shooters_and_generators_keep_their_extra_bit_and_number_on_lorom() => NumbersKept(Build(sa1: false));

    [Sa1BuildFact]
    public void shooters_and_generators_keep_their_extra_bit_and_number_on_sa1() => NumbersKept(Build(sa1: true));

    /// <summary>Placed through the loader: $1783 and $18B9 get bit 7, the extra bit in bit 6 and the number
    /// from 1, and the MAIN that then runs is that number's. SMW's own stay SMW's.</summary>
    private static void NumbersKept(Rom rom)
    {
        foreach (int number in Shooters.Concat(Generators))
            foreach (int extra in (int[])[2, 3])
            {
                bool shooter = number < 0xD0;
                var (cpu, _) = Load(rom, [(number, extra)], 0, vertical: false, mode: 0, levelLoad: false);
                int kept = shooter ? Enumerable.Range(0, 8).Max(i => cpu.At(0x7E1783 + i)) : cpu.At(0x7E18B9);
                int want = (extra == 3 ? 0xC0 : 0x80) | number - (shooter ? 0xBF : 0xCF);
                Assert.Equal($"{number:X2} extra bits {extra}: {want:X2}", $"{number:X2} extra bits {extra}: {kept:X2}");
                Assert.Equal([number], Mains(rom, cpu, shooter ? ShooterLoop : GeneratorRun, [.. Shooters, .. Generators]));
            }
        foreach (var (number, at, want) in new[] { (0xC9, 0x7E1783 + 7, 1), (0xCA, 0x7E1783 + 7, 2), (0xCB, 0x7E18B9, 1), (0xD9, 0x7E18B9, 0x0F) })
            Assert.Equal(want, Load(rom, [(number, 0)], 0, vertical: false, mode: 0, levelLoad: false).Cpu.At(at));
    }

    // ---- Shared ----

    /// <summary>A byte of the driver's own per-slot tables (defines.asm), by its LoROM $7F or SA-1 address.</summary>
    private static ref byte Own(Cpu65816 cpu, int lorom, int onSa1, int slot)
        => ref cpu.Bwram.Length > 0 ? ref cpu.Bus(0, onSa1 + slot) : ref cpu.Ram7F[lorom + slot];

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
        for (int i = 0; i < ExtraBytes.Length; i++) Add(d, "sprite", 0x20 + i, ExtraBytes[i], 12 - ExtraBytes[i]);
        foreach (int n in Shooters) Add(d, "shooter", n, extraBytes: n & 7, extraBytesSet: 2);
        foreach (int n in Generators) Add(d, "generator", n, extraBytes: 1);
        Add(d, "sprite", Spared, extraBytes: 1, extraBytesSet: 1, p190F: 0x40);
        Add(d, "sprite", Coined, extraBytes: 1, extraBytesSet: 1);
        Add(d, "sprite", GoalTape, extraBytes: 2, extraBytesSet: 5);
        Add(d, "sprite", 0xB0);
        Add(d, "sprite", 0xB0, p190F: 0x40, level: "105:");
        Add(d, "sprite", OnlyInit);
        d.Sprites[$"s{OnlyInit:X2}"].Source = "print \"INIT \",pc\n    NOP\n    RTL\n";
        Add(d, "sprite", OnlyMain);
        d.Sprites[$"s{OnlyMain:X2}"].Source = "print \"MAIN \",pc\n    NOP\n    RTL\n";
        Add(d, "sprite", Spawner);
        d.Sprites[$"s{Spawner:X2}"].Source = "print \"INIT \",pc\n    NOP\n    PHB : PHK : PLB\n    LDA $0F5E|!addr\n    SEC\n    %SpawnSprite()\n    PLB\n    RTL\nprint \"MAIN \",pc\n    RTL\n";
        d.Sprites[$"s{Tweaked:X2}"] = new() { Config = new PixiConfig { Type = 0, ActLike = Goomba, Tweak = [1, 2, 3, 4, 5, 6], Prop1 = 7, Prop2 = 8 }.ToJson() };
        d.SpriteSlots[$"{Tweaked:X2}"] = $"s{Tweaked:X2}";
    }

    /// <summary>A custom sprite of its own in slot <paramref name="n"/> (of a level: "105:"), with code that
    /// only returns.</summary>
    private static void Add(ProjectFile d, string kind, int n, int extraBytes = 0, int extraBytesSet = 0, byte p190F = 0, string level = "")
    {
        var config = new PixiConfig { Type = kind == "sprite" ? 1 : 2, ActLike = 0x36, AsmFile = $"s{n:X2}.asm", ExtraBytes = extraBytes, ExtraBytesSet = extraBytesSet };
        config.Tweak[5] = p190F;
        string slot = $"{level}{n:X2}", name = "s" + slot.Replace(':', '_');
        d.Sprites[name] = new() { Kind = kind, Config = config.ToJson(), Source = "print \"INIT \",pc\n    NOP\n    RTL\nprint \"MAIN \",pc\n    NOP\n    RTL\n" };
        d.SpriteSlots[slot] = name;
    }

    /// <summary>The driver straight onto SMW, or onto SMW with the SA-1 Pack: no Lunar Magic loader.</summary>
    private static Rom SmwsLoader(bool sa1)
    {
        var rom = Rom.Load(TestRom.RealRomPath);
        rom.ExpandTo(0x100000);
        if (sa1)
        {
            Assert.True(TestConfigDir.SeedSa1());
            var pack = Asar.Patch(rom, Path.Combine(BuiltinPatches.Folder(BuiltinPatches.Sa1), "sa1.asm"));
            Assert.True(pack.Ok, string.Join("; ", pack.Errors));
        }
        var data = new ProjectFile();
        AddSprites(data);
        var r = SpriteInsert.Insert(rom, data);
        Assert.True(r.Ok, string.Join("; ", r.Errors));
        Assert.Equal(sa1, rom.Map is Sa1Map);
        return rom;
    }

    private Rom Build(bool sa1, Action<ProjectFile>? sprites = null, int extraBytes = 2)
    {
        var pack = BuiltinPatches.Sa1;
        if (sa1) Assert.True(TestConfigDir.SeedSa1());
        var (status, rom) = SpriteInsertTests.Build(dir, extraBytes: extraBytes, more: (d, _, _) =>
        {
            (sprites ?? AddSprites)(d);
            if (sa1) d.BuiltinPatches.Add(new() { Id = pack.Id, Version = pack.Version, Sha256 = pack.Sha256 });
        });
        Assert.True(rom is not null, status);
        Assert.DoesNotContain("also writes", status);
        Assert.Equal(sa1, rom!.Map is Sa1Map);
        return rom;
    }
}
