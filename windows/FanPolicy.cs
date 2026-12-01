// SPDX-License-Identifier: GPL-2.0-only
namespace AsusX571Fan;

internal enum FanMode { Firmware, Auto, Silence, Performance }

internal sealed class FanPolicy
{
    private long? aboveSince;
    private bool cooling;

    internal void Reset()
    {
        aboveSince = null;
        cooling = false;
    }

    internal int? Duty(FanMode mode, int? cpu, int? gpu, long now)
    {
        if (mode == FanMode.Performance)
            return 255;
        if (mode == FanMode.Firmware || cpu is null || gpu is null)
        {
            Reset();
            return null;
        }

        int hottest = Math.Max(cpu.Value, gpu.Value);
        if (mode == FanMode.Silence)
            return hottest switch { < 60 => 0, < 70 => 102, _ => null };

        if (hottest >= 80)
        {
            cooling = true;
            return 255;
        }
        if (hottest < 65)
            cooling = false;
        if (cooling)
            return 102;
        if (hottest <= 70)
        {
            aboveSince = null;
            return 0;
        }
        aboveSince ??= now;
        cooling = now - aboveSince.Value >= 10_000;
        return cooling ? 102 : 0;
    }
}
