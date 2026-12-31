using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Parley.Headless;

/// <summary>One process, as the system lists it.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Parent">The id of what started it.</param>
/// <param name="Name">Its program's file name.</param>
public readonly record struct ListedProcess(int Id, int Parent, string Name);

/// <summary>The processes of this machine, and what a process and all it started have reserved.</summary>
/// <remarks><b>It starts no process</b>, because it is read when little memory is left (SPEC.md §11.6).</remarks>
public static class ProcessTree
{
    /// <summary>Lists every process.</summary>
    /// <returns>The processes, or null where they cannot be listed: then nothing may be measured.</returns>
    public static IReadOnlyList<ListedProcess>? List() =>
        OperatingSystem.IsWindows() ? ListWindows()
        : OperatingSystem.IsLinux() ? ListLinux()
        : null;

    /// <summary>A process and everything it started that is still there, and what those started.</summary>
    /// <param name="listed">The processes.</param>
    /// <param name="root">The process.</param>
    /// <returns>Their ids, the process itself first.</returns>
    /// <remarks>Each is taken once. A parent's id may have been given to a newer process, so what is listed need not be a tree.</remarks>
    public static IReadOnlyList<int> Under(IReadOnlyList<ListedProcess> listed, int root)
    {
        ArgumentNullException.ThrowIfNull(listed);

        var children = listed.ToLookup(process => process.Parent, process => process.Id);
        var found = new List<int> { root };
        var seen = new HashSet<int> { root };

        for (var at = 0; at < found.Count; at++)
        {
            found.AddRange(children[found[at]].Where(seen.Add));
        }

        return found;
    }

    /// <summary>What a process has reserved for itself alone.</summary>
    /// <param name="id">The process.</param>
    /// <returns>The bytes, or 0 when it has ended or may not be read.</returns>
    /// <remarks>
    /// On Windows its part of what the system has promised. On Linux the memory it uses that no file is behind, with what of it is
    /// swapped out, because that is what the free amount there goes by.
    /// </remarks>
    public static long Reserved(int id) =>
        OperatingSystem.IsWindows() ? ReservedWindows(id)
        : OperatingSystem.IsLinux() ? ReservedLinux(id)
        : 0;

    /// <summary>Reads one process from Linux's <c>/proc/ID/stat</c>.</summary>
    /// <param name="stat">The line.</param>
    /// <returns>The process, or null when the line is not one.</returns>
    /// <remarks>The name is in brackets and may hold spaces and brackets of its own, so the last one ends it.</remarks>
    internal static ListedProcess? ParseStat(string stat)
    {
        var open = stat.IndexOf('(', StringComparison.Ordinal);
        var close = stat.LastIndexOf(')');

        if (open < 1 || close < open)
        {
            return null;
        }

        var after = stat[(close + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);

        return after.Length > 1
            && int.TryParse(stat.AsSpan(0, open).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            && int.TryParse(after[1], NumberStyles.None, CultureInfo.InvariantCulture, out var parent)
                ? new ListedProcess(id, parent, stat[(open + 1)..close])
                : null;
    }

    /// <summary>Reads what a process has reserved from the lines of Linux's <c>/proc/ID/status</c>.</summary>
    /// <param name="lines">The lines.</param>
    /// <returns>The bytes.</returns>
    internal static long ParseStatus(IEnumerable<string> lines) => 1024 * lines
        .Where(line => line.StartsWith("RssAnon:", StringComparison.Ordinal) || line.StartsWith("VmSwap:", StringComparison.Ordinal))
        .Select(line => line.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
        .Sum(words => words.Length > 1 && long.TryParse(words[1], NumberStyles.None, CultureInfo.InvariantCulture, out var kib) ? kib : 0);

    private static List<ListedProcess>? ListLinux()
    {
        try
        {
            var listed = new List<ListedProcess>();

            foreach (var folder in Directory.EnumerateDirectories("/proc"))
            {
                if (!char.IsAsciiDigit(Path.GetFileName(folder)[0]))
                {
                    continue;
                }

                try
                {
                    if (ParseStat(File.ReadAllText(Path.Combine(folder, "stat"))) is { } process)
                    {
                        listed.Add(process);
                    }
                }
                catch (Exception ended) when (ended is IOException or UnauthorizedAccessException)
                {
                    // It ended while the list was read.
                }
            }

            return listed;
        }
        catch (Exception unread) when (unread is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static long ReservedLinux(int id)
    {
        try
        {
            return ParseStatus(File.ReadLines($"/proc/{id.ToString(CultureInfo.InvariantCulture)}/status"));
        }
        catch (Exception ended) when (ended is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    [SupportedOSPlatform("windows")]
    private static List<ListedProcess>? ListWindows()
    {
        const uint Processes = 0x2;
        var snapshot = CreateToolhelp32Snapshot(Processes, 0);

        if (snapshot == new IntPtr(-1))
        {
            return null;
        }

        try
        {
            var listed = new List<ListedProcess>();
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };

            for (var more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
            {
                listed.Add(new ListedProcess((int)entry.Id, (int)entry.Parent, entry.Name));
            }

            return listed;
        }
        finally
        {
            _ = CloseHandle(snapshot);
        }
    }

    [SupportedOSPlatform("windows")]
    private static long ReservedWindows(int id)
    {
        const uint QueryLimited = 0x1000;
        var process = OpenProcess(QueryLimited, false, (uint)id);

        if (process == IntPtr.Zero)
        {
            return 0;
        }

        try
        {
            var counters = new MemoryCounters { Size = (uint)Marshal.SizeOf<MemoryCounters>() };

            return GetProcessMemoryInfo(process, ref counters, counters.Size) ? (long)counters.PrivateUsage : 0;
        }
        finally
        {
            _ = CloseHandle(process);
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint process);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint id);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessMemoryInfo(IntPtr process, ref MemoryCounters counters, uint size);

    // PROCESSENTRY32W, in Windows' own order.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint Id;
        public UIntPtr Heap;
        public uint Module;
        public uint Threads;
        public uint Parent;
        public int Priority;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Name;
    }

    // PROCESS_MEMORY_COUNTERS_EX, in Windows' own order.
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryCounters
    {
        public uint Size;
        public uint PageFaults;
        public UIntPtr PeakWorkingSet;
        public UIntPtr WorkingSet;
        public UIntPtr QuotaPeakPaged;
        public UIntPtr QuotaPaged;
        public UIntPtr QuotaPeakNonPaged;
        public UIntPtr QuotaNonPaged;
        public UIntPtr PageFile;
        public UIntPtr PeakPageFile;
        public UIntPtr PrivateUsage;
    }
}
