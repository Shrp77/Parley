using System.Globalization;

namespace Parley.Headless.Tests;

/// <summary>
/// A fake agent runner: a script that speaks the turn protocol and nothing else.
/// </summary>
/// <remarks>
/// <para>
/// A real runner cannot be used here. It would need credentials, cost money on every assertion,
/// and make the outcome depend on a model's judgement — which is the one thing a test must never
/// wait on. What is under test is the process handling: does the fleet keep the agent alive
/// between turns, does the stream stay in step when a turn is abandoned, does a closed standard
/// input stop it.
/// </para>
/// <para>
/// Each stub names <c>--input-format</c> in its own template, which is also how
/// <see cref="InvocationCommand.Parse"/> is told not to append Claude Code's flags. That these
/// tests need the escape hatch is the evidence that the escape hatch works.
/// </para>
/// </remarks>
internal static class StubRunner
{
    /// <summary>A result line reporting a clean turn with a known cost.</summary>
    internal const string Result =
        "{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"ok\"," +
        "\"num_turns\":2,\"total_cost_usd\":0.25,\"session_id\":\"stub-session\"," +
        "\"permission_denials\":[]}";

    /// <summary>A result line reporting a turn the agent itself considered failed.</summary>
    internal const string ErrorResult =
        "{\"type\":\"result\",\"subtype\":\"error_during_execution\",\"is_error\":true," +
        "\"result\":\"no\",\"num_turns\":1,\"total_cost_usd\":0.01," +
        "\"session_id\":\"stub-session\",\"permission_denials\":[\"Bash\",\"Edit\"]}";

    /// <summary>The init line, carrying the session identifier a runner reports.</summary>
    internal const string Init =
        "{\"type\":\"system\",\"subtype\":\"init\",\"session_id\":\"stub-session\"," +
        "\"model\":\"stub\"}";

    private const string Assistant = "{\"type\":\"assistant\"}";

    /// <summary>Writes a stub that answers every turn, and returns its command template.</summary>
    /// <param name="directory">Where to put the script.</param>
    /// <param name="reply">The result line to answer each turn with.</param>
    /// <param name="delaySeconds">How long to think before answering.</param>
    /// <returns>The template, in the form a launch configuration would carry.</returns>
    internal static string Answering(
        string directory, string reply = Result, int delaySeconds = 0)
    {
        var seconds = delaySeconds.ToString(CultureInfo.InvariantCulture);

        var windows = new List<string> { Emit(Init), "while ($null -ne ($line = [Console]::In.ReadLine())) {" };

        if (delaySeconds > 0)
        {
            windows.Add("  Start-Sleep -Seconds " + seconds);
        }

        windows.Add("  " + Emit(Assistant));
        windows.Add("  " + Emit(reply));
        windows.Add("}");

        var unix = new List<string> { Print(Init), "while IFS= read -r line; do" };

        if (delaySeconds > 0)
        {
            unix.Add("  sleep " + seconds);
        }

        unix.Add("  " + Print(Assistant));
        unix.Add("  " + Print(reply));
        unix.Add("done");

        return Write(directory, windows, unix);
    }

    /// <summary>Writes a stub that exits immediately, and returns its command template.</summary>
    /// <param name="directory">Where to put the script.</param>
    /// <returns>The template.</returns>
    internal static string Dying(string directory) =>
        Write(directory, ["exit 0"], ["exit 0"]);

    /// <summary>Writes a stub that says why on standard error and exits, and returns its command template.</summary>
    /// <param name="directory">Where to put the script.</param>
    /// <param name="error">What it says, with no single quote in it.</param>
    /// <param name="exitCode">The code it exits with.</param>
    /// <returns>The template.</returns>
    internal static string Failing(string directory, string error, int exitCode)
    {
        var code = exitCode.ToString(CultureInfo.InvariantCulture);

        return Write(
            directory,
            ["[Console]::Error.WriteLine('" + error + "')", "exit " + code],
            ["printf '%s\\n' '" + error + "' >&2", "exit " + code]);
    }

    /// <summary>Writes a stub that reads its input and never answers.</summary>
    /// <param name="directory">Where to put the script.</param>
    /// <returns>The template.</returns>
    /// <remarks>
    /// The shape of an agent that has wedged rather than one that has crashed, and the two want
    /// different handling: a wedged agent must not be killed on a turn timeout, because killing
    /// it discards the context that is the whole reason it is resident.
    /// </remarks>
    internal static string Silent(string directory) =>
        Write(
            directory,
            ["while ($null -ne ($line = [Console]::In.ReadLine())) { }"],
            ["while IFS= read -r line; do :; done"]);

    /// <summary>
    /// Writes a stub that answers each prompt after a delay with a result whose cost is the prompt's number, and returns
    /// its command template.
    /// </summary>
    /// <param name="directory">Where to put the script.</param>
    /// <param name="delaySeconds">How long to think before answering.</param>
    /// <returns>The template.</returns>
    /// <remarks>
    /// The cost is the one number a turn's outcome carries from the reply, so it says which prompt a turn's reply
    /// answered: a turn that read the reply to the one before it shows that one's number.
    /// </remarks>
    internal static string Numbering(string directory, int delaySeconds)
    {
        var seconds = delaySeconds.ToString(CultureInfo.InvariantCulture);
        const string Before = "{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"ok\",\"num_turns\":1,\"total_cost_usd\":";
        const string After = ",\"session_id\":\"stub-session\",\"permission_denials\":[]}";

        var windows = new List<string>
        {
            Emit(Init),
            "$n = 0",
            "while ($null -ne ($line = [Console]::In.ReadLine())) {",
            "  $n++",
            "  Start-Sleep -Seconds " + seconds,
            "  [Console]::Out.WriteLine('" + Before + "' + $n + '" + After + "'); [Console]::Out.Flush()",
            "}",
        };

        var unix = new List<string>
        {
            Print(Init),
            "n=0",
            "while IFS= read -r line; do",
            "  n=$((n+1))",
            "  sleep " + seconds,
            "  printf '%s%s%s\n' '" + Before + "' \"$n\" '" + After + "'",
            "done",
        };

        return Write(directory, windows, unix);
    }

    /// <summary>
    /// Writes a stub that answers each prompt at once with a result whose cost is the number the prompt's text is, and
    /// returns its command template.
    /// </summary>
    /// <param name="directory">Where to put the script.</param>
    /// <returns>The template.</returns>
    /// <remarks>
    /// Unlike <see cref="Numbering"/>, the number is the asker's, so a turn can tell its own reply without knowing how
    /// many prompts the stub has read: a test that cannot say whether a cancelled turn's prompt went still can.
    /// </remarks>
    internal static string Echoing(string directory)
    {
        const string Before = "{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"ok\",\"num_turns\":1,\"total_cost_usd\":";
        const string After = ",\"session_id\":\"stub-session\",\"permission_denials\":[]}";

        var windows = new List<string>
        {
            Emit(Init),
            "while ($null -ne ($line = [Console]::In.ReadLine())) {",
            "  $n = [regex]::Match($line, '\"text\":\"(\\d+)\"').Groups[1].Value",
            "  [Console]::Out.WriteLine('" + Before + "' + $n + '" + After + "'); [Console]::Out.Flush()",
            "}",
        };

        var unix = new List<string>
        {
            Print(Init),
            "while IFS= read -r line; do",
            "  n=$(printf '%s' \"$line\" | sed -n 's/.*\"text\":\"\\([0-9]*\\)\".*/\\1/p')",
            "  printf '%s%s%s\\n' '" + Before + "' \"$n\" '" + After + "'",
            "done",
        };

        return Write(directory, windows, unix);
    }

    /// <summary>
    /// Writes a stub that answers its nth prompt with the nth group of lines, verbatim, and returns its command template.
    /// </summary>
    /// <param name="directory">Where to put the script.</param>
    /// <param name="turns">
    /// The lines to write for each prompt, in order. None may hold a single quote. A line made with <see cref="Pause"/>
    /// waits instead of writing, and one made with <see cref="Until"/> waits until a file exists.
    /// </param>
    /// <returns>The template.</returns>
    internal static string Scripted(string directory, params string[][] turns) => Opening(directory, [], turns);

    /// <summary>
    /// Writes a stub like <see cref="Scripted"/> that also writes some lines after its init line and before it reads any
    /// prompt, and returns its command template.
    /// </summary>
    /// <param name="directory">Where to put the script.</param>
    /// <param name="opening">
    /// The lines written at start, after the init line: what a runner says on its own before anybody asks it anything,
    /// such as a background task carried over from a resumed session. As for a turn's lines, none may hold a single quote.
    /// </param>
    /// <param name="turns">The lines to write for each prompt, as for <see cref="Scripted"/>.</param>
    /// <returns>The template.</returns>
    internal static string Opening(string directory, IReadOnlyList<string> opening, params string[][] turns)
    {
        ArgumentNullException.ThrowIfNull(opening);

        static string Emit(string line) =>
            line.StartsWith(PauseMark, StringComparison.Ordinal)
                ? "Start-Sleep -Seconds " + line[PauseMark.Length..]
                : line.StartsWith(UntilMark, StringComparison.Ordinal)
                    ? "while (-not (Test-Path -LiteralPath '" + line[UntilMark.Length..] + "')) { Start-Sleep -Milliseconds 50 }"
                    : StubRunner.Emit(line);

        static string Print(string line) =>
            line.StartsWith(PauseMark, StringComparison.Ordinal)
                ? "sleep " + line[PauseMark.Length..]
                : line.StartsWith(UntilMark, StringComparison.Ordinal)
                    ? "while [ ! -e '" + line[UntilMark.Length..] + "' ]; do sleep 0.05; done"
                    : StubRunner.Print(line);

        var windows = new List<string> { Emit(Init) };
        var unix = new List<string> { Print(Init) };

        windows.AddRange(opening.Select(Emit));
        unix.AddRange(opening.Select(Print));

        windows.AddRange(["$n = 0", "while ($null -ne ($line = [Console]::In.ReadLine())) {", "  $n++"]);
        unix.AddRange(["n=0", "while IFS= read -r line; do", "  n=$((n+1))"]);

        for (var turn = 0; turn < turns.Length; turn++)
        {
            var number = (turn + 1).ToString(CultureInfo.InvariantCulture);

            windows.Add("  if ($n -eq " + number + ") {");
            windows.AddRange(turns[turn].Select(line => "    " + Emit(line)));
            windows.Add("  }");

            unix.Add("  if [ \"$n\" -eq " + number + " ]; then");
            unix.AddRange(turns[turn].Select(line => "    " + Print(line)));

            // An empty then-branch is a syntax error in sh, which then runs nothing at all: a turn that writes nothing
            // (a prompt the runner folds into a turn of its own) would fail every turn on Linux and macOS. PowerShell
            // takes an empty block, so Windows never showed it.
            unix.Add("    :");
            unix.Add("  fi");
        }

        windows.Add("}");
        unix.Add("done");

        return Write(directory, windows, unix);
    }

    /// <summary>A line for <see cref="Scripted"/> that waits rather than writes.</summary>
    /// <param name="seconds">How long.</param>
    /// <returns>The line.</returns>
    internal static string Pause(int seconds) => PauseMark + seconds.ToString(CultureInfo.InvariantCulture);

    private const string PauseMark = "pause:";

    /// <summary>A line for <see cref="Scripted"/> that waits until a file exists, so a test holds the runner in a state until
    /// it has read it.</summary>
    /// <param name="path">The file; it may not hold a single quote.</param>
    /// <returns>The line.</returns>
    /// <remarks>
    /// A <see cref="Pause"/> gives a state a fixed time to be seen in, which a slow runner spends before anybody looks: the
    /// node reads two lines a pause apart at once, and what lay between them lasts no time at all.
    /// </remarks>
    internal static string Until(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return path.Contains('\'', StringComparison.Ordinal)
            ? throw new ArgumentException("A single quote would end the script's string.", nameof(path))
            : UntilMark + path;
    }

    private const string UntilMark = "until:";

    /// <summary>Writes a stub that never reads its input, and returns its command template.</summary>
    /// <param name="directory">Where to put the script.</param>
    /// <returns>The template.</returns>
    internal static string NotReading(string directory) =>
        Write(directory, [Emit(Init), "Start-Sleep -Seconds 600"], [Print(Init), "sleep 600"]);

    /// <summary>Writes a stub that reads one prompt, thinks, and exits without answering, and returns its template.</summary>
    /// <param name="directory">Where to put the script.</param>
    /// <param name="delaySeconds">How long it lives after reading the prompt.</param>
    /// <returns>The template.</returns>
    internal static string DyingAfterOnePrompt(string directory, int delaySeconds) =>
        Write(
            directory,
            [Emit(Init), "$null = [Console]::In.ReadLine()", "Start-Sleep -Seconds " + delaySeconds.ToString(CultureInfo.InvariantCulture)],
            [Print(Init), "IFS= read -r line", "sleep " + delaySeconds.ToString(CultureInfo.InvariantCulture)]);

    /// <summary>
    /// Writes a stub that writes one opening line, then copies each line it reads into a file and answers it with one
    /// reply line, and returns its command template.
    /// </summary>
    /// <param name="directory">Where to put the script.</param>
    /// <param name="record">The file each line read is appended to.</param>
    /// <param name="opening">The line written before anything is read: a runner's init.</param>
    /// <param name="reply">The line each prompt is answered with.</param>
    /// <returns>The template.</returns>
    /// <remarks>
    /// For a runner other than Claude Code, whose own init and result lines a test gives, and whose prompt line a test
    /// reads back from <paramref name="record"/> to see what the node wrote to it.
    /// </remarks>
    internal static string Recording(string directory, string record, string opening, string reply) =>
        Write(
            directory,
            [
                Emit(opening),
                "while ($null -ne ($line = [Console]::In.ReadLine())) {",
                "  [System.IO.File]::AppendAllText('" + record + "', $line + \"`n\")",
                "  " + Emit(reply),
                "}",
            ],
            [
                Print(opening),
                "while IFS= read -r line; do",
                "  printf '%s\\n' \"$line\" >> '" + record + "'",
                "  " + Print(reply),
                "done",
            ]);

    /// <summary>Emits one line from PowerShell and flushes it.</summary>
    /// <param name="json">The line.</param>
    /// <returns>The statement.</returns>
    /// <remarks>
    /// Written through <c>[Console]::Out</c> with an explicit flush rather than
    /// <c>Write-Output</c>. A buffered runner is indistinguishable from a slow one, and the
    /// difference would surface as an intermittent timeout in whichever test happened to run
    /// first.
    /// </remarks>
    private static string Emit(string json) =>
        "[Console]::Out.WriteLine('" + json + "'); [Console]::Out.Flush()";

    private static string Print(string json) => "printf '%s\\n' '" + json + "'";

    private static string Write(
        string directory, IEnumerable<string> windows, IEnumerable<string> unix)
    {
        Directory.CreateDirectory(directory);

        if (OperatingSystem.IsWindows())
        {
            var path = Path.Combine(directory, "stub.ps1");
            File.WriteAllLines(path, windows);

            return "pwsh -NoProfile -NonInteractive -File \"" + path +
                   "\" --input-format stream-json";
        }

        var script = Path.Combine(directory, "stub.sh");
        File.WriteAllLines(script, unix);

        return "/bin/sh \"" + script + "\" --input-format stream-json";
    }
}
