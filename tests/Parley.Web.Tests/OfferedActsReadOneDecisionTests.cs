using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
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
/// <para>
/// <b>C# is parsed, not lexed by hand</b> (lens 3, round 7 on #120): a hand-written lexer took a URL inside an interpolated
/// string's hole for a comment and skipped the rest of the line. Roslyn's syntax tree, with no compilation, finds every name
/// that reads the rows and the member it is in. Razor is held strictly instead: no read of the rows at all outside a comment.
/// </para>
/// </remarks>
[Unit]
public sealed partial class OfferedActsReadOneDecisionTests
{
    /// <summary>Each member of the web console that may read an agent's rows, by its name and parameter list so an overload
    /// is a member of its own, and why that is not an act decided from one.</summary>
    private static readonly Dictionary<string, string> MayReadRows = new(StringComparer.Ordinal)
    {
        ["GraphMenus.FreezeEntries(WorkingAgent agent)"] = "Freeze and Unfreeze are per project, as a freeze is kept (SPEC.md §14).",
        ["GraphMenus.TaskPage(WorkingAgent agent)"] = "Finds the agent's name in the project that named its tasks; offers no act.",
        ["IndexModel.Searched(HeldUpAgent agent, string q)"] = "Matches the person's search against the agent's name in any project; offers no act.",
    };

    /// <summary>The names that reach an agent's rows: the list of them, and a row by its type.</summary>
    private static readonly HashSet<string> RowNames = new(StringComparer.Ordinal) { "Posts", "AgentPost" };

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

        // And the decision hands out no row: where it sends the person carries no row's freeze to decide from (lens 3, round
        // 6 on #120).
        Assert.DoesNotContain(
            typeof(AgentOffers).GetProperties(BindingFlags.Public | BindingFlags.Instance),
            p => p.PropertyType == typeof(AgentPost) || typeof(IEnumerable<AgentPost>).IsAssignableFrom(p.PropertyType));
        Assert.Equal(
            ["Name", "Project"],
            typeof(ActIn).GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void No_member_of_the_console_reads_an_agents_rows_outside_the_members_that_may()
    {
        var root = RepositoryPath("src/Parley.Web");
        var found = new List<string>();

        foreach (var path in Sources(root, "*.cs"))
        {
            foreach (var (line, member) in Reads(File.ReadAllText(path)))
            {
                if (member is null || !MayReadRows.ContainsKey(member))
                {
                    found.Add($"{Path.GetRelativePath(root, path)}:{line} ({member ?? "in no member: a type's own declaration"})");
                }
            }
        }

        Assert.True(found.Count == 0, "An agent's rows are read outside the agent-wide decision: " + string.Join(", ", found));
    }

    [Fact]
    public void No_page_reads_an_agents_rows_at_all()
    {
        // Razor is not parsed, so it is held strictly: a page asks GraphMenus, which reads the decision, and names no row.
        var root = RepositoryPath("src/Parley.Web");
        var found = new List<string>();

        foreach (var path in Sources(root, "*.cshtml"))
        {
            var text = File.ReadAllText(path);

            foreach (Match read in RowWord().Matches(BlankedMarkup(text)))
            {
                found.Add($"{Path.GetRelativePath(root, path)}:{text[..read.Index].Count(c => c == '\n') + 1}");
            }
        }

        Assert.True(found.Count == 0, "A page reads an agent's rows: " + string.Join(", ", found));
    }

    [Fact]
    public void The_scan_finds_a_read_in_a_member_not_listed()
    {
        const string Source = """
            public static class GraphMenus
            {
                public static IReadOnlyList<GraphEntry> Agent(WorkingAgent agent)
                {
                    var home = agent.Posts[0];
                    return agent.Offers.Stop is { } stop ? [] : [];
                }
            }
            """;

        Assert.Equal(new (int, string?)[] { (5, "GraphMenus.Agent(WorkingAgent agent)") }, Reads(Source));
    }

    [Fact]
    public void The_scan_reads_a_hole_in_an_interpolated_string_as_code_whatever_strings_it_holds()
    {
        // A URL in one hole is a string, not a comment; the hole after it still reads the rows (lens 3, round 7 on #120).
        const string Source = """
            public static class GraphMenus
            {
                public static string Agent(WorkingAgent agent, bool external) =>
                    $"{(external ? "https://example.test/" : "/")}x{agent.Posts[0].Frozen}"; // Posts in a comment reads nothing
            }
            """;

        Assert.Equal(new (int, string?)[] { (4, "GraphMenus.Agent(WorkingAgent agent, bool external)") }, Reads(Source));
    }

    [Fact]
    public void The_scan_names_the_member_a_read_is_in_and_not_the_last_method_before_it()
    {
        // A property or a field declared after a method is its own member, a local function counts for its method, and a
        // name in a string or a comment reads nothing.
        const string Source = """
            public static class GraphMenus
            {
                public static IReadOnlyList<GraphEntry> TaskPage(WorkingAgent agent)
                {
                    var text = "}} agent.Posts {";
                    // agent.Posts
                    string Local() => agent.Tasks.Where(t => t.Posts is null).ToString();
                    return Local();
                }

                public static int Count => agent.Posts.Count;

                private static readonly int Field = agent.Posts.Count;

                public static (List<AgentPost> Rows, int N) Pair(WorkingAgent agent) { return default; }
            }
            """;

        Assert.Equal(
            new (int, string?)[]
            {
                (7, "GraphMenus.TaskPage(WorkingAgent agent)"),
                (11, "GraphMenus.Count"),
                (13, "GraphMenus.Field"),
                (15, "GraphMenus.Pair(WorkingAgent agent)"),
            },
            Reads(Source));
    }

    [Fact]
    public void An_overload_of_a_member_that_may_read_rows_is_a_member_of_its_own()
    {
        // An overload that picks a row and hands it on would otherwise pass as the allowed member.
        const string Source = """
            public static class GraphMenus
            {
                public static string TaskPage(WorkingAgent agent) => agent.Posts[0].Name;

                public static string TaskPage(WorkingAgent agent, string action) => agent.Posts.First().Name + action;

                public GraphMenus(WorkingAgent agent)
                {
                    var first = agent.Posts[0];
                }
            }

            public sealed record Card(IReadOnlyList<AgentPost> Rows);
            """;

        var reads = Reads(Source);

        Assert.Equal(
            new (int, string?)[]
            {
                (3, "GraphMenus.TaskPage(WorkingAgent agent)"),
                (5, "GraphMenus.TaskPage(WorkingAgent agent, string action)"),
                (9, "GraphMenus.GraphMenus(WorkingAgent agent)"),
                (13, null),
            },
            reads);
        Assert.True(MayReadRows.ContainsKey(reads[0].Member!));
        Assert.False(MayReadRows.ContainsKey(reads[1].Member!));
    }

    [Fact]
    public void A_razor_comment_hides_only_itself()
    {
        // Every line of a long comment is hidden; code after a comment on the same line is still read.
        const string Markup = "@* a note *@ @agent.Posts[0].Name\n@* Posts\n   AgentPost *@\n<p>@agent.Offers.Home.Name</p>";

        Assert.Equal(
            new[] { Markup.IndexOf("Posts[0]", StringComparison.Ordinal) },
            RowWord().Matches(BlankedMarkup(Markup)).Select(m => m.Index));
    }

    /// <summary>A word that reads an agent's rows in markup.</summary>
    [GeneratedRegex(@"\bPosts\b|\bAgentPost\b")]
    private static partial Regex RowWord();

    /// <summary>Every read of an agent's rows in C# source: the line it is on, and the member it is in as
    /// <c>Type.Member(parameters)</c> for a method or constructor and <c>Type.Member</c> for a property or field, or null
    /// where it is in no member.</summary>
    /// <remarks>The parameter list is part of the name, so an overload of a member that may read rows is a member of its own
    /// and must be argued for.</remarks>
    private static List<(int Line, string? Member)> Reads(string text)
    {
        var root = CSharpSyntaxTree.ParseText(text, cancellationToken: TestContext.Current.CancellationToken)
            .GetRoot(TestContext.Current.CancellationToken);

        return
        [
            .. root.DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Where(name => RowNames.Contains(name.Identifier.ValueText))
                .Select(name => (name.GetLocation().GetLineSpan().StartLinePosition.Line + 1, Member(name))),
        ];
    }

    /// <summary>The member a node is in, named as <see cref="Reads"/> names it, or null.</summary>
    private static string? Member(SyntaxNode node)
    {
        var type = node.Ancestors().OfType<BaseTypeDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText;
        var member = node.Ancestors().OfType<MemberDeclarationSyntax>().FirstOrDefault(m => m is not BaseTypeDeclarationSyntax);

        static string Parameters(ParameterListSyntax list) =>
            "(" + string.Join(", ", list.Parameters.Select(p => $"{p.Type} {p.Identifier.ValueText}")) + ")";

        var name = member switch
        {
            MethodDeclarationSyntax method => method.Identifier.ValueText + Parameters(method.ParameterList),
            ConstructorDeclarationSyntax constructor => constructor.Identifier.ValueText + Parameters(constructor.ParameterList),
            PropertyDeclarationSyntax property => property.Identifier.ValueText,
            FieldDeclarationSyntax field => string.Join(", ", field.Declaration.Variables.Select(v => v.Identifier.ValueText)),
            BaseMethodDeclarationSyntax other => other.Kind() + Parameters(other.ParameterList),
            _ => null,
        };

        return type is null || name is null ? null : $"{type}.{name}";
    }

    /// <summary>Markup with every Razor comment made spaces, however many lines it spans, and nothing else changed.</summary>
    private static string BlankedMarkup(string text)
    {
        var code = text.ToCharArray();

        for (var start = text.IndexOf("@*", StringComparison.Ordinal); start >= 0; start = text.IndexOf("@*", start, StringComparison.Ordinal))
        {
            var end = text.IndexOf("*@", start + 2, StringComparison.Ordinal);
            end = end < 0 ? text.Length : end + 2;

            for (var k = start; k < end; k++)
            {
                if (code[k] != '\n')
                {
                    code[k] = ' ';
                }
            }

            start = end;
        }

        return new string(code);
    }

    private static IEnumerable<string> Sources(string root, string pattern) =>
        Directory.GetFiles(root, pattern, SearchOption.AllDirectories)
            // On Windows "*.cs" also matches ".cshtml", as a three-letter extension pattern matches longer ones.
            .Where(p => p.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase))
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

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
