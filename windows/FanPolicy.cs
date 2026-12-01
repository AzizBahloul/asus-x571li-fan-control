// SPDX-License-Identifier: GPL-2.0-only
namespace AsusX571Fan;

internal enum FanMode { Auto, Silence, Performance }

internal static class FanPolicy
{
    internal static int? Duty(FanMode mode, int? cpu, int? gpu)
    {
        if (mode == FanMode.Performance)
            return 255;
        if (mode != FanMode.Silence || cpu is null || gpu is null)
            return null;
        int hottest = Math.Max(cpu.Value, gpu.Value);
        return hottest switch { < 60 => 0, < 70 => 102, _ => null };
    }
}
