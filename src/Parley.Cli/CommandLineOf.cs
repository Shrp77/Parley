using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Parley.Cli;

/// <summary>What a running program of this account was started with, which .NET does not say.</summary>
internal static class CommandLineOf
{
    private const int ProcessCommandLineInformation = 60;

    /// <summary>Whether a program was started with a file among its arguments.</summary>
    /// <param name="process">The program.</param>
    /// <param name="file">The whole path of the file, as it was given.</param>
    /// <returns>Whether it was. No, where that cannot be known: it has ended, or is another account's.</returns>
    public static bool Names(Process process, string file)
    {
        try
        {
            return OperatingSystem.IsWindows() ? OnWindows(process.Handle).Contains(file, StringComparison.OrdinalIgnoreCase)
                : OperatingSystem.IsLinux()
                    ? File.ReadAllText(string.Create(CultureInfo.InvariantCulture, $"/proc/{process.Id}/cmdline")).Split('\0').Contains(file)
                    : AsPsSays(process.Id).Contains(file, StringComparison.Ordinal);
        }
        catch (Exception gone) when (gone is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    private static string AsPsSays(int id)
    {
        using var ps = Process.Start(new ProcessStartInfo("/bin/ps", ["-ww", "-o", "command=", "-p", id.ToString(CultureInfo.InvariantCulture)])
        {
            RedirectStandardOutput = true,
        })!;

        var said = ps.StandardOutput.ReadToEnd();
        ps.WaitForExit();

        return said;
    }

    private static string OnWindows(IntPtr process)
    {
        _ = NtQueryInformationProcess(process, ProcessCommandLineInformation, IntPtr.Zero, 0, out var length);

        if (length <= 0)
        {
            return string.Empty;
        }

        var held = Marshal.AllocHGlobal(length);

        try
        {
            return NtQueryInformationProcess(process, ProcessCommandLineInformation, held, length, out _) == 0
                && Marshal.PtrToStructure<UnicodeString>(held) is { Buffer: var text, Length: var bytes } && text != IntPtr.Zero
                    ? Marshal.PtrToStringUni(text, bytes / sizeof(char))
                    : string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(held);
        }
    }

    // `DllImport` for the reason Windowless gives, resolved from System32 only so a planted DLL is never loaded.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int what, IntPtr information, int length, out int needed);

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }
}
