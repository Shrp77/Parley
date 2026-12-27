using System.Diagnostics;
using Xunit;

namespace Parley.Mcp.Tests;

/// <summary>Which Python <c>python.sh</c> starts the hooks with: never the Microsoft Store's, whose every start makes a Windows service
/// keep more memory.</summary>
[Integration]
public sealed class HookPythonTests : IDisposable
{
    private const string Launcher = "plugins/parley/hooks/python.sh";

    private static readonly string? Shell = (OperatingSystem.IsWindows()
        ? new[] { @"C:\Program Files\Git\usr\bin\sh.exe" }
        : ["/bin/sh"]).FirstOrDefault(File.Exists);

    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "parley-python-" + Path.GetRandomFileName())).FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Puts a stand-in Python in a folder, which says where it is and what it was given.</summary>
    private string Python(string folder, string name)
    {
        var made = Directory.CreateDirectory(Path.Combine(_root, folder)).FullName;
        var file = Path.Combine(made, name);
        File.WriteAllText(file, $"#!/bin/sh\necho \"{folder}/{name} ${{1##*/}} $(cat)\"\n");

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return made;
    }

    private string Run(string payload, params string[] path)
    {
        if (Shell is null)
        {
            Assert.Skip("no sh on this machine.");
        }

        // `cat` is all the launcher and the stand-ins need besides; a real Python beside it would be found on Linux, so it is copied.
        var tools = Path.GetDirectoryName(Shell)!;

        if (!OperatingSystem.IsWindows())
        {
            tools = Directory.CreateDirectory(Path.Combine(_root, "tools")).FullName;

            // Some tests run the launcher more than once.
            if (!File.Exists(Path.Combine(tools, "cat")))
            {
                _ = File.CreateSymbolicLink(Path.Combine(tools, "cat"), "/bin/cat");
            }
        }

        var start = new ProcessStartInfo(Shell) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Path.Combine(RepositoryFile.RootHolding(Launcher), Launcher));
        start.ArgumentList.Add("parley_waiting.py");
        start.Environment["PATH"] = string.Join(Path.PathSeparator, [.. path, tools]);
        start.Environment["LOCALAPPDATA"] = Path.Combine(_root, "Local");

        using var ran = Process.Start(start)!;

        try
        {
            ran.StandardInput.Write(payload);
            ran.StandardInput.Close();
        }
        catch (IOException)
        {
            // With no Python to pass it to, the launcher ends without reading this, and may do so before it is written.
        }

        var said = ran.StandardOutput.ReadToEndAsync();
        Assert.True(ran.WaitForExit(30_000));
        Assert.Equal(0, ran.ExitCode);

        return said.Result.Trim();
    }

    [Theory]
    [InlineData("python")]
    [InlineData("python3")]
    public void The_stores_python_is_passed_over_for_a_real_one(string name)
    {
        var store = Python("Microsoft/WindowsApps", "python");
        _ = Python("Microsoft/WindowsApps", "python3");

        Assert.Equal($"a real one/{name} parley_waiting.py mail", Run("mail", store, Python("a real one", name)));
    }

    [Fact]
    public void The_stores_folder_is_known_in_any_case() =>
        Assert.Equal("", Run("mail", Python("Microsoft/WINDOWSAPPS", "python")));

    [Fact]
    public void One_that_is_installed_but_not_on_the_path_is_found()
    {
        var store = Python("Microsoft/WindowsApps", "python");
        _ = Python("Local/Programs/Python/Python313", "python.exe");

        // A stand-in cannot be a Windows program, so what is seen there is that this one was tried and the store's was not.
        var said = Run("""{"hook_event_name":"Stop"}""", store);
        Assert.DoesNotContain("WindowsApps", said, StringComparison.Ordinal);

        if (!OperatingSystem.IsWindows())
        {
            Assert.StartsWith("Local/Programs/Python/Python313/python.exe parley_waiting.py", said, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void With_only_the_stores_it_is_not_started_and_a_session_is_told_once()
    {
        var store = Python("Microsoft/WindowsApps", "python");

        Assert.Contains("python.org", Run("""{"hook_event_name":"SessionStart"}""", store), StringComparison.Ordinal);
        Assert.Equal("", Run("""{"hook_event_name":"PostToolBatch"}""", store));
        Assert.Equal("", Run("""{"hook_event_name":"SessionStart"}"""));
    }
}
