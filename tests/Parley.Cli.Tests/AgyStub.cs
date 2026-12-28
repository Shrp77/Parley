using System.Text;

namespace Parley.Cli.Tests;

/// <summary>A program named <c>agy</c>, which is what makes a launch command Antigravity's, running a script a test writes.</summary>
/// <remarks>
/// The name decides the runner (SPEC.md §11.1), so a test of an Antigravity agent needs an executable of that name. It is
/// a wrapper around PowerShell in the test's own folder, and never the real one.
/// </remarks>
internal static class AgyStub
{
    /// <summary>Lines that answer every turn as Antigravity does.</summary>
    public static IReadOnlyList<string> Answers { get; } =
    [
        "function Say($line) { [Console]::Out.WriteLine($line); [Console]::Out.Flush() }",
        """Say '{"event":"init","conversation_id":"c","init":{}}'""",
        "while ($null -ne ($line = [Console]::In.ReadLine())) {",
        """  Say '{"event":"result","result":{"status":"SUCCESS","num_turns":1}}'""",
        "}",
    ];

    /// <summary>Writes the program.</summary>
    /// <param name="folder">Where; the test's own temporary folder.</param>
    /// <param name="script">What it does, in PowerShell.</param>
    /// <returns>The launch command that starts it.</returns>
    public static string Command(string folder, params IReadOnlyList<string> script)
    {
        File.WriteAllLines(Path.Combine(folder, "agy.ps1"), script);

        if (OperatingSystem.IsWindows())
        {
            var program = Path.Combine(folder, "agy.cmd");

            File.WriteAllText(program, "@pwsh -NoProfile -NonInteractive -File \"%~dp0agy.ps1\"\r\n@exit /b %errorlevel%\r\n");

            return $"\"{program}\"";
        }

        var shell = Path.Combine(folder, "agy");

        File.WriteAllText(
            shell, "#!/bin/sh\nexec pwsh -NoProfile -NonInteractive -File \"$(dirname \"$0\")/agy.ps1\"\n", new UTF8Encoding(false));
        File.SetUnixFileMode(shell, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        return $"\"{shell}\"";
    }

    /// <summary>Writes the server file Antigravity reads in a repository, holding Parley's entry.</summary>
    /// <param name="workspace">The repository.</param>
    public static void WriteServers(string workspace)
    {
        Directory.CreateDirectory(Path.Combine(workspace, ".agents"));
        File.WriteAllText(
            Path.Combine(workspace, ".agents", "mcp_config.json"), """{ "mcpServers": { "parley": { "command": "parley-mcp" } } }""");
    }
}
