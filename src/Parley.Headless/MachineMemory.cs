using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Parley.Headless;

/// <summary>How much memory this machine can still give out.</summary>
/// <param name="FreeBytes">What is left to give.</param>
/// <param name="TotalBytes">The most it can give.</param>
/// <remarks>
/// <b>On Windows this is what the system can still promise, not free RAM.</b> A program fails when a promise is refused, and
/// that happened on 2026-12-25 with 17 GB of RAM free. Reading it starts no process, because it is read when little is left.
/// </remarks>
public readonly record struct MachineMemory(long FreeBytes, long TotalBytes)
{
    /// <summary>The RAM this machine has. For a person to see: no decision goes by it.</summary>
    public long RamBytes { get; init; }

    /// <summary>The RAM no program is using, which is what the system's own tools show as available. No decision goes by it either.</summary>
    public long AvailableRamBytes { get; init; }

    /// <summary>Reads this machine's memory now.</summary>
    /// <returns>The reading, or null where it cannot be read: then nothing may be held for it.</returns>
    public static MachineMemory? Read()
    {
        if (OperatingSystem.IsWindows())
        {
            return ReadWindows();
        }

        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        try
        {
            return ParseLinux(File.ReadLines("/proc/meminfo"));
        }
        catch (Exception unread) when (unread is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Reads the lines of Linux's <c>/proc/meminfo</c>.</summary>
    /// <param name="lines">The lines.</param>
    /// <returns>The reading, or null when a line it needs is missing.</returns>
    internal static MachineMemory? ParseLinux(IEnumerable<string> lines)
    {
        long? available = null, total = null;
        long swapFree = 0, swapTotal = 0;

        foreach (var line in lines)
        {
            var parts = line.Split((char[])[' ', ':'], StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length < 2 || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var kib))
            {
                continue;
            }

            switch (parts[0])
            {
                case "MemAvailable": available = kib * 1024; break;
                case "MemTotal": total = kib * 1024; break;
                case "SwapFree": swapFree = kib * 1024; break;
                case "SwapTotal": swapTotal = kib * 1024; break;
                default: break;
            }
        }

        return available is { } free && total is { } all
            ? new MachineMemory(free + swapFree, all + swapTotal) { RamBytes = all, AvailableRamBytes = free }
            : null;
    }

    [SupportedOSPlatform("windows")]
    private static MachineMemory? ReadWindows()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };

        return GlobalMemoryStatusEx(ref status)
            ? new MachineMemory((long)status.AvailableToPromise, (long)status.PromiseLimit)
            {
                RamBytes = (long)status.TotalRam,
                AvailableRamBytes = (long)status.AvailableRam,
            }
            : null;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    // MEMORYSTATUSEX, in Windows' own order. Its "page file" fields are the commit limit and what is left of it.
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint Load;
        public ulong TotalRam;
        public ulong AvailableRam;
        public ulong PromiseLimit;
        public ulong AvailableToPromise;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }
}

/// <summary>The amounts of free memory at which new work is held and let through. Work that runs is left alone.</summary>
/// <param name="HoldBelow">Under this, new work waits.</param>
/// <remarks>
/// Work is let through at a quarter more than it is held at, so a machine hovering at the limit does not flap.
/// </remarks>
public readonly record struct MemoryLimits(long HoldBelow)
{
    private const long Gibibyte = 1L << 30;

    /// <summary>What must be free before waiting work goes on.</summary>
    public long ReleaseAt => HoldBelow + (HoldBelow / 4);

    /// <summary>The limits for a machine nobody set any for.</summary>
    /// <param name="totalBytes">The most memory the machine can give out.</param>
    /// <returns>
    /// A tenth of it or 4 GB, whichever is more, but never over a quarter: on a small machine 4 GB might never be free, and
    /// everything would wait for ever.
    /// </returns>
    public static MemoryLimits For(long totalBytes)
    {
        return new MemoryLimits(Math.Min(Math.Max(totalBytes / 10, 4 * Gibibyte), totalBytes / 4));
    }

    /// <summary>The variable a person sets on a machine to choose the amount themselves.</summary>
    public const string Variable = "PARLEY_HOLD_BELOW_GB";

    /// <summary>Reads what a person set in <see cref="Variable"/>.</summary>
    /// <param name="value">Gigabytes free under which new work waits, 0 to hold nothing, or null or empty for the usual amount.</param>
    /// <returns>How to get the limits, and what is wrong with the value when it was not used.</returns>
    /// <remarks>No more than half the machine's memory: above that, work might wait for ever.</remarks>
    public static (Func<long, MemoryLimits> Limits, string? Problem) Read(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return (For, null);
        }

        return double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var gigabytes) && gigabytes <= 1 << 20
            ? (total => new MemoryLimits(Math.Min((long)(gigabytes * Gibibyte), total / 2)), null)
            : (For, $"{Variable} is not a number of gigabytes, so the usual amount is used.");
    }
}
