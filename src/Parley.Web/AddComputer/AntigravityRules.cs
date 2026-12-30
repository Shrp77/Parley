using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Parley.Core;

namespace Parley.Web.AddComputer;

/// <summary>What a repository may be made with, and the commands that build and test it.</summary>
/// <param name="Key">What it is called in the address.</param>
/// <param name="Name">Its name.</param>
/// <param name="Commands">The commands, as the person knows them.</param>
/// <param name="Pattern">The same, as a rule says them.</param>
public sealed record BuildTool(string Key, string Name, IReadOnlyList<string> Commands, string Pattern);

/// <summary>
/// The lines a person pastes into Antigravity's settings so that an agent can work with nobody there to say yes (feature 083, Story 2). Parley
/// writes that file nowhere.
/// </summary>
/// <remarks>
/// <b>What the person typed goes into a pattern, so it is taken only as plain words</b>, and the pattern always ends in <see cref="NoSecondCommand"/>.
/// The two lists of programs stop mistakes. They are no wall against somebody who means it, whose own file this is.
/// </remarks>
public static partial class AntigravityRules
{
    /// <summary>The most commands of the person's own.</summary>
    public const int MostCommands = 5;

    private const int MostWords = 6;
    private const int MostSigns = 80;

    /// <summary>The end of every rule for commands: ordinary arguments, and no sign that starts another command.</summary>
    internal const string NoSecondCommand = @")( [^;|&<>$()`\r\n]*)?)";

    private static readonly SearchValues<char> Signs = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789 ._-+/:=@\\");

    /// <summary>Programs that run any other.</summary>
    private static readonly HashSet<string> RunAnything = new(StringComparer.OrdinalIgnoreCase)
    {
        "powershell", "pwsh", "cmd", "call", "bash", "sh", "zsh", "dash", "ksh", "csh", "tcsh", "fish", "busybox", "wsl", "sudo", "su", "doas", "runas", "start", "start-process",
        "saps", "ssh", "iex", "invoke-expression", "icm", "invoke-command", "eval", "exec", "command", "env", "xargs", "nohup", "nice", "time", "timeout", "watch", "mshta",
        "rundll32", "wscript", "cscript", "conhost", "forfiles", "wmic", "setsid", "schtasks", "regsvr32", "explorer", "powershell_ise",
        "start-job", "invoke-item", "ii", "pwsh-preview", "gsudo", "wt", "uvx", "systemd-run", "git-bash", "osascript",
    };

    /// <summary>Programs whose name alone allows all they can do.</summary>
    private static readonly HashSet<string> NeedAnotherWord = new(StringComparer.OrdinalIgnoreCase)
    {
        "git", "npm", "npx", "pnpm", "yarn", "node", "nodejs", "deno", "bun", "python", "pythonw", "py", "ruby", "perl", "php", "java", "dotnet", "go", "cargo", "mvn",
        "gradle", "docker", "podman", "docker-compose", "uv",
    };

    /// <summary>Words that make the program before them run any script of the repository, or any image, until the next word names one.</summary>
    private static readonly HashSet<string> RunANamed = new(StringComparer.OrdinalIgnoreCase) { "run", "run-script", "exec", "x", "dlx" };

    // The file is read by a person, and no browser reads it as a page: signs stay as they are typed.
    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>What a repository may be made with, in the order it is offered (docs/runners.md has the same).</summary>
    public static IReadOnlyList<BuildTool> Tools { get; } =
    [
        new("node", "Node.js", ["npm test", "npm run build"], "npm test|npm run build"),
        new("python", "Python", ["pytest", "python -m pytest"], "pytest|python -m pytest"),
        new("dotnet", ".NET", ["dotnet build", "dotnet test"], "dotnet (build|test)"),
        new("java", "Java", ["mvn test", "gradle test"], "mvn test|gradle test"),
        new("go", "Go", ["go build", "go test"], "go (build|test)"),
        new("rust", "Rust", ["cargo build", "cargo test"], "cargo (build|test)"),
    ];

    /// <summary>The commands that are always allowed, to look around.</summary>
    public static IReadOnlyList<string> Always { get; } = ["git status", "Get-ChildItem"];

    /// <summary>Reads what the person typed in <em>Something else</em>.</summary>
    /// <param name="typed">One command on each line.</param>
    /// <param name="commands">The commands, or none when one of them can't be used.</param>
    /// <param name="problem">Why, or null.</param>
    /// <returns>Whether all of it can be used.</returns>
    public static bool TryRead(string? typed, out IReadOnlyList<string> commands, out string? problem)
    {
        (commands, problem) = ([], null);
        var lines = (typed ?? string.Empty).ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        List<string> taken = [];

        foreach (var line in lines)
        {
            if (Refused(line) is { } why)
            {
                problem = why;

                return false;
            }

            taken.Add(string.Join(' ', Words(line)));
        }

        if (taken.Count > MostCommands)
        {
            problem = TooMuch;

            return false;
        }

        commands = [.. taken.Distinct(StringComparer.Ordinal)];

        return true;
    }

    /// <summary>The rules, as Antigravity has them.</summary>
    /// <param name="folder">The repository's folder.</param>
    /// <param name="tools">What the repository is made with.</param>
    /// <param name="other">Commands that <see cref="TryRead"/> gave.</param>
    /// <param name="commands">Whether to write the rule for commands: false where none was ever tried.</param>
    /// <returns>The rules, before they are written as JSON.</returns>
    public static IReadOnlyList<string> Rules(string folder, IEnumerable<BuildTool> tools, IEnumerable<string> other, bool commands) => commands
        ? ["mcp(parley/*)", $"write_file({folder})", $"command(regex:({string.Join('|', [.. Always, .. tools.Select(tool => tool.Pattern), .. other.Select(Pattern)])}{NoSecondCommand}"]
        : ["mcp(parley/*)", $"write_file({folder})"];

    /// <summary>The lines for a file with no permissions in it.</summary>
    /// <param name="rules">The rules.</param>
    /// <returns>The lines.</returns>
    public static IReadOnlyList<string> WithoutPermissions(IReadOnlyList<string> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        return ["\"permissions\": {", "  \"allow\": [", .. rules.Select((rule, at) => $"    {Json(rule)}{(at < rules.Count - 1 ? "," : string.Empty)}"), "  ]", "},"];
    }

    /// <summary>The lines for a file that has rules already.</summary>
    /// <param name="rules">The rules.</param>
    /// <returns>The lines.</returns>
    public static IReadOnlyList<string> AmongOthers(IReadOnlyList<string> rules) => [.. rules.Select(rule => Json(rule) + ",")];

    private const string TooMuch = "Give at most 5 commands, each of at most 6 words.";

    private static string Json(string rule) => JsonSerializer.Serialize(rule, Plain);

    private static string[] Words(string line) => line.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Why a command can't be used, or null.</summary>
    private static string? Refused(string line)
    {
        // Said back to the person, so not at any length.
        var shown = Shown(line);

        if (line.AsSpan().ContainsAnyExcept(Signs) || line.Contains("..", StringComparison.Ordinal))
        {
            return NotPlain(shown);
        }

        var words = Words(line);

        if (words.Length > MostWords || string.Join(' ', words).Length > MostSigns)
        {
            return TooMuch;
        }

        if (!FirstWord().IsMatch(words[0]))
        {
            return NotPlain(shown);
        }

        // python3.12 is python, as bash.exe is bash, and Windows leaves out a dot at the end.
        var program = Version().Replace(Extension().Replace(words[0][(words[0].LastIndexOfAny(['/', '\\']) + 1)..].TrimEnd('.'), string.Empty), string.Empty);

        // cmd takes its own first option without a space before it: cmd/c.
        if (RunAnything.Contains(program) || words[0].StartsWith("cmd/", StringComparison.OrdinalIgnoreCase) || words[0].StartsWith("cmd.exe/", StringComparison.OrdinalIgnoreCase) || (program.ToLowerInvariant() is "docker" or "podman" or "docker-compose" && words.Length > 1 && RunANamed.Contains(words[1])))
        {
            return $"This can’t be used: {shown}. It can run any other program. Name the command itself.";
        }

        return NeedAnotherWord.Contains(program) && (words.Length < 2 || (words[1].StartsWith('-') && (words[1] != "-m" || words.Length < 3)) || (words.Length < 3 && RunANamed.Contains(words[1])))
            ? $"This can’t be used: {shown}. Add the next word, such as {Example(program)}."
            : null;
    }

    // Somebody else may have written the link: what the text would do to the sentence around it is taken out, and the quotes say whose it is.
    private static string Shown(string line)
    {
        var text = new StringBuilder("“");

        foreach (var rune in line.EnumerateRunes().Take(MostSigns))
        {
            _ = text.Append(PrintableLine.Breaks(rune) ? "\uFFFD" : rune.ToString());
        }

        return text.Append(line.EnumerateRunes().Skip(MostSigns).Any() ? "…”" : "”").ToString();
    }

    private static string NotPlain(string shown) =>
        $"This can’t be used: {shown}. Give one command on each line, with only letters, digits, spaces and these signs: . _ - + / : = @ \\";

    private static string Example(string program) => program.ToLowerInvariant() switch
    {
        "git" => "git diff",
        "node" or "nodejs" or "deno" or "bun" or "ruby" or "perl" or "php" or "java" or "docker" or "podman" or "docker-compose" => "make test",
        "uv" => "uv run pytest",
        "python" or "pythonw" or "py" => $"{program.ToLowerInvariant()} -m pytest",
        "npx" => "npx jest",
        _ => $"{program.ToLowerInvariant()} test",
    };

    private static string Pattern(string command) => command
        .Replace("+", "[+]", StringComparison.Ordinal)
        .Replace(".", "[.]", StringComparison.Ordinal)
        .Replace('\\', '/')
        .Replace("/", @"[/\\]", StringComparison.Ordinal);

    [GeneratedRegex(@"\A(?:\.[\\/])?[A-Za-z0-9][A-Za-z0-9._+/\\-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex FirstWord();

    [GeneratedRegex(@"\.(?:exe|com|cmd|bat|ps1)\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Extension();

    [GeneratedRegex(@"(?<=[A-Za-z])[0-9][0-9.]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Version();
}
