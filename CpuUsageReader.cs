using System;

namespace TurboPC_App;

internal sealed class CpuUsageReader
{
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasPrevious;

    public double Read()
    {
        if (!NativeMethods.GetSystemTimes(out var idle, out var kernel, out var user))
        {
            return 0;
        }

        ulong idleTime = idle.ToUInt64();
        ulong kernelTime = kernel.ToUInt64();
        ulong userTime = user.ToUInt64();

        if (!_hasPrevious)
        {
            _prevIdle = idleTime;
            _prevKernel = kernelTime;
            _prevUser = userTime;
            _hasPrevious = true;
            return 0;
        }

        ulong idleDelta = idleTime - _prevIdle;
        ulong kernelDelta = kernelTime - _prevKernel;
        ulong userDelta = userTime - _prevUser;

        _prevIdle = idleTime;
        _prevKernel = kernelTime;
        _prevUser = userTime;

        // El tiempo de kernel incluye el tiempo inactivo (idle).
        ulong total = kernelDelta + userDelta;
        if (total == 0)
        {
            return 0;
        }

        double busy = (double)(total - idleDelta) / total * 100.0;
        return Math.Clamp(busy, 0.0, 100.0);
    }
}
