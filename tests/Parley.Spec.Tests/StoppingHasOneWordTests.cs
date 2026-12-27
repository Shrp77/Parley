using System.Text.RegularExpressions;
using Xunit;

namespace Parley.Spec.Tests;

/// <summary>That nothing a person or an agent reads calls a stopped agent anything else (SPEC.md §14, feature 079 FR-011).</summary>
/// <remarks>
/// A stop once ended at the next message and a second act kept an agent stopped. There is one act now, and a word left over from
/// the other sends the reader to look for a button that is gone.
/// </remarks>
[Unit]
public sealed partial class StoppingHasOneWordTests
{
    // The command line tells who types the old words what to type now, and a migration says what a column held.
    private static readonly string[] Excused = ["src/Parley.Cli/AgentsCommand.cs", "src/Parley.Cli/Program.cs", "src/Parley.Store/Migrations/"];

    [Fact]
    public void No_document_surface_or_message_uses_the_word_that_is_gone()
    {
        var root = Root();
        string[] kinds = [".md", ".cs", ".cshtml", ".proto", ".ps1", ".sh", ".py", ".json", ".sql"];

        var files = Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly).Where(file => Path.GetFileName(file) != "REVIEW-LEDGER.md")
            .Concat(new[] { "docs", "surfaces", "plugins", "proto", "scripts", "src" }
                .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*", SearchOption.AllDirectories)))
            .Where(file => kinds.Contains(Path.GetExtension(file), StringComparer.Ordinal))
            .Select(file => (File: file, Named: Path.GetRelativePath(root, file).Replace('\\', '/')))
            .Where(file => !file.Named.Contains("/bin/", StringComparison.Ordinal) && !file.Named.Contains("/obj/", StringComparison.Ordinal))
            .Where(file => !Excused.Any(excused => file.Named.StartsWith(excused, StringComparison.Ordinal)))
            .ToList();

        // Every place was looked in, or this passes by reading nothing.
        Assert.All(
            new[] { "SPEC.md", "README.md", "docs/operating.md", "surfaces/broker.md", "proto/parley.proto", "plugins/parley/skills/parley-operator/SKILL.md", "src/Parley.Client/Views/AgentActs.cs" },
            named => Assert.Contains(files, file => file.Named == named));

        Assert.Empty(files.SelectMany(file => File.ReadLines(file.File)
            .Select((line, at) => (Line: line, Said: $"{file.Named}:{at + 1}: {line.Trim()}"))
            .Where(read => Old().IsMatch(read.Line))
            .Select(read => read.Said)));
    }

    // Whole words only: a frozen set is a type, and a test's name says that schema 1 never changes.
    [GeneratedRegex(@"(?<!Collections\.)\b(un)?(freez(e|es|ing)|froze|frozen)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Old();

    private static string Root()
    {
        for (var at = new DirectoryInfo(AppContext.BaseDirectory); at is not null; at = at.Parent)
        {
            if (File.Exists(Path.Combine(at.FullName, "SPEC.md")))
            {
                return at.FullName;
            }
        }

        throw new InvalidOperationException($"SPEC.md not found in any directory above {AppContext.BaseDirectory}.");
    }
}
