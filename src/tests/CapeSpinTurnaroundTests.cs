using Xunit;

namespace PipeDream.Tests;

/// <summary>Run the bundled patch's actual hooks with the game's timer and animation inputs.</summary>
public class CapeSpinTurnaroundTests
{
    private const int Start = 0x00D076, Direction = 0x00CF3D;
    private const int Facing = 0x7E0076, Flight = 0x7E1407, Timer = 0x7E14A6, Sound = 0x7E1DFC;

    [AsarFact]
    public void repeats_keep_the_original_target_and_deadline_even_if_flight_ends_in_midair()
    {
        foreach (bool sa1 in new[] { false, true })
        {
            var (cpu, animate) = Install(sa1);
            for (byte facing = 0; facing <= 1; facing++)
            {
                cpu.At(Facing) = facing;
                cpu.At(Flight) = 3;
                cpu.CallNear(Start, 50);
                Assert.Equal(18, cpu.At(Timer));
                Assert.Equal(4, cpu.At(Sound));
                cpu.At(Sound) = 0;

                for (int tick = 18; tick >= 1; tick--)
                {
                    if (tick == 9) cpu.At(Flight) = 0;
                    if (tick < 18)
                    {
                        cpu.At(Timer)--;
                        cpu.CallNear(Start, 50);
                        Assert.Equal(tick, cpu.At(Timer));
                        Assert.Equal(0, cpu.At(Sound));
                    }
                    // Force the table to disagree with the target on the last tick.
                    int frame = facing ^ ((tick >> 2) & 1);
                    cpu.PresetRegs(frame, 7, 0);
                    cpu.CallLong(animate, 50);
                    Assert.Equal(tick == 1 ? 1 - facing : frame, cpu.At(Facing));
                    Assert.Equal(7, cpu.Registers.X);
                    Assert.Equal(2, cpu.Registers.Y);
                }
                Assert.Equal(0, cpu.At(Timer));
            }
        }
    }

    [AsarFact]
    public void landing_damage_and_power_loss_cancel_the_turn_even_if_mario_recovers_before_the_last_tick()
    {
        foreach (var (address, value) in new[] { (0x7E0072, 0), (0x7E140D, 1), (0x7E0019, 0) })
        {
            var (cpu, animate) = Install(false);
            cpu.At(Flight) = 3;
            cpu.CallNear(Start, 50);
            byte previous = cpu.At(address);
            cpu.At(address) = (byte)value;
            cpu.CallLong(animate, 50);
            cpu.At(address) = previous;
            CheckVanillaFinish(cpu, animate);
        }
    }

    [AsarFact]
    public void ordinary_spins_can_restart_and_taking_off_does_not_force_a_turn()
    {
        var (cpu, animate) = Install(false);
        cpu.CallNear(Start, 50);
        cpu.At(Timer) = 5;
        cpu.CallNear(Start, 50);
        Assert.Equal(18, cpu.At(Timer));
        cpu.At(Flight) = 3;
        CheckVanillaFinish(cpu, animate);
    }

    private static void CheckVanillaFinish(Cpu65816 cpu, int animate)
    {
        cpu.At(Timer) = 1;
        cpu.PresetRegs(0, 0, 0);
        cpu.CallLong(animate, 50);
        Assert.Equal(0, cpu.At(Facing));
        Assert.Equal(1, cpu.At(Timer));
    }

    private static (Cpu65816 Cpu, int Animate) Install(bool sa1)
    {
        var rom = TestRom.Create(size: sa1 ? 0x400000 : 0x100000);
        if (sa1) rom.Data[0x7FD5] = 0x23;
        byte[] start = [0xA9, 0x12, 0x8D, 0xA6, (byte)(sa1 ? 0x74 : 0x14),
                        0xA9, 0x04, 0x8D, 0xFC, (byte)(sa1 ? 0x7D : 0x1D), 0x60];
        start.CopyTo(rom.Data, rom.FileOffset(Start));
        byte[] direction = [0x85, 0x76, 0xA4, 0x19];
        direction.CopyTo(rom.Data, rom.FileOffset(Direction));
        var patch = BundledPatch.All.Single(p => p.Name == "cape-spin-turnaround.asm");
        var result = PatchInsert.Apply(rom, new() { Name = patch.Name, Source = patch.Source });
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Equal(0x22, rom.ReadByte(Direction));
        var cpu = new Cpu65816(rom);
        cpu.At(0x7E0019) = 2;
        cpu.At(0x7E0072) = 11;
        return (cpu, rom.ReadValue(Direction + 1, 3));
    }
}
