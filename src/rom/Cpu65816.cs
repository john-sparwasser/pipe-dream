namespace PipeDream;

/// <summary>
/// Minimal 65816 interpreter — just enough to execute the ROM's level-loading and
/// object-handler code (banks 00/05/0D + LM's expanded banks) against emulated RAM.
/// Native mode only, no decimal, no interrupts. Reads ROM via LoROM mapping; banks
/// $7E/$7F are RAM; banks $00-$3F/$80-$BF mirror $7E low RAM below $2000. Writes
/// outside RAM are ignored (PPU/DMA registers are irrelevant for tile expansion).
///
/// On an SA-1 image the memory is the bus's under the SA-1 Pack (reference/SA1_PORT.md, "Opening an
/// SA-1 ROM"): I-RAM at $3000-$37FF, BW-RAM in banks $40-$43 and through the $6000-$7FFF window
/// (block 0, as the pack leaves it), ROM in $80-$BF as the second 2MB and in $C0-$FF whole, the
/// SA-1's arithmetic unit, and D = $3000. $0000-$1FFF stays work RAM, as the SNES CPU sees it: the
/// pack's code reaches its own variables through D and the window. One unified bus serves code of
/// either CPU. Callers say SMW's addresses through <see cref="At"/>, which follows the pack's moves.
/// </summary>
public sealed class Cpu65816(Rom rom)
{
    public readonly byte[] Ram7E = new byte[0x10000];
    public readonly byte[] Ram7F = new byte[0x10000];

    private readonly bool sa1 = rom.Map is Sa1Map;
    /// <summary>The SA-1's I-RAM ($3000-$37FF) and BW-RAM ($40:0000-$43:FFFF); empty on LoROM, where nothing
    /// reaches them and a CPU is made per sprite drawn.</summary>
    public readonly byte[] Iram = new byte[rom.Map is Sa1Map ? 0x800 : 0];
    public readonly byte[] Bwram = new byte[rom.Map is Sa1Map ? 0x40000 : 0];

    private int A, X, Y, SP = 0x01FF, DP = rom.Map is Sa1Map ? 0x3000 : 0;
    private int DBR, PBR, PC;
    private bool NF, VF, ZF, CF, M = true, XF = true;   // start in 8-bit M/X (SEP #$30 state)

    /// <summary>The APU ports $2140-$2143, when a test connects an SPC700 to them (port, value).</summary>
    public Func<int, byte>? ApuRead;
    public Action<int, byte>? ApuWrite;
    /// <summary>Called before every instruction, so a test can run the SPC700 alongside.</summary>
    public Action? EachStep;

    /// <summary>The RAM byte SMW's variable at <paramref name="vanilla"/> (a $7E/$7F address) lives in:
    /// itself on LoROM, where the SA-1 Pack moved it on SA-1 (<see cref="Sa1Remap.General"/>: the
    /// direct page to I-RAM, $0100-$1FFF and the Map16 buffers to BW-RAM).</summary>
    public ref byte At(int vanilla)
    {
        if (!sa1) return ref (vanilla >> 16 & 0xFF) == 0x7F ? ref Ram7F[vanilla & 0xFFFF] : ref Ram7E[vanilla & 0xFFFF];
        int a = Sa1Remap.General.Long(vanilla);
        return ref Bus(a >> 16, a);
    }

    /// <summary>Sprite slots: SMW's 12, the pack's 22 on SA-1.</summary>
    public int SpriteSlots => sa1 ? 22 : 12;

    /// <summary>Slot <paramref name="slot"/> of SMW's sprite table at <paramref name="table"/> (its
    /// slot-0 address): on SA-1 the pack's 22-slot table (<see cref="Sa1Remap.SpriteTableBases"/>).</summary>
    public ref byte Sprite(int table, int slot)
    {
        if (!sa1) return ref Ram7E[(table + slot) & 0xFFFF];
        int a = Sa1Remap.SpriteTableBases[table] + slot;
        return ref Bus(0, a);
    }

    /// <summary>The RAM byte a bus address reaches. On LoROM that is bank $7F's, or else $7E's at the
    /// same offset (the low mirror); on SA-1 also I-RAM, the BW-RAM window and BW-RAM's banks.</summary>
    public ref byte Bus(int bank, int addr)
    {
        bank &= 0xFF; addr &= 0xFFFF;
        if (bank == 0x7F) return ref Ram7F[addr];
        if (sa1)
        {
            if (bank is >= 0x40 and < 0x50) return ref Bwram[((bank & 3) << 16) | addr];
            if (bank != 0x7E && addr is >= 0x3000 and < 0x3800) return ref Iram[addr - 0x3000];
            if (bank != 0x7E && addr is >= 0x6000 and < 0x8000) return ref Bwram[addr - 0x6000];
        }
        return ref Ram7E[addr];
    }

    public byte Read(int bank, int addr)
    {
        bank &= 0xFF; addr &= 0xFFFF;
        if (!sa1 && addr >= 0x8000 && bank is not (0x7E or 0x7F))   // LoROM code and tables: most reads, so first
        {
            int at = ((bank & 0x7F) << 15 | addr & 0x7FFF) + rom.HeaderOffset;
            return (uint)at < (uint)rom.Data.Length ? rom.Data[at] : (byte)0;
        }
        if (sa1 && Sa1Read(bank, addr) is >= 0 and var s) return (byte)s;
        if (bank == 0x7E) return Ram7E[addr];
        if (ApuRead is not null && addr is >= 0x2140 and <= 0x2143 && (bank < 0x40 || (bank >= 0x80 && bank < 0xC0))) return ApuRead(addr - 0x2140);
        if (bank == 0x7F) return Ram7F[addr];
        if (addr < 0x2000 && (bank < 0x40 || (bank >= 0x80 && bank < 0xC0))) return Ram7E[addr];
        if (addr is >= 0x4214 and <= 0x4217 && (bank < 0x40 || (bank >= 0x80 && bank < 0xC0)))
            return (byte)((addr < 0x4216 ? quotient : product) >> (addr & 1) * 8);
        if (addr is >= 0x2134 and <= 0x2136 && (bank < 0x40 || (bank >= 0x80 && bank < 0xC0)))
            return (byte)(m7Product >> (addr - 0x2134) * 8);
        if (addr >= 0x8000 || bank >= 0x40)
        {
            int fo = rom.FileOffset(((bank & 0x7F) << 16) | (addr | 0x8000));
            if ((uint)fo < (uint)rom.Data.Length && addr >= 0x8000) return rom.Data[fo];
        }
        return 0;
    }

    /// <summary>What SA-1's bus answers that LoROM's does not, or -1 to read on as LoROM: BW-RAM, ROM
    /// past the first 2MB, I-RAM, the BW-RAM window and the arithmetic unit's result.</summary>
    private int Sa1Read(int bank, int addr)
    {
        if (bank is >= 0x40 and < 0x50) return Bwram[((bank & 3) << 16) | addr];
        if (bank >= 0xC0 || (bank >= 0x80 && addr >= 0x8000 && bank < 0xC0))
        {
            int fo = rom.FileOffset((bank << 16) | addr);
            return (uint)fo < (uint)rom.Data.Length ? rom.Data[fo] : 0;
        }
        if (bank is 0x7E or 0x7F) return -1;
        if (bank is >= 0x40 and < 0x80) return 0;                         // BW-RAM's bitmap view, unmapped
        if (onSa1Cpu && addr == 0x018A && snesCallPending)
        {
            // The pack's call into the SNES (boost/sprites.asm .SwitchCPU, level_mode.asm): the SA-1 raises
            // the IRQ ($2209), may still store what the SNES needs ($0100-$0103), then waits on $018A.
            // The SNES runs [$0183] once the SA-1 waits, and its handler's INC $318A ends the wait.
            snesCallPending = false;
            RunOnOtherCpu(Iram[0x183] | Iram[0x184] << 8 | Iram[0x185] << 16);
            Iram[0x18A]++;
        }
        if (onSa1Cpu && addr < 0x2000) return addr < 0x0800 ? Iram[addr] : 0;
        if (addr is >= 0x3000 and < 0x3800) return Iram[addr - 0x3000];
        if (addr is >= 0x6000 and < 0x8000) return Bwram[Window(addr)];
        if (addr is >= 0x2306 and <= 0x230A) return (byte)(mathResult >> (addr - 0x2306) * 8);
        return -1;
    }

    /// <summary>Store where SA-1's bus puts it, or false to store as LoROM.</summary>
    private bool Sa1Write(int bank, int addr, byte v)
    {
        if (bank is >= 0x40 and < 0x50) { Bwram[((bank & 3) << 16) | addr] = v; return true; }
        if (bank is >= 0x40 and < 0x80) return bank < 0x7E;               // $7E/$7F are work RAM, the rest nothing
        if (bank >= 0xC0) return true;                                    // ROM
        if (onSa1Cpu && addr < 0x2000) { if (addr < 0x0800) Iram[addr] = v; return true; }
        if (addr is >= 0x3000 and < 0x3800) { Iram[addr - 0x3000] = v; return true; }
        if (addr is >= 0x6000 and < 0x8000) { Bwram[Window(addr)] = v; return true; }
        switch (addr)
        {
            case 0x2209:                                        // the SA-1 calls the SNES: see Sa1Read's $018A
                if ((v & 0x80) != 0 && onSa1Cpu) snesCallPending = true;
                return true;
            case 0x2224: snesBlock = v & 0x1F; return true;                  // BW-RAM block in the window, per CPU
            case 0x2225: sa1Block = v & 0x7F; return true;
            case 0x2250: mathMode = v & 3; if ((v & 2) != 0) mathResult = 0; return true;
            case 0x2251: mathA = (mathA & 0xFF00) | v; return true;
            case 0x2252: mathA = (mathA & 0x00FF) | (v << 8); return true;
            case 0x2253: mathB = (mathB & 0xFF00) | v; return true;
            case 0x2254:                                        // the high byte of B starts it
                mathB = (mathB & 0x00FF) | (v << 8);
                if ((mathMode & 1) != 0)                        // signed A / unsigned B: quotient, remainder
                {
                    int q = mathB == 0 ? 0 : (short)mathA / mathB, r = mathB == 0 ? 0 : (short)mathA - q * mathB;
                    if (r < 0) { q--; r += mathB; }
                    mathResult = (ushort)q | (long)(ushort)r << 16;
                }
                else if ((mathMode & 2) != 0) mathResult = (mathResult + (short)mathA * (long)(short)mathB) & 0xFF_FFFF_FFFF;
                else mathResult = (uint)((short)mathA * (short)mathB);
                return true;
        }
        return false;
    }

    // The SA-1's arithmetic unit: $2250 mode (bit 0 divide, bit 1 cumulative sum), A and B, the result.
    private int mathMode, mathA, mathB;
    private long mathResult;

    /// <summary>Running code the SA-1 CPU runs: its $0000-$07FF is I-RAM, and work RAM out of reach.</summary>
    private bool onSa1Cpu;

    // The BW-RAM block each CPU sees at $6000-$7FFF ($2224 the SNES's, $2225 the SA-1's): 8KB blocks,
    // 0 as the pack leaves them; MaxTile maps block 5 ($40:A000) for its flush.
    private int snesBlock, sa1Block;
    private int Window(int addr) => (((onSa1Cpu ? sa1Block : snesBlock) << 13) + addr - 0x6000) & 0x3FFFF;

    /// <summary>Run the calls that follow as the SA-1 CPU does on an SA-1 image (the code the pack moved
    /// there: sprites, for one): D = 0, its stack at $37FF and its $0000-$07FF as I-RAM.</summary>
    public void RunAsSa1Cpu()
    {
        if (!sa1) return;
        onSa1Cpu = true; DP = 0; SP = 0x37FF;
    }

    /// <summary>
    /// The pack's call into the SA-1 (engine/snes_init.asm, copied to work RAM at boot): $1E80 wakes the
    /// SA-1 to run the routine at [$3180] and waits for it; $1E85 only waits. The routine runs on the
    /// other CPU (<see cref="RunOnOtherCpu"/>) and the caller's JSR returns.
    /// </summary>
    private void Sa1Call(bool run)
    {
        if (run) RunOnOtherCpu(Iram[0x180] | Iram[0x181] << 8 | Iram[0x182] << 16);
        PC = (Pull16() + 1) & 0xFFFF;
    }

    /// <summary>The SA-1 has raised the SNES's IRQ and the SNES has not run the call yet.</summary>
    private bool snesCallPending;

    /// <summary>The other CPU's stack pointer while this one runs; -1 until it has run.</summary>
    private int parkedSp = -1;

    /// <summary>
    /// Run <paramref name="target"/> to its RTL on the CPU that is not running now: one CPU here, so the
    /// routine runs in place and the caller gets back its own registers, which a second CPU would
    /// never have touched. Each enters as the pack's IRQ handler enters it: the SA-1 with D = 0 and
    /// its stack at $37FF (sa1.asm ProcessRequest), the SNES with D = $3000 (engine/snes_irq.asm),
    /// both with 8-bit registers and the data bank 0.
    /// </summary>
    private void RunOnOtherCpu(int target)
    {
        var (a, x, y, p, sp, dp, dbr, pbr, pc) = (A, X, Y, P, SP, DP, DBR, PBR, PC);
        bool toSa1 = !onSa1Cpu;
        int otherSp = parkedSp >= 0 ? parkedSp : toSa1 ? 0x37FF : 0x01FF;
        parkedSp = SP;
        onSa1Cpu = toSa1;
        P = 0x34; DP = toSa1 ? 0 : 0x3000; DBR = 0; SP = otherSp;
        PBR = target >> 16 & 0xFF; PC = target & 0xFFFF;
        Push(0xFF); Push16(0xFFFE);                             // a JSL frame: RTL lands on $FF:FFFF
        long budget = 30_000_000;
        while (!(PC == 0xFFFF && PBR == 0xFF))
        {
            if (--budget == 0) throw new InvalidOperationException("emulation overran instruction budget on the other CPU");
            Step();
        }
        parkedSp = SP;
        onSa1Cpu = !toSa1;
        (P, A, X, Y, SP, DP, DBR, PBR, PC) = (p, a, x, y, sp, dp, dbr, pbr, pc);
    }

    /// <summary>Debug: when set, logs (PC, addr, value) for writes to $0200-$04FF.</summary>
    public List<(int Pc, int Addr, byte V)>? OamLog;
    /// <summary>Debug: when set, logs (PC, value) for every write to this one RAM address.</summary>
    public int WatchAddr = -1;
    public List<(int Pc, byte V)>? WatchLog;
    /// <summary>Debug: when set, logs writes to the sprite status table $14C8-$14D3.</summary>
    public List<(int Pc, int Addr, byte V)>? StatusLog;
    /// <summary>Debug: when set, records (pc, X, Y) per step while PBR is bank $02 (or mirror),
    /// capped at 400 entries — ordered, unlike PcHot.</summary>
    public List<(int Pc, int X, int Y)>? StepLog;

    /// <summary>Debug: when set, every byte written to the VRAM data port ($2118/$2119), in
    /// order. PPU writes are otherwise dropped, which leaves an upload routine testable only
    /// by its source buffer — this is what lets a test check the bytes it PRODUCED. A 16-bit
    /// store lands here as low byte then high byte, i.e. VRAM word order.</summary>
    public List<byte>? VramLog;

    /// <summary>
    /// Debug: when set, models the VRAM ADDRESS as well as the data — `$2116`/`$2117` (word
    /// address) and `$2115`'s increment mode — and records every word written as (word, value).
    ///
    /// <see cref="VramLog"/> answers "what bytes did this upload produce"; this answers "WHERE did
    /// they land", which is the question an upload routine's length and destination arithmetic
    /// actually turns on. Without it a routine that overruns its window looks identical to one
    /// that fits: the bytes are the same, and only the addresses differ. Layer 3's window is
    /// words $5000-$5FFF with layer 1's tilemap immediately above it at $6000, so an off-by-one
    /// on a length in bytes-vs-words silently repaints layer 1 — see CONTRACT §12b.
    /// </summary>
    public List<(int Word, int Value)>? VramWrites;

    private int vramAddr, vramStep = 1;
    private bool vramIncOnHigh = true;
    private int vramLatchLow = -1;

    /// <summary>
    /// Object attribution (set all three to enable): every RAM write also records which
    /// level-data record the loader is processing. The loader advances the stream pointer
    /// $65 past the 3-byte record BEFORE dispatching its handler (bank 05 CODE_058612),
    /// so the current record is StreamOwner[$65 - 3]. Ids are caller-defined, 0 = none.
    /// Only meaningful for streams injected in bank $7F (checked via $67).
    /// </summary>
    public ushort[]? StreamOwner;              // encoded-stream byte offset → record id
    public ushort[]? Owner7E, Owner7F;         // per-address last-writer record id
    /// <summary>When set (with the above), also logs every attributed tilemap-region write
    /// in order — the full writer history per cell, for overlap/z-order queries.</summary>
    public List<(int Bank, int Addr, ushort Id)>? WriteLog;

    private void Write(int bank, int addr, byte v)
    {
        bank &= 0xFF; addr &= 0xFFFF;
        if (ApuWrite is not null && addr is >= 0x2140 and <= 0x2143 && (bank < 0x40 || (bank >= 0x80 && bank < 0xC0))) ApuWrite(addr - 0x2140, v);
        if (WatchLog is not null && addr == WatchAddr && (bank == 0x7E || bank < 0x40 || (bank >= 0x80 && bank < 0xC0)))
            WatchLog.Add(((PBR << 16) | PC, v));
        if (OamLog is not null && addr is >= 0x200 and < 0x500 &&
            (bank == 0x7E || bank < 0x40 || (bank >= 0x80 && bank < 0xC0)))
            OamLog.Add(((PBR << 16) | PC, addr, v));
        if (StatusLog is not null && addr is >= 0x14C8 and < 0x15C8 &&
            (bank == 0x7E || bank < 0x40 || (bank >= 0x80 && bank < 0xC0)))
            StatusLog.Add(((PBR << 16) | PC, addr, v));
        // Hardware registers live in banks $00-$3F/$80-$BF only — NOT $7E/$7F, where $2118 is
        // ordinary work RAM and logging it would invent uploads that never happened.
        if (VramLog is not null && addr is 0x2118 or 0x2119
            && (bank < 0x40 || (bank >= 0x80 && bank < 0xC0)))
            VramLog.Add(v);
        if (VramWrites is not null && (bank < 0x40 || (bank >= 0x80 && bank < 0xC0)))
            switch (addr)
            {
                case 0x2115:                                    // VMAIN
                    vramIncOnHigh = (v & 0x80) != 0;
                    vramStep = (v & 3) switch { 0 => 1, 1 => 32, 2 => 128, _ => 128 };
                    break;
                case 0x2116: vramAddr = (vramAddr & 0xFF00) | v; break;
                case 0x2117: vramAddr = (vramAddr & 0x00FF) | (v << 8); break;
                case 0x2118:                                    // low byte
                    if (vramIncOnHigh) vramLatchLow = v;
                    else { VramWrites.Add((vramAddr & 0x7FFF, v)); vramAddr += vramStep; }
                    break;
                case 0x2119:                                    // high byte
                    VramWrites.Add((vramAddr & 0x7FFF, vramLatchLow < 0 ? v << 8 : vramLatchLow | (v << 8)));
                    vramLatchLow = -1;
                    if (vramIncOnHigh) vramAddr += vramStep;
                    break;
            }
        if (StreamOwner is not null && At(0x7E0067) == 0x7F)
        {
            int p = ((At(0x7E0066) << 8) | At(0x7E0065)) - 3;
            ushort id = (uint)p < (uint)StreamOwner.Length ? StreamOwner[p] : (ushort)0;
            // The pack's Map16 buffers are BW-RAM banks $40/$41: the owner planes keep their names.
            int plane = sa1 && bank is 0x40 or 0x41 ? bank + 0x3E : bank;
            if (plane == 0x7E) Owner7E![addr] = id;
            else if (plane == 0x7F) Owner7F![addr] = id;
            else if (addr < 0x2000 && (bank < 0x40 || (bank >= 0x80 && bank < 0xC0))) Owner7E![addr] = id;
            if (WriteLog is not null && id != 0 && (plane == 0x7F || (plane == 0x7E && addr >= 0xC800)))
                WriteLog.Add((plane, addr, id));
        }
        if (sa1 && Sa1Write(bank, addr, v)) return;
        if (bank == 0x7E) Ram7E[addr] = v;
        else if (bank == 0x7F) Ram7F[addr] = v;
        else if (addr < 0x2000 && (bank < 0x40 || (bank >= 0x80 && bank < 0xC0))) Ram7E[addr] = v;
        else if (bank < 0x40 || (bank >= 0x80 && bank < 0xC0))
            switch (addr)                                       // the CPU's multiplier and divider
            {
                case 0x4202: mulA = v; break;
                case 0x4203: product = mulA * v; break;
                case 0x4204: dividend = (dividend & 0xFF00) | v; break;
                case 0x4205: dividend = (dividend & 0x00FF) | (v << 8); break;
                case 0x4206:                                    // by 0: quotient $FFFF, remainder the dividend
                    quotient = v == 0 ? 0xFFFF : dividend / v;
                    product = v == 0 ? dividend : dividend % v;
                    break;
                case 0x211B: m7a = (short)(v << 8 | m7Latch); m7Latch = v; break;   // the PPU's signed multiplier
                case 0x211C: m7Product = m7a * (sbyte)v; m7Latch = v; break;
            }
        // everything else (PPU/DMA/etc.) ignored
    }

    // $4216/$4217 hold the last product, or the remainder after a division; $4214/$4215 the quotient.
    private int mulA = 0xFF, product, dividend = 0xFFFF, quotient;
    // $2134-$2136: Mode 7 matrix A (written low then high, through a latch) times $211C's signed byte.
    private int m7a, m7Latch, m7Product;

    private int Read16(int bank, int addr) => Read(bank, addr) | (Read(bank, addr + 1) << 8);
    private void Write16(int bank, int addr, int v)
    { Write(bank, addr, (byte)v); Write(bank, addr + 1, (byte)(v >> 8)); }

    private byte Fetch() { byte b = Read(PBR, PC); PC = (PC + 1) & 0xFFFF; return b; }
    private int Fetch16() { int v = Fetch(); return v | (Fetch() << 8); }

    private void Push(byte v) { Write(0, SP, v); SP = (SP - 1) & 0xFFFF; }
    private byte Pull() { SP = (SP + 1) & 0xFFFF; return Read(0, SP); }
    private void Push16(int v) { Push((byte)(v >> 8)); Push((byte)v); }
    private int Pull16() { int lo = Pull(); return lo | (Pull() << 8); }

    private int P
    {
        get => (CF ? 1 : 0) | (ZF ? 2 : 0) | (XF ? 0x10 : 0) | (M ? 0x20 : 0) | (VF ? 0x40 : 0) | (NF ? 0x80 : 0);
        set { CF = (value & 1) != 0; ZF = (value & 2) != 0; XF = (value & 0x10) != 0; M = (value & 0x20) != 0;
              VF = (value & 0x40) != 0; NF = (value & 0x80) != 0; if (XF) { X &= 0xFF; Y &= 0xFF; } }
    }

    private int MMask => M ? 0xFF : 0xFFFF;
    private int XMask => XF ? 0xFF : 0xFFFF;
    private void SetNZ(int v, int mask) { ZF = (v & mask) == 0; NF = (v & (mask == 0xFF ? 0x80 : 0x8000)) != 0; }

    // Effective address of the current operand as (bank, addr). Immediate handled separately.
    private (int bank, int addr) Ea(int mode)
    {
        switch (mode)
        {
            case 0: { int d = Fetch(); return (0, (DP + d) & 0xFFFF); }                          // dp
            case 1: { int d = Fetch(); return (0, (DP + d + X) & 0xFFFF); }                      // dp,X
            case 2: { int d = Fetch(); return (0, (DP + d + Y) & 0xFFFF); }                      // dp,Y
            case 3: return (DBR, Fetch16());                                                     // abs
            case 4: { int a = Fetch16() + X; return (DBR + (a >> 16), a & 0xFFFF); }             // abs,X
            case 5: { int a = Fetch16() + Y; return (DBR + (a >> 16), a & 0xFFFF); }             // abs,Y
            case 6: { int a = Fetch16(); return (Fetch(), a); }                                  // long
            case 7: { int a = Fetch16(); int b = Fetch(); int t = a + X; return (b + (t >> 16), t & 0xFFFF); } // long,X
            case 8: { int d = Fetch(); int p = (DP + d) & 0xFFFF; return (DBR, Read16(0, p)); }  // (dp)
            case 9: { int d = Fetch(); int p = (DP + d) & 0xFFFF; int t = Read16(0, p) + Y; return (DBR + (t >> 16), t & 0xFFFF); } // (dp),Y
            case 10: { int d = Fetch(); int p = (DP + d) & 0xFFFF; return (Read(0, p + 2), Read16(0, p)); }  // [dp]
            case 11: { int d = Fetch(); int p = (DP + d) & 0xFFFF; int t = Read16(0, p) + Y; return ((Read(0, p + 2) + (t >> 16)) & 0xFF, t & 0xFFFF); } // [dp],Y
            case 12: { int d = Fetch(); int p = (DP + d + X) & 0xFFFF; return (DBR, Read16(0, p)); } // (dp,X)
            case 13: { int d = Fetch(); return (0, (SP + d) & 0xFFFF); }                          // sr,S
            case 14: { int d = Fetch(); int p = (SP + d) & 0xFFFF; int t = Read16(0, p) + Y; return (DBR + (t >> 16), t & 0xFFFF); } // (sr,S),Y
            default: throw new InvalidOperationException();
        }
    }

    private int Load(int mode, int mask)
    {
        var (b, a) = Ea(mode);
        return (mask == 0xFF ? Read(b, a) : Read16(b, a)) & mask;
    }

    /// <summary>Preset the X register (e.g. the sprite slot index) before a call.</summary>
    public void PresetX(int v) => X = v & 0xFFFF;
    public void PresetY(int v) => Y = v & 0xFFFF;

    /// <summary>Preset the register widths a call is entered with. Hijacks placed mid-routine
    /// inherit the host code's REP/SEP state rather than a fresh one — the Map16 def lookup,
    /// for one, is entered with 16-bit index registers already selected and Y = tile*2.</summary>
    public void PresetWidths(bool m8, bool x8)
    { M = m8; XF = x8; if (x8) { X &= 0xFF; Y &= 0xFF; } }

    /// <summary>Preset A/X/Y for a routine that is entered with values in them (a hijack that
    /// receives its argument in A, an index already in Y).</summary>
    public void PresetRegs(int a, int x, int y) { A = a & 0xFFFF; X = x & 0xFFFF; Y = y & 0xFFFF; }

    /// <summary>The accumulator after a call, 16-bit view — for hijacks that return a value.</summary>
    public int Acc => A;

    /// <summary>Every register after a call, for comparing two routines that should behave alike.
    /// PBR says how it came back: $FF from the JSL frame, else through a caller's frame.</summary>
    public (int A, int X, int Y, int P, int SP, int DBR, int PBR) Registers => (A, X, Y, P, SP, DBR, PBR);

    /// <summary>Preset the status flags a call is entered with (widths included).</summary>
    public void PresetP(int p) => P = p;

    /// <summary>Push return frames for callers above the routine — each a JSR's two bytes of
    /// $FFFE — so a routine that drops its own frame and returns to its caller's caller (SMW's
    /// GetDrawInfo off screen) ends at $FFFF too, in its own bank. See <see cref="CallLong"/>'s
    /// <c>anyBank</c>.</summary>
    public void PresetCallerFrames(int count) { for (int i = 0; i < count; i++) Push16(0xFFFE); }

    /// <summary>Preset the data bank register. Bank-1 sprite code runs with DBR=1 in-game
    /// (PHK/PLB in the sprite loop); absolute table reads (SprTilemap etc.) depend on it.</summary>
    public void PresetDbr(int b) => DBR = b & 0xFF;

    /// <summary>Run a JSR to <paramref name="entrySnes"/> until its top-level RTS. Throws on overrun.</summary>
    public void CallNear(int entrySnes, int maxInstructions = 30_000_000)
    {
        int bank = (entrySnes >> 16) & 0xFF;
        PBR = bank; PC = entrySnes & 0xFFFF;
        Push16(0xFFFE);                                     // fake JSR frame: RTS lands on $FFFF
        long budget = maxInstructions;
        while (--budget > 0)
        {
            // Mirror-aware: hijack chains JML into $80+ mirrors (e.g. $82A82E), so the
            // top-level RTS can arrive with PBR = entry bank | $80.
            if (PC == 0xFFFF && (PBR & 0x7F) == (bank & 0x7F)) return;
            Step();
        }
        throw new InvalidOperationException("emulation overran instruction budget");
    }

    /// <summary>Run a JSL to <paramref name="entrySnes"/> until its top-level RTL — or, with
    /// <paramref name="anyBank"/>, until any return lands on $FFFF (a caller frame of
    /// <see cref="PresetCallerFrames"/>). Throws on overrun.</summary>
    public void CallLong(int entrySnes, int maxInstructions = 30_000_000, bool anyBank = false)
    {
        PBR = (entrySnes >> 16) & 0xFF; PC = entrySnes & 0xFFFF;
        Push(0xFF);                                         // fake JSL frame: RTL restores PBR=$FF
        Push16(0xFFFE);                                     // and lands on $FFFF
        long budget = maxInstructions;
        while (--budget > 0)
        {
            if (PC == 0xFFFF && (PBR == 0xFF || anyBank)) return;
            Step();
        }
        throw new InvalidOperationException("emulation overran instruction budget");
    }

    /// <summary>Debug: when set, records every program-bank the emulation executes in.</summary>
    public HashSet<int>? BankTrace;
    /// <summary>Debug: when set, records instruction addresses executed outside the vanilla
    /// banks ($00-$02/$05/$07 and mirrors) — i.e. inside LM/tool-inserted code.</summary>
    public SortedSet<int>? PcHot;

    /// <summary>Debug: the last 64 instruction addresses executed, oldest first.</summary>
    public IEnumerable<int> RecentPcs => Enumerable.Range(0, 64).Select(i => ring[(ringPos + i) & 63]).Where(p => p != 0);
    private readonly int[] ring = new int[64];
    private int ringPos;

    private void Step()
    {
        EachStep?.Invoke();
        ring[ringPos++ & 63] = (PBR << 16) | PC;
        if (sa1 && !onSa1Cpu && (PBR & 0x40) == 0 && PC is 0x1E80 or 0x1E85) { Sa1Call(PC == 0x1E80); return; }
        BankTrace?.Add(PBR);
        if (PcHot is not null && ((PBR & 0x7F) is not (0x00 or 0x01 or 0x05 or 0x07)
                                  && !((PBR & 0x7F) == 0x02 && PC < 0xA7FC)))
            PcHot.Add((PBR << 16) | PC);
        if (StepLog is not null && (PBR & 0x7F) is 0x01 or 0x02 && StepLog.Count < 400)
            StepLog.Add(((PBR << 16) | PC, X, Y));
        byte op = Fetch();
        int m = MMask, xm = XMask, v;
        switch (op)
        {
            // ---- loads/stores ----
            case 0xA9: A = (A & ~m) | (m == 0xFF ? Fetch() : Fetch16()); SetNZ(A, m); break;
            case 0xA5: v = Load(0, m); goto lda; case 0xB5: v = Load(1, m); goto lda;
            case 0xAD: v = Load(3, m); goto lda; case 0xBD: v = Load(4, m); goto lda;
            case 0xB9: v = Load(5, m); goto lda; case 0xAF: v = Load(6, m); goto lda;
            case 0xBF: v = Load(7, m); goto lda; case 0xB2: v = Load(8, m); goto lda;
            case 0xB1: v = Load(9, m); goto lda; case 0xA7: v = Load(10, m); goto lda;
            case 0xB7: v = Load(11, m); goto lda; case 0xA1: v = Load(12, m); goto lda;
            case 0xA3: v = Load(13, m); goto lda; case 0xB3: v = Load(14, m); goto lda;
            lda: A = (A & ~m) | v; SetNZ(A, m); break;

            case 0xA2: X = (xm == 0xFF ? Fetch() : Fetch16()) & xm; SetNZ(X, xm); break;
            case 0xA6: X = Load(0, xm); SetNZ(X, xm); break; case 0xB6: X = Load(2, xm); SetNZ(X, xm); break;
            case 0xAE: X = Load(3, xm); SetNZ(X, xm); break; case 0xBE: X = Load(5, xm); SetNZ(X, xm); break;
            case 0xA0: Y = (xm == 0xFF ? Fetch() : Fetch16()) & xm; SetNZ(Y, xm); break;
            case 0xA4: Y = Load(0, xm); SetNZ(Y, xm); break; case 0xB4: Y = Load(1, xm); SetNZ(Y, xm); break;
            case 0xAC: Y = Load(3, xm); SetNZ(Y, xm); break; case 0xBC: Y = Load(4, xm); SetNZ(Y, xm); break;

            case 0x85: Store(0, A, m); break; case 0x95: Store(1, A, m); break;
            case 0x8D: Store(3, A, m); break; case 0x9D: Store(4, A, m); break;
            case 0x99: Store(5, A, m); break; case 0x8F: Store(6, A, m); break;
            case 0x9F: Store(7, A, m); break; case 0x92: Store(8, A, m); break;
            case 0x91: Store(9, A, m); break; case 0x87: Store(10, A, m); break;
            case 0x97: Store(11, A, m); break; case 0x81: Store(12, A, m); break;
            case 0x83: Store(13, A, m); break; case 0x93: Store(14, A, m); break;
            case 0x86: Store(0, X, xm); break; case 0x96: Store(2, X, xm); break; case 0x8E: Store(3, X, xm); break;
            case 0x84: Store(0, Y, xm); break; case 0x94: Store(1, Y, xm); break; case 0x8C: Store(3, Y, xm); break;
            case 0x64: Store(0, 0, m); break; case 0x74: Store(1, 0, m); break;
            case 0x9C: Store(3, 0, m); break; case 0x9E: Store(4, 0, m); break;

            // ---- arithmetic/logic ----
            case 0x69: Adc(m == 0xFF ? Fetch() : Fetch16(), m); break;
            case 0x65: Adc(Load(0, m), m); break; case 0x75: Adc(Load(1, m), m); break;
            case 0x6D: Adc(Load(3, m), m); break; case 0x7D: Adc(Load(4, m), m); break;
            case 0x79: Adc(Load(5, m), m); break; case 0x6F: Adc(Load(6, m), m); break;
            case 0x7F: Adc(Load(7, m), m); break; case 0x71: Adc(Load(9, m), m); break;
            case 0x67: Adc(Load(10, m), m); break; case 0x77: Adc(Load(11, m), m); break;
            case 0x72: Adc(Load(8, m), m); break;
            // stack-relative, sr,S and (sr,S),Y, for the rest of the ALU
            case 0x63: Adc(Load(13, m), m); break; case 0x73: Adc(Load(14, m), m); break;
            case 0xE3: Sbc(Load(13, m), m); break; case 0xF3: Sbc(Load(14, m), m); break;
            case 0x23: AndM(Load(13, m), m); break; case 0x33: AndM(Load(14, m), m); break;
            case 0x13: OraM(Load(14, m), m); break;
            case 0x43: EorM(Load(13, m), m); break; case 0x53: EorM(Load(14, m), m); break;
            case 0xC3: Cmp(A & m, Load(13, m), m); break; case 0xD3: Cmp(A & m, Load(14, m), m); break;
            case 0xE9: Sbc(m == 0xFF ? Fetch() : Fetch16(), m); break;
            case 0xE5: Sbc(Load(0, m), m); break; case 0xF5: Sbc(Load(1, m), m); break;
            case 0xED: Sbc(Load(3, m), m); break; case 0xFD: Sbc(Load(4, m), m); break;
            case 0xF9: Sbc(Load(5, m), m); break; case 0xEF: Sbc(Load(6, m), m); break;
            case 0xFF: Sbc(Load(7, m), m); break; case 0xF1: Sbc(Load(9, m), m); break;
            case 0xE7: Sbc(Load(10, m), m); break; case 0xF7: Sbc(Load(11, m), m); break;
            case 0x29: A = (A & ~m) | ((A & m) & (m == 0xFF ? Fetch() : Fetch16())); SetNZ(A, m); break;
            case 0x25: AndM(Load(0, m), m); break; case 0x35: AndM(Load(1, m), m); break;
            case 0x2D: AndM(Load(3, m), m); break; case 0x3D: AndM(Load(4, m), m); break;
            case 0x39: AndM(Load(5, m), m); break; case 0x2F: AndM(Load(6, m), m); break;
            case 0x3F: AndM(Load(7, m), m); break; case 0x31: AndM(Load(9, m), m); break;
            case 0x27: AndM(Load(10, m), m); break; case 0x37: AndM(Load(11, m), m); break;
            case 0x09: A = (A & ~m) | ((A & m) | (m == 0xFF ? Fetch() : Fetch16())); SetNZ(A, m); break;
            case 0x05: OraM(Load(0, m), m); break; case 0x15: OraM(Load(1, m), m); break; case 0x03: OraM(Load(13, m), m); break;
            case 0x0D: OraM(Load(3, m), m); break; case 0x1D: OraM(Load(4, m), m); break;
            case 0x19: OraM(Load(5, m), m); break; case 0x0F: OraM(Load(6, m), m); break;
            case 0x1F: OraM(Load(7, m), m); break; case 0x11: OraM(Load(9, m), m); break;
            case 0x07: OraM(Load(10, m), m); break; case 0x17: OraM(Load(11, m), m); break;
            case 0x49: A = (A & ~m) | ((A & m) ^ (m == 0xFF ? Fetch() : Fetch16())); SetNZ(A, m); break;
            case 0x45: EorM(Load(0, m), m); break; case 0x4D: EorM(Load(3, m), m); break;
            case 0x5D: EorM(Load(4, m), m); break; case 0x59: EorM(Load(5, m), m); break;
            case 0x4F: EorM(Load(6, m), m); break; case 0x51: EorM(Load(9, m), m); break;
            case 0x55: EorM(Load(1, m), m); break; case 0x5F: EorM(Load(7, m), m); break;
            case 0x47: EorM(Load(10, m), m); break; case 0x57: EorM(Load(11, m), m); break;
            // (dp) and (dp,X): the SA-1 Pack's sprite code reaches its moved tables through
            // direct-page pointers ($B4/$CC/$EE), e.g. SBC ($EE) in the off-screen checks.
            case 0x12: OraM(Load(8, m), m); break; case 0x01: OraM(Load(12, m), m); break;
            case 0x32: AndM(Load(8, m), m); break; case 0x21: AndM(Load(12, m), m); break;
            case 0x52: EorM(Load(8, m), m); break; case 0x41: EorM(Load(12, m), m); break;
            case 0x61: Adc(Load(12, m), m); break;
            case 0xD2: Cmp(A & m, Load(8, m), m); break; case 0xC1: Cmp(A & m, Load(12, m), m); break;
            case 0xF2: Sbc(Load(8, m), m); break; case 0xE1: Sbc(Load(12, m), m); break;

            case 0xC9: Cmp(A & m, m == 0xFF ? Fetch() : Fetch16(), m); break;
            case 0xC5: Cmp(A & m, Load(0, m), m); break; case 0xD5: Cmp(A & m, Load(1, m), m); break;
            case 0xCD: Cmp(A & m, Load(3, m), m); break; case 0xDD: Cmp(A & m, Load(4, m), m); break;
            case 0xD9: Cmp(A & m, Load(5, m), m); break; case 0xCF: Cmp(A & m, Load(6, m), m); break;
            case 0xDF: Cmp(A & m, Load(7, m), m); break; case 0xD1: Cmp(A & m, Load(9, m), m); break;
            case 0xC7: Cmp(A & m, Load(10, m), m); break; case 0xD7: Cmp(A & m, Load(11, m), m); break;
            case 0xE0: Cmp(X, xm == 0xFF ? Fetch() : Fetch16(), xm); break;
            case 0xE4: Cmp(X, Load(0, xm), xm); break; case 0xEC: Cmp(X, Load(3, xm), xm); break;
            case 0xC0: Cmp(Y, xm == 0xFF ? Fetch() : Fetch16(), xm); break;
            case 0xC4: Cmp(Y, Load(0, xm), xm); break; case 0xCC: Cmp(Y, Load(3, xm), xm); break;
            case 0x89: { int imm = m == 0xFF ? Fetch() : Fetch16(); ZF = ((A & m) & imm) == 0; break; }  // BIT #
            case 0x24: Bit(Load(0, m), m); break; case 0x2C: Bit(Load(3, m), m); break;
            case 0x34: Bit(Load(1, m), m); break; case 0x3C: Bit(Load(4, m), m); break;

            // ---- read-modify-write ----
            case 0x0A: A = (A & ~m) | Asl(A & m, m); break;
            case 0x06: Rmw(0, x2 => Asl(x2, m)); break; case 0x16: Rmw(1, x2 => Asl(x2, m)); break;
            case 0x0E: Rmw(3, x2 => Asl(x2, m)); break; case 0x1E: Rmw(4, x2 => Asl(x2, m)); break;
            case 0x4A: A = (A & ~m) | Lsr(A & m, m); break;
            case 0x46: Rmw(0, x2 => Lsr(x2, m)); break; case 0x56: Rmw(1, x2 => Lsr(x2, m)); break;
            case 0x4E: Rmw(3, x2 => Lsr(x2, m)); break; case 0x5E: Rmw(4, x2 => Lsr(x2, m)); break;
            case 0x2A: A = (A & ~m) | Rol(A & m, m); break;
            case 0x26: Rmw(0, x2 => Rol(x2, m)); break; case 0x2E: Rmw(3, x2 => Rol(x2, m)); break;
            case 0x36: Rmw(1, x2 => Rol(x2, m)); break; case 0x3E: Rmw(4, x2 => Rol(x2, m)); break;
            case 0x6A: A = (A & ~m) | Ror(A & m, m); break;
            case 0x66: Rmw(0, x2 => Ror(x2, m)); break; case 0x6E: Rmw(3, x2 => Ror(x2, m)); break;
            case 0x76: Rmw(1, x2 => Ror(x2, m)); break; case 0x7E: Rmw(4, x2 => Ror(x2, m)); break;
            case 0x1A: A = (A & ~m) | ((A + 1) & m); SetNZ(A, m); break;
            case 0x3A: A = (A & ~m) | ((A - 1) & m); SetNZ(A, m); break;
            case 0xE6: Rmw(0, x2 => { x2 = (x2 + 1) & m; SetNZ(x2, m); return x2; }); break;
            case 0xEE: Rmw(3, x2 => { x2 = (x2 + 1) & m; SetNZ(x2, m); return x2; }); break;
            case 0xF6: Rmw(1, x2 => { x2 = (x2 + 1) & m; SetNZ(x2, m); return x2; }); break;
            case 0xFE: Rmw(4, x2 => { x2 = (x2 + 1) & m; SetNZ(x2, m); return x2; }); break;
            case 0xC6: Rmw(0, x2 => { x2 = (x2 - 1) & m; SetNZ(x2, m); return x2; }); break;
            case 0xCE: Rmw(3, x2 => { x2 = (x2 - 1) & m; SetNZ(x2, m); return x2; }); break;
            case 0xD6: Rmw(1, x2 => { x2 = (x2 - 1) & m; SetNZ(x2, m); return x2; }); break;
            case 0xDE: Rmw(4, x2 => { x2 = (x2 - 1) & m; SetNZ(x2, m); return x2; }); break;
            case 0xE8: X = (X + 1) & xm; SetNZ(X, xm); break; case 0xCA: X = (X - 1) & xm; SetNZ(X, xm); break;
            case 0xC8: Y = (Y + 1) & xm; SetNZ(Y, xm); break; case 0x88: Y = (Y - 1) & xm; SetNZ(Y, xm); break;
            case 0x04: Rmw(0, x2 => { ZF = ((A & m) & x2) == 0; return x2 | (A & m); }); break;   // TSB
            case 0x0C: Rmw(3, x2 => { ZF = ((A & m) & x2) == 0; return x2 | (A & m); }); break;
            case 0x14: Rmw(0, x2 => { ZF = ((A & m) & x2) == 0; return x2 & ~(A & m); }); break;  // TRB
            case 0x1C: Rmw(3, x2 => { ZF = ((A & m) & x2) == 0; return x2 & ~(A & m); }); break;

            // ---- transfers ----
            case 0xAA: X = A & xm; SetNZ(X, xm); break; case 0x8A: A = (A & ~m) | (X & m); SetNZ(A, m); break;
            case 0xA8: Y = A & xm; SetNZ(Y, xm); break; case 0x98: A = (A & ~m) | (Y & m); SetNZ(A, m); break;
            case 0x9B: Y = X & xm; SetNZ(Y, xm); break; case 0xBB: X = Y & xm; SetNZ(X, xm); break;
            case 0xEB: A = ((A & 0xFF) << 8) | ((A >> 8) & 0xFF); SetNZ(A, 0xFF); break;   // XBA
            case 0x5B: DP = A & 0xFFFF; break; case 0x7B: A = DP; SetNZ(A, 0xFFFF); break;
            case 0x1B: SP = XF ? (0x0100 | (A & 0xFF)) : (A & 0xFFFF); break;
            case 0x3B: A = SP; SetNZ(A, 0xFFFF); break;
            case 0x9A: SP = XF ? (0x0100 | (X & 0xFF)) : X; break; case 0xBA: X = SP & xm; SetNZ(X, xm); break;

            // ---- stack ----
            case 0x48: if (M) Push((byte)A); else Push16(A); break;
            case 0x68: if (M) { A = (A & ~0xFF) | Pull(); SetNZ(A, 0xFF); } else { A = Pull16(); SetNZ(A, 0xFFFF); } break;
            case 0xDA: if (XF) Push((byte)X); else Push16(X); break;
            case 0xFA: X = XF ? Pull() : Pull16(); SetNZ(X, xm); break;
            case 0x5A: if (XF) Push((byte)Y); else Push16(Y); break;
            case 0x7A: Y = XF ? Pull() : Pull16(); SetNZ(Y, xm); break;
            case 0x08: Push((byte)P); break; case 0x28: P = Pull(); break;
            case 0x8B: Push((byte)DBR); break; case 0xAB: DBR = Pull(); SetNZ(DBR, 0xFF); break;
            case 0x4B: Push((byte)PBR); break;
            case 0x0B: Push16(DP); break; case 0x2B: DP = Pull16(); SetNZ(DP, 0xFFFF); break;
            case 0xF4: Push16(Fetch16()); break;                                              // PEA
            case 0xD4: { int d = Fetch(); Push16(Read16(0, (DP + d) & 0xFFFF)); } break;      // PEI
            case 0x62: { int d = Fetch16(); Push16((PC + d) & 0xFFFF); } break;               // PER

            // ---- flow ----
            case 0x4C: PC = Fetch16(); break;
            case 0x5C: { int a = Fetch16(); PBR = Fetch(); PC = a; } break;
            case 0x6C: { int a = Fetch16(); PC = Read16(0, a); } break;
            case 0x7C: { int a = (Fetch16() + X) & 0xFFFF; PC = Read16(PBR, a); } break;
            case 0xDC: { int a = Fetch16(); PC = Read16(0, a); PBR = Read(0, a + 2); } break;
            case 0x20: { int a = Fetch16(); Push16((PC - 1) & 0xFFFF); PC = a; } break;
            case 0xFC: { int a = (Fetch16() + X) & 0xFFFF; Push16((PC - 1) & 0xFFFF); PC = Read16(PBR, a); } break;
            case 0x22: { int a = Fetch16(); int b = Fetch(); Push((byte)PBR); Push16((PC - 1) & 0xFFFF); PBR = b; PC = a; } break;
            case 0x60: PC = (Pull16() + 1) & 0xFFFF; break;
            case 0x6B: { int a = Pull16(); PBR = Pull(); PC = (a + 1) & 0xFFFF; } break;
            case 0x40: P = Pull(); PC = Pull16(); PBR = Pull(); break;                         // RTI (native)
            case 0x80: Branch(true); break;
            case 0x82: { int d = Fetch16(); PC = (PC + (short)d) & 0xFFFF; } break;            // BRL
            case 0x10: Branch(!NF); break; case 0x30: Branch(NF); break;
            case 0x50: Branch(!VF); break; case 0x70: Branch(VF); break;
            case 0x90: Branch(!CF); break; case 0xB0: Branch(CF); break;
            case 0xD0: Branch(!ZF); break; case 0xF0: Branch(ZF); break;

            // ---- flags ----
            case 0x18: CF = false; break; case 0x38: CF = true; break;
            case 0x58: case 0x78: case 0xD8: case 0xF8: case 0xEA: break;                      // CLI/SEI/CLD/SED/NOP
            case 0xB8: VF = false; break;
            case 0xC2: P &= ~Fetch(); break; case 0xE2: P |= Fetch(); break;
            case 0xFB: break;                                                                  // XCE (stay native)

            case 0x54: case 0x44:                                                              // MVN/MVP
            {
                int dst = Fetch(), src = Fetch();
                DBR = dst;
                int count = (A & 0xFFFF) + 1;
                int step = op == 0x54 ? 1 : -1;
                while (count-- > 0)
                {
                    Write(dst, Y & 0xFFFF, Read(src, X & 0xFFFF));
                    X = (X + step) & 0xFFFF; Y = (Y + step) & 0xFFFF;
                }
                A = 0xFFFF;
                break;
            }

            default:
                throw new NotSupportedException($"opcode {op:X2} at {PBR:X2}:{(PC - 1) & 0xFFFF:X4}");
        }
    }

    private void Store(int mode, int val, int mask)
    {
        var (b, a) = Ea(mode);
        if (mask == 0xFF) Write(b, a, (byte)val); else Write16(b, a, val);
    }

    private void Rmw(int mode, Func<int, int> f)
    {
        var (b, a) = Ea(mode);
        if (M) Write(b, a, (byte)f(Read(b, a)));
        else Write16(b, a, f(Read16(b, a)));
    }

    private void Branch(bool take) { sbyte d = (sbyte)Fetch(); if (take) PC = (PC + d) & 0xFFFF; }

    private void Adc(int operand, int mask)
    {
        int a = A & mask, r = a + operand + (CF ? 1 : 0);
        int sign = mask == 0xFF ? 0x80 : 0x8000;
        VF = (~(a ^ operand) & (a ^ r) & sign) != 0;
        CF = r > mask;
        A = (A & ~mask) | (r & mask); SetNZ(A, mask);
    }

    private void Sbc(int operand, int mask) => Adc(~operand & mask, mask);

    private void Cmp(int reg, int operand, int mask)
    { int r = (reg & mask) - operand; CF = r >= 0; SetNZ(r & mask, mask); }

    private void AndM(int v2, int mask) { A = (A & ~mask) | ((A & mask) & v2); SetNZ(A, mask); }
    private void OraM(int v2, int mask) { A = (A & ~mask) | ((A & mask) | v2); SetNZ(A, mask); }
    private void EorM(int v2, int mask) { A = (A & ~mask) | ((A & mask) ^ v2); SetNZ(A, mask); }
    private void Bit(int v2, int mask)
    {
        ZF = ((A & mask) & v2) == 0;
        NF = (v2 & (mask == 0xFF ? 0x80 : 0x8000)) != 0;
        VF = (v2 & (mask == 0xFF ? 0x40 : 0x4000)) != 0;
    }

    private int Asl(int v2, int mask) { CF = (v2 & (mask == 0xFF ? 0x80 : 0x8000)) != 0; v2 = (v2 << 1) & mask; SetNZ(v2, mask); return v2; }
    private int Lsr(int v2, int mask) { CF = (v2 & 1) != 0; v2 = (v2 >> 1) & mask; SetNZ(v2, mask); return v2; }
    private int Rol(int v2, int mask) { bool c = CF; CF = (v2 & (mask == 0xFF ? 0x80 : 0x8000)) != 0; v2 = ((v2 << 1) | (c ? 1 : 0)) & mask; SetNZ(v2, mask); return v2; }
    private int Ror(int v2, int mask) { bool c = CF; CF = (v2 & 1) != 0; v2 = ((v2 >> 1) | (c ? (mask == 0xFF ? 0x80 : 0x8000) : 0)) & mask; SetNZ(v2, mask); return v2; }
}
