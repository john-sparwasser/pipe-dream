namespace PipeDream.Music;

/// <summary>
/// What SMW itself uploads to the SPC700, read from a ROM. Its 20 samples are the ones AddmusicK ships as
/// <c>samples/default/*.brr</c> (the same bytes, checked in <c>MusicLayoutTests</c>), so a project needs no AddmusicK folder for them.
/// </summary>
public static class SmwSound
{
    /// <summary>SMW's sample upload: a directory of 20 entries at ARAM $8000, the sample data from $8100.</summary>
    public const int SampleStream = 0x0F8000;
    private const int SampleDirectory = 0x8000, SampleCount = 20;

    /// <summary>What AddmusicK's library calls those samples, in order. Songs name them as default/... or optimized/...</summary>
    internal static readonly string[] StockNames =
    [
        "00 SMW @0.brr", "01 SMW @1.brr", "02 SMW @2.brr", "03 SMW @3.brr", "04 SMW @4.brr", "05 SMW @8.brr", "06 SMW @22.brr",
        "07 SMW @5.brr", "08 SMW @6.brr", "09 SMW @7.brr", "0A SMW @9.brr", "0B SMW @10.brr", "0C SMW @13.brr", "0D SMW @14.brr",
        "0E SMW @29.brr", "0F SMW @21.brr", "10 SMW @12.brr", "11 SMW @17.brr", "12 SMW @15.brr", "13 SMW Thunder.brr",
    ];

    /// <summary>Which of SMW's samples a path in AddmusicK's library names, or -1. Its optimized/ files are shortened copies that are
    /// not ours to ship, so SMW's own stands in: the same pitch, more bytes.</summary>
    internal static int StockIndex(string path)
        => path.Split('/') is [.., var folder, var file] && folder.ToLowerInvariant() is "default" or "optimized"
           ? Array.FindIndex(StockNames, n => n.Equals(file, StringComparison.OrdinalIgnoreCase)) : -1;

    /// <summary>The ARAM the upload stream at <paramref name="snes"/> fills: blocks of length, destination and data, ended by a
    /// length of 0. The stream runs on through bank boundaries as the file does (LoROM banks are contiguous there).</summary>
    public static byte[] Upload(Rom rom, int snes)
    {
        var ram = new byte[0x10000];
        int o = rom.FileOffset(snes);
        while (o + 4 <= rom.Data.Length)
        {
            int n = rom.Data[o] | rom.Data[o + 1] << 8, dest = rom.Data[o + 2] | rom.Data[o + 3] << 8;
            if (n == 0) break;
            if (o + 4 + n > rom.Data.Length || dest + n > 0x10000) throw new InvalidDataException($"SMW's SPC upload at {snes:X6} runs off the end");
            Array.Copy(rom.Data, o + 4, ram, dest, n);
            o += 4 + n;
        }
        return ram;
    }

    /// <summary>SMW's sound engine, effects and samples as the game uploads them at power-on (engine, effect data and tables from
    /// $0E8000, samples from $0F8000): an ARAM image that starts at $0500 and plays SMW's sound effects from its ports.</summary>
    public static byte[] VanillaAram(Rom rom)
    {
        var ram = Upload(rom, EngineStream);
        var samples = Upload(rom, SampleStream);
        Array.Copy(samples, 0x8000, ram, 0x8000, 0x8000);
        return ram;
    }

    /// <summary>SMW's own sound effects from the ROM, each as its bytecode (from its pointer to the next one up: effects that share
    /// a pointer share an array, so they share bytes when placed). $1DF9's table is at ARAM $5681 (effects 1-$2A), $1DFC's at
    /// $5619 (1-$2C), the data after them up to $5FDB.</summary>
    public static SoundEffects Effects(Rom rom, byte[] instruments)
    {
        var ram = Upload(rom, EngineStream);
        const int dataEnd = 0x5FDB;
        int Ptr(int table, int i) => ram[table + 2 * i] | ram[table + 2 * i + 1] << 8;
        var t9 = Enumerable.Range(0, 0x2B).Select(i => i == 0 ? 0 : Ptr(0x5681, i)).ToList();
        var tC = Enumerable.Range(0, 0x2D).Select(i => i == 0 ? 0 : Ptr(0x5619, i)).ToList();
        var starts = t9.Concat(tC).Where(p => p is >= 0x561B and < dataEnd).Distinct().Order().ToList();
        var bytes = new Dictionary<int, byte[]>();
        for (int i = 0; i < starts.Count; i++) bytes[starts[i]] = ram[starts[i]..(i + 1 < starts.Count ? starts[i + 1] : dataEnd)];
        IReadOnlyList<byte[]?> Port(List<int> table) => table.Select(p => bytes.GetValueOrDefault(p)).ToList();
        return new SoundEffects(instruments, Port(t9), Port(tC));
    }

    /// <summary>SMW's sound engine upload: code at $0500, sound-effect instruments and data at $5570, and more.</summary>
    public const int EngineStream = 0x0E8000;
    public const int VanillaEntry = 0x0500;

    /// <summary>SMW's samples in AddmusicK's .brr form (a two-byte loop offset, then the BRR blocks up to the one marked last),
    /// in directory order: index i is what <c>#default</c> calls sample i.</summary>
    public static List<byte[]> StockSamples(Rom rom)
    {
        var ram = Upload(rom, SampleStream);
        var samples = new List<byte[]>(SampleCount);
        for (int i = 0; i < SampleCount; i++)
        {
            int start = ram[SampleDirectory + 4 * i] | ram[SampleDirectory + 4 * i + 1] << 8;
            int loop = ram[SampleDirectory + 4 * i + 2] | ram[SampleDirectory + 4 * i + 3] << 8;
            int end = start;
            while ((ram[end] & 1) == 0)
            {
                end += 9;
                if (end + 9 > 0x10000) throw new InvalidDataException($"SMW's sample {i} has no end block");
            }
            end += 9;
            var brr = new byte[2 + end - start];
            brr[0] = (byte)(loop - start); brr[1] = (byte)((loop - start) >> 8);
            Array.Copy(ram, start, brr, 2, end - start);
            samples.Add(brr);
        }
        return samples;
    }
}
