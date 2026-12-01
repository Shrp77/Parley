using System.Reflection;
using System.Text.RegularExpressions;
using Parley.Client.Views;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>That every act the console offers on an agent is read from the one agent-wide decision, never from one project's
/// row (feature 044).</summary>
/// <remarks>
/// <para>
/// <b>The class, not the next button</b> (lens 1, three rounds running on #120). Start, then Unfreeze, then Stop and Restart
/// were each offered from one project's row, or the row the filter picked, while the agent's state was decided across every
/// project, so an act was offered that ran the one process against the person's freeze. <see cref="AgentOffers"/> is the
/// decision; these hold that nothing else can be read.
/// </para>
/// <para>
/// A row (<see cref="AgentPost"/>) carries no fact an act could be decided from but its own freeze, which is kept per project,
/// and a surface reaches the rows only in the members named in <see cref="MayReadRows"/>, each with its reason. A new
/// reader of the rows, or a new fact on a row, fails here first and has to be argued.
/// </para>
/// </remarks>
[Unit]
public sealed partial class OfferedActsReadOneDecisionTests
{
    /// <summary>Each member of the web console that may read an agent's rows, and why that is not an act decided from one.</summary>
    private static readonly Dictionary<string, string> MayReadRows = new(StringComparer.Ordinal)
    {
        ["GraphMenus.FreezeEntries"] = "Freeze and Unfreeze are per project, as a freeze is kept (SPEC.md §14).",
        ["GraphMenus.Act"] = "Writes the link for a row the decision, or a freeze, already chose; decides nothing.",
        ["GraphMenus.TaskPage"] = "Finds the agent's name in the project that named its tasks; offers no act.",
        ["IndexModel.Searched"] = "Matches the person's search against the agent's name in any project; offers no act.",
    };

    [Fact]
    public void A_row_carries_nothing_an_act_could_be_decided_from_but_its_own_freeze()
    {
        var properties = typeof(AgentPost)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .Order(StringComparer.Ordinal);

        Assert.Equal(["Frozen", "Name", "Project"], properties);
    }

    [Fact]
    public void The_agent_wide_decision_is_the_only_place_a_surface_reads_whether_an_act_may_be_offered()
    {
        var properties = typeof(WorkingAgent)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.PropertyType == typeof(AgentPost) || typeof(IEnumerable<AgentPost>).IsAssignableFrom(p.PropertyType))
            .Select(p => p.Name);

        // Only the rows themselves; every act is on Offers.
        Assert.Equal(["Posts"], properties);
        Assert.Contains(typeof(WorkingAgent).GetProperties(), p => p.PropertyType == typeof(AgentOffers));
    }

    [Fact]
    public void No_menu_card_or_page_reads_an_agents_rows_outside_the_members_that_may()
    {
        var root = RepositoryPath("src/Parley.Web");
        var found = new List<string>();

        foreach (var path in Directory.GetFiles(root, "*.*", SearchOption.AllDirectories)
                     .Where(p => p.EndsWith(".cs", StringComparison.Ordinal) || p.EndsWith(".cshtml", StringComparison.Ordinal))
                     .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                 && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var text = File.ReadAllText(path);

            foreach (Match read in RowRead().Matches(text))
            {
                // Prose in a comment reads nothing.
                var lineStart = text.LastIndexOf('\n', Math.Max(0, read.Index - 1)) + 1;
                var lineText = text[lineStart..read.Index].TrimStart();

                if (lineText.StartsWith("//", StringComparison.Ordinal) || lineText.StartsWith("@*", StringComparison.Ordinal))
                {
                    continue;
                }

                var member = path.EndsWith(".cs", StringComparison.Ordinal) ? Enclosing(text, read.Index) : null;

                if (member is null || !MayReadRows.ContainsKey(member))
                {
                    var line = text[..read.Index].Count(c => c == '\n') + 1;
                    found.Add($"{Path.GetRelativePath(root, path)}:{line} ({member ?? "markup"})");
                }
            }
        }

        Assert.True(found.Count == 0, "An agent's rows are read outside the agent-wide decision: " + string.Join(", ", found));
    }

    [Fact]
    public void The_scan_finds_a_row_read_in_markup_and_in_a_member_not_listed()
    {
        // The scan's own check: what it must catch, it catches.
        Assert.Matches(RowRead(), "var home = agent.Posts[0];");
        Assert.Matches(RowRead(), "agent!.Posts.Any(p => p.Frozen)");
        Assert.Matches(RowRead(), "AgentPost post");
        Assert.DoesNotMatch(RowRead(), "agent.Offers.Stop");

        const string Source = """
            public static class GraphMenus
            {
                public static IReadOnlyList<GraphEntry> Agent(WorkingAgent agent)
                {
                    var home = agent.Posts[0];
                }
            }
            """;

        Assert.Equal("GraphMenus.Agent", Enclosing(Source, Source.IndexOf("Posts", StringComparison.Ordinal)));
    }

    /// <summary>A read of an agent's rows: its <c>Posts</c>, or a row by its type.</summary>
    [GeneratedRegex(@"\bPosts\b|\bAgentPost\b")]
    private static partial Regex RowRead();

    [GeneratedRegex(@"\b(?:class|record|struct)\s+(\w+)")]
    private static partial Regex TypeDeclaration();

    [GeneratedRegex(@"^\s*(?:(?:public|private|internal|protected|static|async|override|sealed)\s+)+[\w<>\[\]?,\s().]*?\b(\w+)\s*\(", RegexOptions.Multiline)]
    private static partial Regex MemberDeclaration();

    /// <summary>The type and member a position falls in, as <c>Type.Member</c>: the last of each declared before it.</summary>
    private static string? Enclosing(string text, int at)
    {
        var before = text[..at];
        var type = TypeDeclaration().Matches(before).LastOrDefault()?.Groups[1].Value;
        var member = MemberDeclaration().Matches(before).LastOrDefault()?.Groups[1].Value;

        return type is null || member is null ? null : $"{type}.{member}";
    }

    private static string RepositoryPath(string relative)
    {
        var directory = AppContext.BaseDirectory;

        while (directory is { Length: > 0 } && !File.Exists(Path.Combine(directory, "Parley.slnx")))
        {
            directory = Path.GetDirectoryName(directory);
        }

        Assert.NotNull(directory);

        return Path.Combine(directory!, relative);
    }
}
