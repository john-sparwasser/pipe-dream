using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace PipeDream.Tests;

/// <summary>
/// Our shared routines (data/spritedriver/routines) against PIXI's, run side by side.
///
/// Ours are written from reference/PIXI_ROUTINES.md and SMW's code, never from PIXI's (PIXI is
/// GPL); PIXI's copy is only the oracle here, read at test time from a project of the user's
/// ($PIPEDREAM_SMW_ROOT/BigEye/Sprites/routines) and never shipped. Each routine runs from many
/// random states — all of RAM, A/X/Y, the low flags, the data bank, caller frames on the stack —
/// on the vanilla ROM, once with ours and once with PIXI's, and everything a caller can see must
/// come out the same: registers, flags, stack pointer, how it returned, all 128 KB of RAM. What a
/// routine leaves as a by-product (the spec's word) is masked, per routine, with the reason.
/// </summary>
public class PixiRoutineTests(ITestOutputHelper log)
{
    private const int Trials = 2000;
    /// <summary>How one routine is entered and what of its exit is by-product.</summary>
    private sealed record Case(
        int MaxSlot = 0x0B,                      // X is a slot 0..MaxSlot
        int FlagsMask = 0xBF,                    // V is a by-product everywhere
        bool CompareB = false,                   // the accumulator's high byte, only where the spec makes it exact
        bool CompareA = true,                    // false where the spec leaves A a by-product
        Action<Cpu65816, Random>? Setup = null,  // anything the spec needs on entry beyond random
        bool CompareY = true);                   // false where ours differs on purpose (the reason at the Case)

    /// <summary>Flags where only C (and the widths) are in the contract: N and Z are by-products.</summary>
    private const int NoNZ = 0x3D;

    /// <summary>Where ours is not that version's on purpose, so there is nothing to compare; each has
    /// a test of its own against what ours does instead.</summary>
    private static readonly Dictionary<(string Version, string Name), string> Unlike = new()
    {
        [("1.2", "ExtendedGetDrawInfo")] = "ours is 1.40's: 1.2's vertical test adds the camera's Y high byte",
        [("1.40", "SpawnClusterGeneric")] = "PIXI's takes $02-$05 as the origin and leaves $18B8 to the caller; ours is 1.41's",
        [("1.40", "SpinningCoinGetDrawInfo")] = "PIXI's compares the coin with the wrong camera bytes; ours decides as SMW's coins do",
    };

    private static readonly Dictionary<string, Case> Cases = new()
    {
        ["Aiming"] = new(CompareB: true, Setup: Aim),                                 // B = Vx's high byte
        ["BounceGenericDraw"] = new(MaxSlot: 3, Setup: BounceNearCamera),
        ["BounceGetDrawInfo"] = new(MaxSlot: 3, Setup: BounceNearCamera),
        ["BounceSetMarioSpeed"] = new(MaxSlot: 3),
        ["BounceSetSpeed"] = new(MaxSlot: 3),
        ["BounceSetSpriteSpeed"] = new(MaxSlot: 3, Setup: (cpu, r) => cpu.Ram7E[0x0F] = (byte)r.Next(12)),
        ["BounceSetupMap16"] = new(MaxSlot: 3),
        ["BounceUpdatePos"] = new(MaxSlot: 3),
        ["ClusterGetDrawInfo"] = new(MaxSlot: 19, Setup: ClusterNearCamera),
        ["MinorExtendedGetDrawInfo"] = new(MaxSlot: 11, CompareA: false, CompareY: false, Setup: MinorNearCamera),   // ours reads SMW's OAM table, PIXI's a byte early
        ["MinorExtendedSpeed"] = new(MaxSlot: 11),
        ["ScoreGenericDraw"] = new(MaxSlot: 5, Setup: ScoreNearCamera),
        ["ScoreGetDrawInfo"] = new(MaxSlot: 5, Setup: ScoreNearCamera),
        ["ScoreUpdateYPos"] = new(MaxSlot: 5, Setup: ScoreRising),
        ["SmokeGenericDraw"] = new(MaxSlot: 3),
        ["SmokeGetDrawInfo"] = new(MaxSlot: 3),
        ["SpawnClusterGeneric"] = new(Setup: (cpu, r) => Free(cpu, r, 0x1892, 20)),
        ["SpawnExtendedGeneric"] = new(Setup: (cpu, r) => Free(cpu, r, 0x170B, 8)),
        ["SpawnGeneric"] = new(Setup: (cpu, r) => Free(cpu, r, 0x17F0, 12)),
        ["SpawnScoreGeneric"] = new(Setup: (cpu, r) => Free(cpu, r, 0x16E1, 6)),
        ["SpawnSmokeGeneric"] = new(Setup: (cpu, r) => Free(cpu, r, 0x17C0, 4)),
        ["SpawnSpinningCoinGeneric"] = new(Setup: (cpu, r) => Free(cpu, r, 0x17D0, 4)),
        ["SpinningCoinUpdateYPos"] = new(MaxSlot: 3),
        ["CapeContact"] = new(FlagsMask: NoNZ, CompareA: false, Setup: NearCape),     // C, X, Y are the contract
        ["ChangeMap16"] = new(CompareA: false, Setup: Map16Block),                   // A: not in the contract (C, P, X, Y are)
        ["CheckForContactAlternate"] = new(FlagsMask: NoNZ, CompareA: false, Setup: Boxes),   // N, Z, A: the last compare's
        ["CircleX"] = new(CompareB: true),
        ["CircleY"] = new(CompareB: true),
        ["ExtendedCapeClipping"] = new(MaxSlot: 9, FlagsMask: NoNZ, CompareA: false, Setup: ExtendedNearCape),
        ["ExtendedGetDrawInfo"] = new(MaxSlot: 7, Setup: ExtendedNearCamera),        // 8-9 read past SMW's table
        ["ExtendedHurt"] = new(MaxSlot: 9, FlagsMask: NoNZ, CompareA: false, Setup: ExtendedOnPlayer),
        ["ExtendedSpeed"] = new(MaxSlot: 9, Setup: SmallMode),
        ["FinishOAMWrite"] = new(CompareB: true, Setup: Tiles),                      // B = 0
        ["FireballContact"] = new(CompareA: false, Setup: Fireballs),
        ["GetDrawInfo"] = new(CompareB: true, Setup: NearCamera),                    // B = $01 on the way back
        ["GetMap16"] = new(CompareB: true, Setup: Map16Block),                       // B = the tile's high byte
        ["LoseYoshi"] = new(CompareB: true),
        ["Random"] = new(CompareB: true, Setup: AnyWidths),                          // B kept
        ["SetPlayerClippingAlternate"] = new(CompareB: true, Setup: AnyAWidth),      // B = $03
        ["SetSpriteClippingAlternate"] = new(CompareB: true),                        // B = $0B
        ["ShooterMain"] = new(MaxSlot: 7, Setup: Shooter),
        ["SpawnExtended"] = new(Setup: FreeExtended),
        ["SpawnSmoke"] = new(Setup: FreeSmoke),
        ["SpawnSprite"] = new(Setup: FreeSlot),
        ["SpawnSpriteSafe"] = new(Setup: FreeSlot),
        ["Star"] = new(FlagsMask: 0xBE),                                             // C: not in the contract (only N, Z, from DB)
        ["SubHorzPos"] = new(),
        ["SubOffScreen"] = new(Setup: NearCamera),
        ["SubVertPos"] = new(),
    };

    private static void AnyWidths(Cpu65816 cpu, Random r) => cpu.PresetP((cpu.Registers.P & ~0x30) | (r.Next(4) << 4));
    private static void AnyAWidth(Cpu65816 cpu, Random r) => cpu.PresetP((cpu.Registers.P & ~0x20) | (r.Next(2) << 5));

    private static void Word(byte[] ram, int at, int v) { ram[at] = (byte)v; ram[at + 1] = (byte)(v >> 8); }

    /// <summary>Half the time two boxes that may touch: near each other, small.</summary>
    private static void Boxes(Cpu65816 cpu, Random r)
    {
        AnyAWidth(cpu, r);
        if (r.Next(2) == 0) return;
        var ram = cpu.Ram7E;
        int x = r.Next(0x10000), y = r.Next(0x10000);
        Word(ram, 0x00, x); Word(ram, 0x02, y); Word(ram, 0x04, r.Next(0x40)); Word(ram, 0x06, r.Next(0x40));
        Word(ram, 0x08, x + r.Next(-0x40, 0x40)); Word(ram, 0x0A, y + r.Next(-0x40, 0x40)); Word(ram, 0x0C, r.Next(0x40)); Word(ram, 0x0E, r.Next(0x40));
    }

    /// <summary>Half the time the cape spinning by sprite (or extended sprite) X, on its layer.</summary>
    private static void NearCape(Cpu65816 cpu, Random r)
    {
        if (r.Next(2) == 0) return;
        var ram = cpu.Ram7E;
        int x = cpu.Registers.X & 0xFF;
        ram[0x13E8] = 1; ram[0x15D0 + x] = ram[0x154C + x] = ram[0x1FE2 + x] = 0;
        ram[0x74] = 0; ram[0x13F9] = ram[0x1632 + x];
        int cx = r.Next(0x1000), cy = r.Next(0x200);
        Word(ram, 0x13E9, cx); Word(ram, 0x13EB, cy);
        int sx = cx + r.Next(-0x20, 0x20), sy = cy + r.Next(-0x20, 0x20);
        ram[0xE4 + x] = (byte)sx; ram[0x14E0 + x] = (byte)(sx >> 8); ram[0xD8 + x] = (byte)sy; ram[0x14D4 + x] = (byte)(sy >> 8);
        ram[0x171F + x] = (byte)sx; ram[0x1733 + x] = (byte)(sx >> 8); ram[0x1715 + x] = (byte)sy; ram[0x1729 + x] = (byte)(sy >> 8);
    }

    /// <summary>NearCape, with the caller's box an extended sprite's size: offsets and sides under $20.</summary>
    private static void ExtendedNearCape(Cpu65816 cpu, Random r)
    {
        NearCape(cpu, r);
        for (int i = 0; i < 4; i++) cpu.Ram7E[i] = (byte)r.Next(0x20);
    }

    /// <summary>Any widths; half the time a short distance, so every band of it is reached.</summary>
    private static void Aim(Cpu65816 cpu, Random r)
    {
        AnyWidths(cpu, r);
        if (r.Next(2) == 0) return;
        int reach = 1 << r.Next(1, 10);
        Word(cpu.Ram7E, 0x00, r.Next(-reach, reach)); Word(cpu.Ram7E, 0x02, r.Next(-reach, reach));
    }

    /// <summary>Half the time a fireball or two near sprite X.</summary>
    private static void Fireballs(Cpu65816 cpu, Random r)
    {
        if (r.Next(2) == 0) return;
        var ram = cpu.Ram7E;
        int x = cpu.Registers.X & 0xFF, sx = ram[0xE4 + x] | ram[0x14E0 + x] << 8, sy = ram[0xD8 + x] | ram[0x14D4 + x] << 8;
        for (int f = 8; f <= 9; f++)
        {
            ram[0x170B + f] = (byte)(r.Next(3) == 0 ? 0 : 5);
            int fx = sx + r.Next(-0x18, 0x18), fy = sy + r.Next(-0x18, 0x18);
            ram[0x171F + f] = (byte)fx; ram[0x1733 + f] = (byte)(fx >> 8); ram[0x1715 + f] = (byte)fy; ram[0x1729 + f] = (byte)(fy >> 8);
        }
    }

    /// <summary>
    /// Half the time extended sprite X on the player. Never riding Yoshi: there SMW's $02A469
    /// reads Yoshi's speed by DB, which PIXI's leaves at 0 (bank 0's bytes, a bug) and ours sets
    /// to 2 as SMW does; that one difference is ours on purpose (reference/PIXI_ROUTINES.md).
    /// </summary>
    private static void ExtendedOnPlayer(Cpu65816 cpu, Random r)
    {
        var ram = cpu.Ram7E;
        ram[0x187A] = 0;
        if (r.Next(2) == 0) return;
        int x = cpu.Registers.X & 0xFF, px = ram[0x94] | ram[0x95] << 8, py = ram[0x96] | ram[0x97] << 8;
        int ex = px + r.Next(-0x10, 0x18), ey = py + r.Next(-0x10, 0x28);
        ram[0x171F + x] = (byte)ex; ram[0x1733 + x] = (byte)(ex >> 8); ram[0x1715 + x] = (byte)ey; ram[0x1729 + x] = (byte)(ey >> 8);
    }

    /// <summary>Half the time extended sprite X on or near the screen.</summary>
    private static void ExtendedNearCamera(Cpu65816 cpu, Random r)
    {
        if (r.Next(2) == 0) return;
        var ram = cpu.Ram7E;
        int x = cpu.Registers.X & 0xFF;
        int ex = (ram[0x1A] | ram[0x1B] << 8) + r.Next(-0x40, 0x140), ey = (ram[0x1C] | ram[0x1D] << 8) + r.Next(-0x60, 0x120);
        ram[0x171F + x] = (byte)ex; ram[0x1733 + x] = (byte)(ex >> 8); ram[0x1715 + x] = (byte)ey; ram[0x1729 + x] = (byte)(ey >> 8);
    }

    /// <summary>Half the time a sprite of some kind near its layer's camera (layer 2's at $1E/$20 when
    /// <paramref name="layer2"/>): X at $xlo/$xhi + slot, Y at $ylo/$yhi + slot.</summary>
    private static void NearCam(Cpu65816 cpu, Random r, int xlo, int xhi, int ylo, int yhi, bool layer2 = false)
    {
        if (r.Next(2) == 0) return;
        var ram = cpu.Ram7E;
        int s = cpu.Registers.X & 0xFF, cam = layer2 ? 0x1E : 0x1A;
        int x = (ram[cam] | ram[cam + 1] << 8) + r.Next(-0x60, 0x160), y = (ram[cam + 2] | ram[cam + 3] << 8) + r.Next(-0x40, 0x120);
        ram[xlo + s] = (byte)x; ram[xhi + s] = (byte)(x >> 8); ram[ylo + s] = (byte)y; ram[yhi + s] = (byte)(y >> 8);
    }

    private static void BounceNearCamera(Cpu65816 cpu, Random r)
        => NearCam(cpu, r, 0x16A5, 0x16AD, 0x16A1, 0x16A9, (cpu.Ram7E[0x1901 + (cpu.Registers.X & 0xFF)] & 0x80) != 0);
    private static void ClusterNearCamera(Cpu65816 cpu, Random r) => NearCam(cpu, r, 0x1E16, 0x1E3E, 0x1E02, 0x1E2A);
    private static void MinorNearCamera(Cpu65816 cpu, Random r) => NearCam(cpu, r, 0x1808, 0x18EA, 0x17FC, 0x1814);

    /// <summary>A score sprite on layer 1 or 2 (its $1705), half the time near that camera.</summary>
    private static void ScoreNearCamera(Cpu65816 cpu, Random r)
    {
        int s = cpu.Registers.X & 0xFF;
        cpu.Ram7E[0x1705 + s] = (byte)r.Next(2);
        NearCam(cpu, r, 0x16ED, 0x16F3, 0x16E7, 0x16F9, cpu.Ram7E[0x1705 + s] == 1);
    }

    /// <summary>A score sprite's speed under $40: past it PIXI's reads past its table.</summary>
    private static void ScoreRising(Cpu65816 cpu, Random r) => cpu.Ram7E[0x16FF + (cpu.Registers.X & 0xFF)] = (byte)r.Next(0x40);

    /// <summary>Most of the time one of the <paramref name="count"/> slots of the table at
    /// <paramref name="table"/> free, and the number in both halves of the accumulator: PIXI 1.40's
    /// generic spawns take it in B, ours in A.</summary>
    private static void Free(Cpu65816 cpu, Random r, int table, int count)
    {
        var g = cpu.Registers;
        cpu.PresetRegs((g.A & 0xFF) * 0x101, g.X, g.Y);
        if (r.Next(4) != 0) cpu.Ram7E[table + r.Next(count)] = 0;
    }

    /// <summary>Mostly a real graphics routine's end: a few tiles, a size SMW uses, OAM in range.</summary>
    private static void Tiles(Cpu65816 cpu, Random r)
    {
        NearCamera(cpu, r);
        if (r.Next(4) == 0) return;
        var g = cpu.Registers;
        int[] sizes = [0x00, 0x02, 0xFF];
        cpu.PresetRegs(g.A & 0xFF00 | r.Next(16), g.X, sizes[r.Next(3)]);
        cpu.Ram7E[0x15EA + (g.X & 0xFF)] = (byte)(r.Next(0x40) * 4);
    }

    /// <summary>Most of the time a free smoke slot.</summary>
    private static void FreeSmoke(Cpu65816 cpu, Random r)
    {
        if (r.Next(4) != 0) cpu.Ram7E[0x17C0 + r.Next(4)] = 0;
    }

    /// <summary>Most of the time a free extended slot, and half the time a parent on the screen.</summary>
    private static void FreeExtended(Cpu65816 cpu, Random r)
    {
        var ram = cpu.Ram7E;
        int x = cpu.Registers.X & 0xFF;
        if (r.Next(4) != 0) ram[0x170B + r.Next(8)] = 0;
        if (r.Next(2) == 0) ram[0x15A0 + x] = ram[0x186C + x] = ram[0x15D0 + x] = 0;
    }

    /// <summary>Half the time shooter X timed out on the screen, with a free slot and SMW's sprite
    /// memory setting (its $02A9DE reads tables by it).</summary>
    private static void Shooter(Cpu65816 cpu, Random r)
    {
        var ram = cpu.Ram7E;
        ram[0x1692] = (byte)r.Next(0x10);
        if (r.Next(2) == 0) return;
        int x = cpu.Registers.X & 0xFF;
        ram[0x17AB + x] = 0;
        int sx = (ram[0x1A] | ram[0x1B] << 8) + r.Next(-0x20, 0x120), sy = (ram[0x1C] | ram[0x1D] << 8) + r.Next(-0x20, 0x100);
        ram[0x179B + x] = (byte)sx; ram[0x17A3 + x] = (byte)(sx >> 8); ram[0x178B + x] = (byte)sy; ram[0x1793 + x] = (byte)(sy >> 8);
        ram[0x14C8 + r.Next(12)] = 0;
    }

    /// <summary>
    /// Any widths, and most of the time a block that is in the level: a height under $13D7, and
    /// a screen that is a row of screens once a vertical layer swaps it.
    ///
    /// Always what SMW has: a level mode, and a layer it has Map16 for; a screen under $20; a
    /// short stripe buffer. Past those the pointers are garbage and the address (or $00C0FB's stripe
    /// writes) can land in low RAM, in each routine's own stack, which differ by construction.
    /// How the two wrap a mode or a screen past a byte was checked value by value instead.
    /// </summary>
    private static void Map16Block(Cpu65816 cpu, Random r)
    {
        var g = cpu.Registers;
        cpu.PresetP((g.P & ~0x30) | (r.Next(4) << 4));
        var ram = cpu.Ram7E;
        int Read16(int a) => cpu.Read(0, a) | cpu.Read(0, a + 1) << 8;
        int layer, mode;
        do { layer = r.Next(2); mode = r.Next(0x20); }                // a layer this mode has Map16 for
        while (Read16(Read16(Read16(0xBEA8 + 2 * layer) + 2 * mode)) < 0xC800);
        ram[0x1933] = (byte)layer;
        ram[0x1925] = (byte)mode;
        cpu.PresetRegs(r.Next(0x200), g.X, g.Y);                            // a tile SMW has (ChangeMap16's; past $1FF $0FBE ends)
        int stripe = r.Next(0x40) * 0x10;
        cpu.Ram7F[0x837B] = (byte)stripe; cpu.Ram7F[0x837C] = (byte)(stripe >> 8);
        if (r.Next(4) != 0)
        {
            int height = r.Next(0x100, 0x400), y = r.Next(height), x = r.Next(0x2000);
            ram[0x13D7] = (byte)height; ram[0x13D8] = (byte)(height >> 8);
            ram[0x98] = (byte)y; ram[0x99] = (byte)(y >> 8);
            ram[0x9A] = (byte)x; ram[0x9B] = (byte)(x >> 8);
            if (r.Next(2) == 0) ram[0x9B] = (byte)r.Next(2);
        }
        ram[0x9B] &= 0x1F;
        // The screen the routine will use (a vertical layer swaps it with $99) must be one this
        // mode's table has; and $0FBE, which SMW fills at level load with each tile's pointer to
        // its 8x8s, points into ROM as it does there.
        bool vertical = ((layer == 0 ? ram[0x5B] : ram[0x5B] >> 1) & 1) != 0;
        int screen = vertical ? ram[0x99] : ram[0x9B];
        if (Read16(Read16(Read16(0xBEA8 + 2 * layer) + 2 * mode) + 3 * screen) < 0xC800)
            ram[vertical ? 0x99 : 0x9B] = 0;
        for (int t = 0; t < 0x200; t++) Word(ram, 0x0FBE + 2 * t, r.Next(0x8000, 0x10000));
    }

    /// <summary>Most of the time one slot free (random RAM leaves almost none), and $04, where
    /// SpawnSpriteSafe starts, a slot.</summary>
    private static void FreeSlot(Cpu65816 cpu, Random r)
    {
        if (r.Next(4) == 0) return;
        cpu.Ram7E[0x14C8 + r.Next(12)] = 0;
        cpu.Ram7E[0x04] = (byte)r.Next(12);
    }

    /// <summary>Most of the time a mode 0-4 loaded just before the call, Z as the load leaves it.</summary>
    private static void SmallMode(Cpu65816 cpu, Random r)
    {
        if (r.Next(4) == 0) return;
        var g = cpu.Registers;
        int a = r.Next(5);
        cpu.PresetRegs(g.A & 0xFF00 | a, g.X, g.Y);
        cpu.PresetP(a == 0 ? g.P | 0x02 : g.P & ~0x02);
    }

    /// <summary>Half the time, sprite X a little off each edge of the screen or on it: random
    /// positions are nearly all far off, and the paths that draw would go untested.</summary>
    private static void NearCamera(Cpu65816 cpu, Random r)
    {
        if (r.Next(2) == 0) return;
        var ram = cpu.Ram7E;
        int x = cpu.Registers.X & 0xFF;
        int sx = (ram[0x1A] | ram[0x1B] << 8) + r.Next(-0x80, 0x180), sy = (ram[0x1C] | ram[0x1D] << 8) + r.Next(-0x60, 0x120);
        ram[0xE4 + x] = (byte)sx; ram[0x14E0 + x] = (byte)(sx >> 8);
        ram[0xD8 + x] = (byte)sy; ram[0x14D4 + x] = (byte)(sy >> 8);
    }

    /// <summary>Each of ours against each PIXI version on this machine that has it.</summary>
    public static TheoryData<string, string> Ours()
    {
        var cases = new TheoryData<string, string>();
        var ours = SpriteInsert.BuiltinRoutines().Keys.Select(p => p["routines/".Length..^4].Replace("/", "")).Order().ToList();
        foreach (var (version, files) in PixiRoutineTheoryAttribute.Versions())
        {
            var theirs = files.Keys.Select(p => p["routines/".Length..^4].Replace("/", "")).ToHashSet();
            foreach (string name in ours.Where(n => theirs.Contains(n) && !Unlike.ContainsKey((version, n)))) cases.Add(version, name);
        }
        return cases;
    }

    [PixiRoutineTheory]
    [MemberData(nameof(Ours))]
    public void ours_behaves_as_pixis(string version, string name)
    {
        Assert.True(Cases.TryGetValue(name, out var c), $"{name} has no Case: say how it is entered");
        var (ours, oursAt) = Assemble(SpriteInsert.BuiltinRoutines(), name);
        var (pixis, pixisAt) = Assemble(PixiRoutineTheoryAttribute.Versions()[version], name);

        // The same trials every run (string.GetHashCode differs per process); set
        // PIPEDREAM_ROUTINE_SEED to try another sample of them.
        int seed0 = int.TryParse(Environment.GetEnvironmentVariable("PIPEDREAM_ROUTINE_SEED"), out int s) ? s : 0;
        var rng = new Random(name.Aggregate(17 + seed0, (h, ch) => h * 31 + ch) & 0x7FFFFFFF);
        int failures = 0;
        var exits = new SortedDictionary<string, int>();      // how the trials came back, to see the paths were taken
        for (int t = 0; t < Trials && failures < 5; t++)
        {
            int seed = rng.Next();
            var a = Run(ours, oursAt, c, seed);
            var b = Run(pixis, pixisAt, c, seed);
            string exit = b.Error ?? $"{(b.PBR == 0xFF ? "RTL" : "to a caller")} SP ${b.SP:X4} C{b.P & 1}";
            exits[exit] = exits.GetValueOrDefault(exit) + 1;
            if (Differences(a, b, c) is { Count: > 0 } diff)
            {
                failures++;
                log.WriteLine($"trial {t} (seed {seed}, entry {b.Entry}): {string.Join("; ", diff)}");
            }
        }
        log.WriteLine("exits: " + string.Join(", ", exits.Select(e => $"{e.Key} ×{e.Value}")));
        Assert.True(failures == 0, $"{name}: differs from PIXI's (first differences in the test output)");
    }

    /// <summary>
    /// Ours is not PIXI's here (PIXI 1.40's compares the coin with the wrong camera bytes), so the
    /// oracle is SMW's own coin code: its per-coin routine ($0299F1, with sprites frozen so the coin
    /// does not move first) and ours, from the same states, must draw, erase or leave the coin alike,
    /// and where they draw, at the same place and OAM index.
    /// </summary>
    [AsarRomFact]
    public void spinning_coin_get_draw_info_decides_as_smws_coins()
    {
        var (ours, at) = Assemble(SpriteInsert.BuiltinRoutines(), "SpinningCoinGetDrawInfo");
        var rng = new Random(1);
        var tally = new int[3];                                          // drawn, erased, left
        for (int t = 0; t < Trials; t++)
        {
            int seed = rng.Next(), slot = 0;
            Cpu65816 Coin()
            {
                var r = new Random(seed);
                var cpu = new Cpu65816(ours);
                r.NextBytes(cpu.Ram7E); r.NextBytes(cpu.Ram7F);
                slot = r.Next(4);
                cpu.PresetRegs(0, slot, 0);
                cpu.PresetP(0x30);
                cpu.PresetDbr(0x02);
                var ram = cpu.Ram7E;
                ram[0x9D] = 1; ram[0x17D0 + slot] = 1; ram[0x17E4 + slot] = (byte)r.Next(2); ram[0x0F] = 0xFF;
                NearCam(cpu, r, 0x17E0, 0x17EC, 0x17D4, 0x17E8, ram[0x17E4 + slot] == 1);
                return cpu;
            }
            var smw = Coin();
            smw.CallNear(0x0299F1, 200_000);
            var mine = Coin();
            mine.CallLong(at, 200_000);
            int index = smw.Read(0x02, 0x99E9 + slot);
            bool smwErased = smw.Ram7E[0x17D0 + slot] == 0, smwDrawn = smw.Ram7E[0x0F] == index;   // its drawing keeps the index in $0F
            bool erased = mine.Ram7E[0x17D0 + slot] == 0, drawn = (mine.Registers.P & 1) != 0;
            Assert.True((smwErased, smwDrawn) == (erased, drawn), $"trial {t} (seed {seed}): SMW's erased {smwErased} drawn {smwDrawn}, ours erased {erased} drawn {drawn}");
            if (drawn)
            {
                Assert.Equal(index, mine.Registers.Y);
                Assert.Equal((smw.Ram7E[0x00], smw.Ram7E[0x01]), (mine.Ram7E[0x00], mine.Ram7E[0x01]));
            }
            tally[drawn ? 0 : erased ? 1 : 2]++;
        }
        log.WriteLine($"drawn {tally[0]}, erased {tally[1]}, left {tally[2]}");
        Assert.All(tally, n => Assert.True(n > 0));
    }

    /// <summary>A sprite with PIXI 1.40's own sprites/_header.asm imported (as a user's PIXI folder
    /// brings it) builds with ours: its spawn macros call our generic spawns, the minor extended one
    /// by the name only the header knows.</summary>
    [PixiRoutineTheory]
    [InlineData("1.40")]
    public void pixis_headers_build_with_ours(string version)
    {
        string header = Path.Combine(Environment.GetEnvironmentVariable("PIPEDREAM_SMW_ROOT")!, "Secret", "tools", "pixi", "sprites", "_header.asm");
        Assert.True(File.Exists(header), "PIXI " + version + "'s sprites/_header.asm not found");
        string source = SpriteInsertTests.Probe.Replace("    LDA #$11\n",
            "    %SpawnMinorExtended()\n    %SpawnCluster()\n    %SpawnScore()\n    %SpawnSpinningCoin()\n    LDA #$11\n");
        string dir = Path.Combine(Path.GetTempPath(), "pipedream-headers-" + Guid.NewGuid().ToString("N"));
        try
        {
            var (status, rom) = SpriteInsertTests.Build(dir, source, pixiFiles: new() { ["sprites/_header.asm"] = File.ReadAllText(header) });
            Assert.True(rom is not null, status);
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    /// <summary>Ours gives each minor extended slot SMW's OAM index ($028B78), where PIXI 1.40's
    /// reads the table a byte early; the rest of it is compared with PIXI's above.</summary>
    [AsarRomFact]
    public void minor_extended_get_draw_info_takes_smws_oam_index()
    {
        var (ours, at) = Assemble(SpriteInsert.BuiltinRoutines(), "MinorExtendedGetDrawInfo");
        for (int slot = 0; slot < 12; slot++)
        {
            var cpu = new Cpu65816(ours);
            cpu.Ram7E[0x17F0 + slot] = 1;                                // on the screen's corner, camera at 0
            cpu.PresetRegs(0, slot, 0);
            cpu.PresetP(0x30);
            cpu.PresetDbr(0x01);
            cpu.CallLong(at, 200_000);
            Assert.Equal(1, cpu.Registers.P & 1);
            Assert.Equal(ours.ReadByte(0x028B78 + slot), cpu.Registers.Y);
        }
    }

    /// <summary>A generic spawn: its slots (number table, how many it searches), position tables (low and high
    /// bytes; high 0: none) and what else a new slot gets (table, from $00-$0F or, past that, a constant).</summary>
    private sealed record Spawn(string Name, int Number, int Slots, int XLow, int XHigh, int YLow, int YHigh, params (int Table, int From)[] Also);

    private static readonly Spawn[] Spawns =
    [
        new("SpawnClusterGeneric", 0x1892, 20, 0x1E16, 0x1E3E, 0x1E02, 0x1E2A),
        new("SpawnExtendedGeneric", 0x170B, 8, 0x171F, 0x1733, 0x1715, 0x1729, (0x1747, 0x02), (0x173D, 0x03)),
        new("SpawnGeneric", 0x17F0, 12, 0x1808, 0x18EA, 0x17FC, 0x1814, (0x182C, 0x02), (0x1820, 0x03)),
        new("SpawnMinorExtendedGeneric", 0x17F0, 12, 0x1808, 0x18EA, 0x17FC, 0x1814, (0x182C, 0x02), (0x1820, 0x03)),
        new("SpawnScoreGeneric", 0x16E1, 6, 0x16ED, 0x16F3, 0x16E7, 0x16F9, (0x16FF, 0x30)),
        new("SpawnSmokeGeneric", 0x17C0, 4, 0x17C8, 0, 0x17C4, 0, (0x17CC, 0x02)),
        new("SpawnSpinningCoinGeneric", 0x17D0, 4, 0x17E0, 0x17EC, 0x17D4, 0x17E8, (0x17D8, 0x03)),
    ];

    [AsarRomFact]
    public void generic_spawns_take_the_number_in_a_on_lorom() => GenericSpawns(Rom.Load(TestRom.RealRomPath));

    [AsarRomFact]
    public void generic_spawns_take_the_number_in_a_on_sa1() => GenericSpawns(Rom.Load(ReferenceRoms.Sa1LevelSave));

    /// <summary>Each from random states: the number in A, whatever B holds, at $04-$07 offset by $00-$01, in
    /// the highest free slot; nothing else in low RAM changes, but for $18B8 when a cluster sprite spawns.</summary>
    private static void GenericSpawns(Rom rom)
    {
        if (rom.Map is not Sa1Map) rom.ExpandTo(0x100000);
        var at = SpriteInsert.AssembleRoutines(rom, SpriteInsert.BuiltinRoutines(), out string? error);
        Assert.True(error is null, error);
        var r = new Random(1);
        foreach (var s in Spawns)
            for (int t = 0; t < 200; t++)
            {
                var cpu = new Cpu65816(rom);
                cpu.RunAsSa1Cpu();
                for (int i = 0; i < 8; i++) cpu.At(0x7E0000 + i) = (byte)r.Next(0x100);
                for (int i = 0; i < 20; i++) cpu.At(0x7E0000 + s.Number + i) = (byte)(i < s.Slots ? 1 + r.Next(0xFF) : 0);
                if (t % 4 != 0) for (int i = 0; i < 2; i++) cpu.At(0x7E0000 + s.Number + r.Next(s.Slots)) = 0;
                cpu.At(0x7E18F7) = (byte)r.Next(6);
                int number = 1 + r.Next(0xFF), b = r.Next(0x100), x = r.Next(22);
                cpu.PresetDbr(0x01);
                cpu.PresetP(0x30);
                cpu.PresetRegs(b << 8 | number, x, r.Next(0x100));

                int At(int a) => cpu.At(0x7E0000 + a);
                int[] Low() => [.. Enumerable.Range(0, 0x10).Concat(Enumerable.Range(0x1400, 0xB00)).Select(At)];
                int slot = Enumerable.Range(0, s.Slots).Where(i => At(s.Number + i) == 0).DefaultIfEmpty(-1).Max();
                var want = Low();
                void Put(int a, int v) => want[a - 0x1400 + 0x10] = v & 0xFF;
                bool none = slot < 0;
                if (none && s.Name == "SpawnScoreGeneric") Put(0x18F7, slot = At(0x18F7) == 0 ? 5 : At(0x18F7) - 1);
                if (slot >= 0)
                {
                    int px = (At(4) | At(5) << 8) + (sbyte)At(0), py = (At(6) | At(7) << 8) + (sbyte)At(1);
                    Put(s.Number + slot, number);
                    Put(s.XLow + slot, px); Put(s.YLow + slot, py);
                    if (s.XHigh != 0) { Put(s.XHigh + slot, px >> 8); Put(s.YHigh + slot, py >> 8); }
                    foreach (var (table, from) in s.Also) Put(table + slot, from < 0x10 ? At(from) : from);
                    if (s.Name == "SpawnClusterGeneric") Put(0x18B8, 1);
                }
                cpu.CallLong(at[s.Name], 200_000, anyBank: true);
                string trial = $"{s.Name} trial {t} A {number:X2} B {b:X2}";
                Assert.Empty(Low().Select((v, i) => (v, i)).Where(g => g.v != want[g.i])
                                  .Select(g => $"{trial}: ${(g.i < 0x10 ? g.i : g.i + 0x1400 - 0x10):X4} is {g.v:X2}, not {want[g.i]:X2}"));
                var g = cpu.Registers;
                Assert.Equal((trial, x, slot & 0xFF), (trial, g.X, g.Y));
                if (s.Name != "SpawnScoreGeneric") Assert.Equal((trial, none ? 1 : 0), (trial, g.P & 1));
            }
    }

    // ---- The sprite tables the SA-1 Pack moves ----

    [AsarRomFact]
    public void spawn_sprite_searches_every_slot_on_lorom() => SpawnSpriteSlots(Rom.Load(TestRom.RealRomPath));

    [AsarRomFact]
    public void spawn_sprite_searches_every_slot_on_sa1() => SpawnSpriteSlots(Rom.Load(ReferenceRoms.Sa1LevelSave));

    /// <summary>The highest free slot of SMW's 12 or the pack's 22, none with all taken; SpawnSpriteSafe the same
    /// from the slot its caller names.</summary>
    private static void SpawnSpriteSlots(Rom rom)
    {
        var at = Routines(rom);
        foreach (string name in (string[])["SpawnSprite", "SpawnSpriteSafe"])
        {
            int slots = rom.Map is Sa1Map ? 22 : 12, from = name == "SpawnSprite" ? slots - 1 : 6;
            for (int free = -1; free < slots; free++)
            {
                var cpu = Ready(rom);
                for (int i = 0; i < slots; i++) cpu.Sprite(0x14C8, i) = (byte)(i <= free && i % 2 == free % 2 ? 0 : 8);
                cpu.At(0x7E0004) = 6;
                cpu.PresetRegs(0x0F, 2, 0);
                cpu.CallLong(at[name], 200_000, anyBank: true);
                int want = free <= from ? free : from - (free - from) % 2;
                string trial = $"{name}, {free:X2} the highest free: ";
                Assert.Equal($"{trial}{want & 0xFF:X2} C {(want < 0 ? 1 : 0)}", $"{trial}{cpu.Registers.Y:X2} C {cpu.Registers.P & 1}");
                if (want >= 0) Assert.Equal((trial, 1, 0x0F), (trial, cpu.Sprite(0x14C8, want), cpu.Sprite(0x9E, want)));
            }
        }
    }

    [AsarRomFact]
    public void lose_yoshi_sets_only_yoshis_slot_on_lorom() => LoseYoshi(Rom.Load(TestRom.RealRomPath));

    [AsarRomFact]
    public void lose_yoshi_sets_only_yoshis_slot_on_sa1() => LoseYoshi(Rom.Load(ReferenceRoms.Sa1LevelSave));

    /// <summary>Yoshi runs off ($C2 = 2) at his own speed, and no other byte of any sprite table changes.</summary>
    private static void LoseYoshi(Rom rom)
    {
        var at = Routines(rom);
        for (int yoshi = 0; yoshi < (rom.Map is Sa1Map ? 22 : 12); yoshi++)
        {
            var cpu = Ready(rom);
            Dictionary<(int Table, int Slot), byte> Tables() => MovedTables().Where(t => t < 0x2000 && t != 0x1938).SelectMany(t => Enumerable.Range(0, cpu.SpriteSlots).Select(i => (t, i)))
                                                                             .ToDictionary(k => k, k => cpu.Sprite(k.t, k.i));
            foreach (var (table, slot) in Tables().Keys) cpu.Sprite(table, slot) = (byte)(0x40 + slot);
            cpu.Sprite(0x157C, yoshi) = 1;                                       // facing left
            cpu.At(0x7E187A) = 1;
            cpu.At(0x7E18E2) = (byte)(yoshi + 1);
            var want = Tables();
            foreach (var (table, v) in new[] { (0x163E, 0x10), (0xC2, 2), (0xB6, 0xF0), (0x1594, 0), (0x151C, 0) }) want[(table, yoshi)] = (byte)v;
            cpu.CallLong(at["LoseYoshi"], 200_000, anyBank: true);
            Assert.Equal(0, cpu.At(0x7E187A));
            Assert.Empty(Tables().Where(g => g.Value != want[g.Key])
                                 .Select(g => $"Yoshi in {yoshi:X2}: ${g.Key.Table:X4},{g.Key.Slot:X2} is {g.Value:X2}, not {want[g.Key]:X2}"));
        }
    }

    private static Dictionary<string, int> Routines(Rom rom)
    {
        if (rom.Map is not Sa1Map) rom.ExpandTo(0x100000);
        var at = SpriteInsert.AssembleRoutines(rom, SpriteInsert.BuiltinRoutines(), out string? error);
        Assert.True(error is null, error);
        return at;
    }

    private static Cpu65816 Ready(Rom rom)
    {
        var cpu = new Cpu65816(rom);
        cpu.RunAsSa1Cpu();
        cpu.PresetDbr(0x01);
        cpu.PresetP(0x30);
        return cpu;
    }

    /// <summary>A sprite table written as its address is right on LoROM only: the pack moves it, and a routine
    /// that does not go by its name (<c>!C2</c>, not <c>$C2</c>) works on another table there.</summary>
    [Fact]
    public void no_routine_addresses_a_table_the_pack_moves_raw()
    {
        var tables = MovedTables();
        Assert.Contains(0xC2, tables);
        var raw = from file in SpriteInsert.BuiltinRoutines()
                  from line in file.Value.Split('\n').Select((text, i) => (Code: text.Split(';')[0], No: i + 1))
                  from command in Regex.Split(line.Code, @"\s:\s")
                  where !Regex.IsMatch(command, @"^\s*(\S+\s+)?d[bwl]\s")
                  from Match m in Regex.Matches(command, @"(?<![#\w$])\$(?:(?:7[Ee]|[0-3]\w|[89ABab]\w)(?=\w{4}\b))?([0-9A-Fa-f]+)(?:\+\w+)?(\|!)?")
                  let address = Convert.ToInt32(m.Groups[1].Value, 16)
                  // The rest of low RAM keeps its place in the pack's, and has to be asked for there: |!addr.
                  where tables.Any(t => address >= t && address < t + 12) || address is >= 0x100 and < 0x2000 && !m.Groups[2].Success
                  select $"{file.Key}, line {line.No}: {line.Code.Trim()}";
        Assert.Equal("", string.Join("\n", raw));
    }

    /// <summary>The tables the driver's defines name by their LoROM address (<c>!C2 = !sprite_misc_c2</c>): one byte
    /// a slot, but for $1938, one a record.</summary>
    private static List<int> MovedTables()
        => [.. Regex.Matches(SpriteInsert.Driver("defines.asm"), @"^!([0-9A-F]+) = !", RegexOptions.Multiline)
                    .Select(m => Convert.ToInt32(m.Groups[1].Value, 16)).Distinct()];

    private sealed record Exit(int A, int X, int Y, int P, int SP, int DBR, int PBR, byte[] Ram7E, byte[] Ram7F, string? Error, string Entry);

    private static Exit Run(Rom rom, int at, Case c, int seed)
    {
        var r = new Random(seed);
        var cpu = new Cpu65816(rom);
        r.NextBytes(cpu.Ram7E);
        r.NextBytes(cpu.Ram7F);
        // A bank that maps low RAM and holds the same ROM on both sides: the routines themselves
        // go into the expanded banks from $10, which differ.
        int dbr = r.Next(0x01, 0x10) | (r.Next(2) << 7);
        cpu.PresetDbr(dbr);
        cpu.PresetCallerFrames(3);
        cpu.PresetP(0x30 | (r.Next(0x100) & 0xCF));
        cpu.PresetRegs(r.Next(0x10000), r.Next(c.MaxSlot + 1), r.Next(0x100));
        c.Setup?.Invoke(cpu, r);
        var on = cpu.Registers;
        string entry = $"A ${on.A:X4} X ${on.X:X2} Y ${on.Y:X2} P ${on.P:X2} DB ${on.DBR:X2}";
        string? error = null;
        try { cpu.CallLong(at, 200_000, anyBank: true); }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException) { error = e.GetType().Name; }
        var g = cpu.Registers;
        return new(g.A, g.X, g.Y, g.P, g.SP, g.DBR, g.PBR, cpu.Ram7E, cpu.Ram7F, error, entry);
    }

    private static List<string> Differences(Exit a, Exit b, Case c)
    {
        var d = new List<string>();
        if (a.Error is not null && a.Error == b.Error) return d;           // both ran into the weeds: nothing to compare
        if (a.Error != b.Error) d.Add($"ours {a.Error ?? "returned"}, PIXI's {b.Error ?? "returned"}");
        int aMask = !c.CompareA ? 0 : c.CompareB ? 0xFFFF : 0xFF;
        void Reg(string n, int x, int y, int mask) { if ((x & mask) != (y & mask)) d.Add($"{n} ours ${x & mask:X} PIXI's ${y & mask:X}"); }
        Reg("A", a.A, b.A, aMask);
        Reg("X", a.X, b.X, 0xFFFF);
        Reg("Y", a.Y, b.Y, c.CompareY ? 0xFFFF : 0);
        Reg("P", a.P, b.P, c.FlagsMask);
        Reg("SP", a.SP, b.SP, 0xFFFF);
        Reg("DB", a.DBR, b.DBR, 0xFF);
        Reg("PB", a.PBR, b.PBR, 0xFF);
        foreach (var (bank, x, y) in new[] { (0x7E, a.Ram7E, b.Ram7E), (0x7F, a.Ram7F, b.Ram7F) })
            for (int i = 0; i < 0x10000 && d.Count < 12; i++)
                // Below the stack pointer is what the routine pushed and pulled for itself: dead.
                if (x[i] != y[i] && !(bank == 0x7E && i >= 0x100 && i <= Math.Min(a.SP, b.SP)))
                    d.Add($"${bank:X2}{i:X4} ours ${x[i]:X2} PIXI's ${y[i]:X2}");
        return d;
    }

    /// <summary>A vanilla ROM, expanded for freespace, with every routine of <paramref name="files"/>
    /// (they call each other); returns it and where <paramref name="name"/> landed.</summary>
    private static (Rom Rom, int At) Assemble(Dictionary<string, string> files, string name)
    {
        var rom = Rom.Load(TestRom.RealRomPath);
        rom.ExpandTo(0x100000);
        // The driver's "give this slot its custom tables" hook, which spawning a custom sprite calls: a
        // stand-in that clobbers $00-$02 as the real one does (the spawns must keep them).
        byte[] hook = [0xA9, 0xAA, 0x85, 0x00, 0x85, 0x01, 0x85, 0x02, 0x6B];   // LDA #$AA : STA $00 : STA $01 : STA $02 : RTL
        hook.CopyTo(rom.Data, rom.FileOffset(0x0187A7));
        var at = SpriteInsert.AssembleRoutines(rom, files, out string? error);
        Assert.True(error is null, error);
        return (rom, at[name]);
    }
}

/// <summary>Runs when Asar, the vanilla ROM and PIXI's routines (as users' projects carry them)
/// are all on this machine; PIXI's copies are the oracle, so without one there is no test.</summary>
public sealed class PixiRoutineTheoryAttribute : TheoryAttribute
{
    private static string Root => Environment.GetEnvironmentVariable("PIPEDREAM_SMW_ROOT") ?? @"C:\SMW\Projects";

    /// <summary>Where each PIXI version's routines are: 1.2.x as BigEye carries them (27, flat),
    /// 1.40 as Secret's tools carry them (50, some in folders).</summary>
    private static readonly (string Version, string[] Path)[] Folders =
    [
        ("1.2", ["BigEye", "Sprites", "routines"]),
        ("1.40", ["Secret", "tools", "pixi", "routines"]),
    ];

    public PixiRoutineTheoryAttribute()
    {
        if (!Asar.Available) Skip = "Asar library not found (set PIPEDREAM_ASAR to libasar's path)";
        else if (!File.Exists(TestRom.RealRomPath)) Skip = "real ROM not present: " + TestRom.RealRomPath;
        else if (Versions().Count == 0) Skip = "no PIXI routines under " + Root;
    }

    /// <summary>Each version present: its routines, keyed as an imported folder's are.</summary>
    internal static Dictionary<string, Dictionary<string, string>> Versions()
        => Folders.Select(f => (f.Version, Dir: Path.Combine([Root, .. f.Path])))
                  .Where(f => Directory.Exists(f.Dir))
                  .ToDictionary(f => f.Version, f => Directory.GetFiles(f.Dir, "*.asm", SearchOption.AllDirectories)
                      .ToDictionary(p => "routines/" + Path.GetRelativePath(f.Dir, p).Replace('\\', '/'), File.ReadAllText));
}
