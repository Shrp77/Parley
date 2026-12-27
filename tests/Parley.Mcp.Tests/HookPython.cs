using System.Diagnostics;

namespace Parley.Mcp.Tests;

/// <summary>The Python the hook tests run the scripts with.</summary>
internal static class HookPython
{
    /// <summary>Its path, or <see langword="null"/> when this machine has none that starts.</summary>
    /// <remarks>Never one in a WindowsApps folder, for the reason <c>python.sh</c> gives: the tests start it hundreds of times.</remarks>
    internal static readonly Lazy<string?> Found = new(() =>
        (from name in OperatingSystem.IsWindows() ? new[] { "python3.exe", "python.exe" } : ["python3", "python"]
         from folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
         where !folder.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)
         let path = Path.Combine(folder.Trim('"'), name)
         where File.Exists(path) && Starts(path)
         select path).FirstOrDefault());

    private static bool Starts(string path)
    {
        try
        {
            using var asked = Process.Start(new ProcessStartInfo(path, "--version") { RedirectStandardOutput = true, RedirectStandardError = true })!;

            return asked.WaitForExit(30_000) && asked.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
