using System.Text.RegularExpressions;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// Every command and install option a person needs to set a machine up is real and is written down, in both directions:
/// what the tool and the scripts accept is documented, and what the documents tell a person to type is accepted.
/// </summary>
/// <remarks>
/// <para>
/// <b>Feature 034 changed how every repository is configured</b>, and a person upgrading reads the documents, not the
/// source. A form left out of a page is a step nobody takes, and a flag a page names that the tool refuses is a step
/// that fails with a usage message the page did not prepare them for. Both happen silently to the build, so they are
/// held here (FR-024a).
/// </para>
/// <para>
/// <b>Read, and the tool asked for its help; never an install run.</b> A test that ran an install would replace the tools
/// on whatever machine ran it. The scripts' options are read from what each declares: <c>install.ps1</c>'s
/// <c>param(...)</c> block and <c>install.sh</c>'s <c>case "$1"</c> arms.
/// </para>
/// </remarks>
[Integration]
public sealed partial class CommandsAreDocumentedTests
{
    /// <summary>The pages a person setting a machine up reads, which the contract names (feature 034).</summary>
    private static readonly string[] SetupPages =
    [
        "README.md",
        "docs/configuration.md",
        "docs/operating.md",
        "docs/launch-configuration.md",
        "plugins/parley/commands/setup.md",
        "plugins/parley/commands/setup-many.md",
    ];

    /// <summary>What a person types to set a machine up: every option `parley enroll` takes, and the node's.</summary>
    /// <remarks>
    /// <b>Read from the code, not typed here</b> (review, lens 3, PR #122): the enrolment options are every flag
    /// <see cref="Parley.Setup.EnrollCommand.Grammar"/> shows and every one <see cref="Parley.Setup.EnrollCommand.OwnOptions"/>
    /// lets through, so an option added to the command is held to the pages without anybody adding it here. A typed list
    /// had left <c>--broker</c> out. The node's are the bare command, the option that waits for a broker, and the
    /// autostart entry for a machine with no broker of its own.
    /// </remarks>
    private static IReadOnlyList<string> Forms =>
    [
        .. FlagPattern().Matches(Parley.Setup.EnrollCommand.Grammar).Select(flag => flag.Value)
            .Concat(Parley.Setup.EnrollCommand.OwnOptions)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal),
        "--keep-trying",
        "--agent-only",
        "parley up",
    ];

    /// <summary>Whether a text names a flag or a form whole, not as part of a longer one.</summary>
    /// <param name="text">The text.</param>
    /// <param name="form">The flag or form.</param>
    /// <returns>True when it appears with no letter, digit or hyphen joined to either end.</returns>
    /// <remarks>A substring match let `--all` pass on a page that only said `--allow` (review, lens 3, PR #122).</remarks>
    private static bool Names(string text, string form) =>
        Regex.IsMatch(text, $@"(?<![\w-]){Regex.Escape(form)}(?![\w-])");

    /// <summary>The install options that do the move, as each script spells them.</summary>
    private static readonly string[] MoveOptions = ["-Migrate", "-Yes", "--migrate", "--yes"];

    /// <summary>Where the install options are listed, one row per option.</summary>
    private const string OptionsPage = "docs/operating.md";

    /// <summary>The heading the install options sit under.</summary>
    private const string OptionsHeading = "## Install options";

    private static string Help
    {
        get
        {
            var (exitCode, output, _) = ToolProcess.RunFully([], "--help");

            Assert.Equal(0, exitCode);

            return output;
        }
    }

    [Fact]
    public void Each_command_the_feature_added_is_in_the_tools_help_and_on_every_setup_page()
    {
        var help = Help;

        // Guarded, because a pattern that matched nothing in the grammar would leave only the typed forms.
        Assert.Contains("--broker", Forms);
        Assert.Contains("--describe", Forms);

        foreach (var form in Forms)
        {
            Assert.True(Names(help, form), $"`parley --help` does not mention {form}");

            foreach (var page in SetupPages)
            {
                Assert.True(
                    Names(RepositoryFile.Read(page), form),
                    $"{page} does not mention {form}, which a person setting a machine up needs");
            }
        }

        // The bare form the plugin's hook uses: without it on the command reference, nobody can check what the hook sees.
        Assert.Contains("parley waiting [--with-files] [--with-owed]", help, StringComparison.Ordinal);
        Assert.Contains("parley waiting", RepositoryFile.Read(OptionsPage), StringComparison.Ordinal);
    }

    [Fact]
    public void Every_option_up_takes_is_in_the_command_reference_and_its_by_address_form_is_where_the_tunnel_is_described()
    {
        // `up --project <name> --broker <address>` was built and documented nowhere, while the help said "--project joins
        // one", which a machine reaching its projects through a tunnel refuses (review, lens 3, round 3, PR #122). The
        // options are read from the help's own `parley up` block, so one added there is held here without a list.
        var help = Help.ReplaceLineEndings("\n").Split('\n');
        var at = Array.FindIndex(help, line => line.TrimStart().StartsWith("parley up [", StringComparison.Ordinal));

        Assert.True(at >= 0, "the help has no `parley up` block");

        var block = help.Skip(at).TakeWhile(line => line.Trim().Length > 0);
        var options = block.SelectMany(line => FlagPattern().Matches(line).Select(flag => flag.Value))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        Assert.Contains("--keep-trying", options);
        Assert.Contains("--broker", options);

        var reference = RepositoryFile.Read(OptionsPage);

        foreach (var option in options)
        {
            Assert.True(Names(reference, option), $"{OptionsPage} does not mention `parley up {option}`");
        }

        foreach (var page in new[] { "README.md", "docs/configuration.md", OptionsPage, "plugins/parley/commands/setup.md" })
        {
            Assert.True(
                Regex.IsMatch(RepositoryFile.Read(page), @"parley up --project \S+\s+--broker"),
                $"{page} does not show `parley up --project <name> --broker <address>`");
        }
    }

    [Fact]
    public void The_install_options_that_move_repositories_are_declared_and_on_every_setup_page()
    {
        var declared = Declared("install.ps1").Concat(Declared("install.sh")).ToHashSet(StringComparer.Ordinal);

        foreach (var option in MoveOptions)
        {
            Assert.Contains(option, declared);

            foreach (var page in SetupPages)
            {
                Assert.True(
                    Regex.IsMatch(RepositoryFile.Read(page), $@"(?<![\w-]){Regex.Escape(option)}(?![\w-])"),
                    $"{page} does not mention {option}");
            }
        }
    }

    [Theory]
    [InlineData("install.ps1", 0)]
    [InlineData("install.sh", 1)]
    public void Every_install_option_a_script_declares_is_listed_and_every_one_listed_is_declared(string script, int column)
    {
        var declared = Declared(script).ToHashSet(StringComparer.Ordinal);
        var listed = Listed(column).ToHashSet(StringComparer.Ordinal);

        Assert.True(declared.Count >= 8, $"only {declared.Count} options were read from {script}; its shape changed");

        var undocumented = declared.Except(listed).Order(StringComparer.Ordinal).ToList();
        var invented = listed.Except(declared).Order(StringComparer.Ordinal).ToList();

        Assert.True(undocumented.Count == 0, $"{script} takes {string.Join(", ", undocumented)}, which {OptionsPage} does not list");
        Assert.True(invented.Count == 0, $"{OptionsPage} lists {string.Join(", ", invented)}, which {script} does not take");
    }

    [Fact]
    public void Every_option_a_page_gives_a_parley_command_is_one_the_tool_knows()
    {
        // The other direction for the command line: a flag a page tells a person to type must be one the tool's help
        // names, or the page sends them to a usage error. Read from inline code and code blocks that start with `parley `.
        var help = Help;
        var pages = new[] { "README.md" }
            .Concat(Pages("docs"))
            .Concat(Pages("plugins/parley/commands"))
            .Append("plugins/parley/skills/parley-operator/SKILL.md")
            .Append("plugins/parley/README.md");

        var unknown = new List<string>();

        foreach (var page in pages)
        {
            foreach (var command in Commands(RepositoryFile.Read(page)))
            {
                foreach (Match flag in FlagPattern().Matches(command))
                {
                    if (flag.Value != "--help" && !Names(help, flag.Value))
                    {
                        unknown.Add($"{page}: {flag.Value} in `{command}`");
                    }
                }
            }
        }

        // Guarded, because a reader that matched nothing would pass against pages naming any flag at all.
        Assert.True(Commands(RepositoryFile.Read(OptionsPage)).Count() >= 10, $"few commands were read from {OptionsPage}");
        Assert.Empty(unknown);
    }

    /// <summary>The options a script declares, as a person types them.</summary>
    /// <param name="script">The script, from the repository's root.</param>
    /// <returns>Each option once.</returns>
    private static IEnumerable<string> Declared(string script)
    {
        var text = RepositoryFile.Read(script).ReplaceLineEndings("\n");

        if (script.EndsWith(".ps1", StringComparison.Ordinal))
        {
            var block = Regex.Match(text, @"\nparam\((?<body>.*?)\n\)", RegexOptions.Singleline);

            Assert.True(block.Success, $"{script} has no param block");

            return Regex.Matches(block.Groups["body"].Value, @"\]\s*\$(?<name>\w+)")
                .Select(m => "-" + m.Groups["name"].Value)
                .Distinct(StringComparer.Ordinal);
        }

        return Regex.Matches(text, @"\n\s+(?<option>--[a-z][a-z-]*)\)")
            .Select(m => m.Groups["option"].Value)
            .Distinct(StringComparer.Ordinal);
    }

    /// <summary>The options the install table lists in one column, one row per option.</summary>
    /// <param name="column">0 for Windows, 1 for Linux and macOS.</param>
    /// <returns>Each option the column names; a row the script has no option for says <c>-</c> and names none.</returns>
    private static IEnumerable<string> Listed(int column)
    {
        var page = RepositoryFile.Read(OptionsPage).ReplaceLineEndings("\n");
        var at = page.IndexOf("\n" + OptionsHeading + "\n", StringComparison.Ordinal);

        Assert.True(at >= 0, $"{OptionsPage} has no '{OptionsHeading}' section");

        var end = page.IndexOf("\n## ", at + 1, StringComparison.Ordinal);
        var section = end < 0 ? page[at..] : page[at..end];

        var rows = section.Split('\n')
            .Where(line => line.StartsWith('|'))
            .Skip(2)
            .Select(line => line.Trim('|').Split('|').Select(cell => cell.Trim()).ToArray())
            .ToList();

        Assert.NotEmpty(rows);

        foreach (var row in rows)
        {
            var cell = row[column];

            if (cell == "-")
            {
                continue;
            }

            Assert.Matches(@"^`-{1,2}[A-Za-z][A-Za-z-]*`$", cell);

            yield return cell.Trim('`');
        }
    }

    /// <summary>The markdown pages directly in a folder, from the repository's root.</summary>
    /// <param name="folder">The folder.</param>
    /// <returns>Their paths, as <see cref="RepositoryFile.Read"/> takes them.</returns>
    private static IEnumerable<string> Pages(string folder)
    {
        var root = RepositoryFile.RootHolding("README.md");

        return Directory.EnumerateFiles(Path.Combine(root, folder), "*.md")
            .Select(path => folder + "/" + Path.GetFileName(path))
            .Order(StringComparer.Ordinal);
    }

    /// <summary>Every <c>parley</c> command a page shows: inline code, and code block lines, that start with it.</summary>
    /// <param name="page">The page's text.</param>
    /// <returns>Each command as written.</returns>
    private static IEnumerable<string> Commands(string page)
    {
        foreach (Match span in InlineCommand().Matches(page))
        {
            yield return span.Groups["command"].Value;
        }

        var inBlock = false;

        foreach (var line in page.ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                inBlock = !inBlock;

                continue;
            }

            if (inBlock && line.TrimStart().StartsWith("parley ", StringComparison.Ordinal))
            {
                yield return line.Trim();
            }
        }
    }

    [GeneratedRegex(@"`(?<command>parley [^`\n]+)`")]
    private static partial Regex InlineCommand();

    [GeneratedRegex(@"(?<![\w-])--[a-z][a-z-]*")]
    private static partial Regex FlagPattern();
}
