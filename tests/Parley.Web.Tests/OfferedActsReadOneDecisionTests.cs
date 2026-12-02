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
        ["Parley.Web.Pages.GraphMenus.FreezeEntries(WorkingAgent)"] = "Freeze and Unfreeze are per project, as a freeze is kept (SPEC.md §14).",
        ["Parley.Web.Pages.GraphMenus.TaskPage(WorkingAgent)"] = "Finds the agent's name in the project that named its tasks; offers no act.",
        ["Parley.Web.Pages.IndexModel.Searched(HeldUpAgent, string)"] = "Matches the person's search against the agent's name in any project; offers no act.",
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
    public void No_member_of_the_console_reads_an_agents_rows_outside_the_members_that_may() =>
        OnlyAllowedMembersRead("src/Parley.Web", MayReadRows);

    [Fact]
    public void No_member_of_parley_client_reads_an_agents_rows_outside_the_decision_and_the_declarations()
    {
        // A computed member on WorkingAgent, or any other reader in Parley.Client, would hand a surface one row's facts under
        // a name the console's scan cannot see (lens 3, round 9 on #120): the rows are read in Parley.Client only where they
        // are declared and where the decision is built.
        OnlyAllowedMembersRead("src/Parley.Client", MayReadRowsInClient);
    }

    /// <summary>Each member of Parley.Client that may name an agent's rows, and why.</summary>
    private static readonly Dictionary<string, string> MayReadRowsInClient = new(StringComparer.Ordinal)
    {
        ["Parley.Client.Views.WorkingAgent.(primary constructor)"] = "Declares the rows on the agent; reads nothing.",
        ["Parley.Client.Views.WorkNow.Offer(IReadOnlyList<(stringProject,AgentRecordAgent)>, string, IEnumerable<string>, bool, IReadOnlyList<string>, bool)"] =
            "Builds the rows and the agent-wide decision from them, the one place an act is decided.",
    };

    /// <summary>Fails where a member under <paramref name="relativeRoot"/> reads an agent's rows and is not allowed to, and
    /// where an allowance is not declared exactly once reading them.</summary>
    private static void OnlyAllowedMembersRead(string relativeRoot, Dictionary<string, string> allow)
    {
        var root = RepositoryPath(relativeRoot);
        var found = new List<string>();
        var allowed = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        foreach (var path in Sources(root, "*.cs").Concat(Linked(root)))
        {
            foreach (var (line, member, declared) in ReadsDeclared(File.ReadAllText(path)))
            {
                if (member is null || !allow.ContainsKey(member))
                {
                    found.Add($"{Path.GetRelativePath(root, path)}:{line} ({member ?? "in no member: a type's own declaration"})");

                    continue;
                }

                // Where each allowed member is declared, so one declared twice, or never, is found below.
                (allowed.TryGetValue(member, out var at) ? at : allowed[member] = []).Add($"{path}@{declared}");
            }
        }

        Assert.True(found.Count == 0, "An agent's rows are read outside the agent-wide decision: " + string.Join(", ", found));

        // A floor under the scan: every allowance is a member that reads the rows, declared exactly once. An entry that names
        // nothing (a renamed member, a wrong namespace) or two (a copy elsewhere) fails here rather than allowing nothing, or
        // more than was argued for (lens 3, round 8 on #120).
        Assert.All(allow.Keys, key => Assert.True(
            allowed.TryGetValue(key, out var at) && at.Count == 1,
            $"{key} is allowed to read the rows, and is declared {(allowed.TryGetValue(key, out var n) ? n.Count : 0)} times reading them."));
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

        Assert.Equal(new (int, string?)[] { (5, "GraphMenus.Agent(WorkingAgent)") }, Reads(Source));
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

        Assert.Equal(new (int, string?)[] { (4, "GraphMenus.Agent(WorkingAgent, bool)") }, Reads(Source));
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
                (7, "GraphMenus.TaskPage(WorkingAgent)"),
                (11, "GraphMenus.Count"),
                (13, "GraphMenus.Field"),
                (15, "GraphMenus.Pair(WorkingAgent)"),
            },
            Reads(Source));
    }

    [Fact]
    public void An_overload_of_a_member_that_may_read_rows_is_a_member_of_its_own()
    {
        // An overload that picks a row and hands it on would otherwise pass as the allowed member.
        const string Source = """
            namespace Parley.Web.Pages;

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
                (5, "Parley.Web.Pages.GraphMenus.TaskPage(WorkingAgent)"),
                (7, "Parley.Web.Pages.GraphMenus.TaskPage(WorkingAgent, string)"),
                (11, "Parley.Web.Pages.GraphMenus.GraphMenus(WorkingAgent)"),
                (15, "Parley.Web.Pages.Card.(primary constructor)"),
            },
            reads);
        Assert.True(MayReadRows.ContainsKey(reads[0].Member!));
        Assert.False(MayReadRows.ContainsKey(reads[1].Member!));
    }

    [Fact]
    public void A_generic_overload_a_nested_type_and_a_type_of_the_same_name_in_another_namespace_are_members_of_their_own()
    {
        // Each has the name of an allowed member, and none is it (lens 3, round 8 on #120).
        const string Pages = """
            namespace Parley.Web.Pages;

            public static class GraphMenus
            {
                public static string TaskPage<T>(WorkingAgent agent) => agent.Posts[0].Name;
            }

            public static class Outer
            {
                public static class GraphMenus
                {
                    private static IEnumerable<int> FreezeEntries(WorkingAgent agent) => agent.Posts.Select(p => 1);
                }
            }

            public sealed class Generic<T>
            {
                public static string TaskPage(WorkingAgent agent) => agent.Posts[0].Name;
            }
            """;
        const string Projects = """
            namespace Parley.Web.Pages.Projects
            {
                public sealed class IndexModel
                {
                    private static HeldUpAgent? Searched(HeldUpAgent agent, string q) => agent.Agent.Posts.Count > 0 ? agent : null;
                }
            }
            """;

        var reads = Reads(Pages).Concat(Reads(Projects)).Select(r => r.Member!).ToList();

        Assert.Equal(
            [
                "Parley.Web.Pages.GraphMenus.TaskPage``1(WorkingAgent)",
                "Parley.Web.Pages.Outer.GraphMenus.FreezeEntries(WorkingAgent)",
                "Parley.Web.Pages.Generic`1.TaskPage(WorkingAgent)",
                "Parley.Web.Pages.Projects.IndexModel.Searched(HeldUpAgent, string)",
            ],
            reads);
        Assert.All(reads, member => Assert.False(MayReadRows.ContainsKey(member), member));
    }

    [Fact]
    public void A_computed_member_on_the_agent_that_reads_its_rows_is_a_member_parley_client_may_not_have()
    {
        // A property, or a method handing back a tuple, would let a surface decide from one row under a name of its own
        // (lens 3, round 9 on #120). Only the declaration and the decision may read the rows in Parley.Client.
        const string Source = """
            namespace Parley.Client.Views;

            public sealed record WorkingAgent(string Name, IReadOnlyList<AgentPost> Posts, AgentOffers Offers)
            {
                public bool HomeFrozen => Posts[0].Frozen;

                public (string Project, bool Frozen) Home() => (Posts[0].Project, Posts[0].Frozen);
            }
            """;

        var reads = Reads(Source);

        Assert.Equal(
            new (int, string?)[]
            {
                (3, "Parley.Client.Views.WorkingAgent.(primary constructor)"),
                (5, "Parley.Client.Views.WorkingAgent.HomeFrozen"),
                (7, "Parley.Client.Views.WorkingAgent.Home()"),
                (7, "Parley.Client.Views.WorkingAgent.Home()"),
            },
            reads);
        Assert.True(MayReadRowsInClient.ContainsKey(reads[0].Member!));
        Assert.False(MayReadRowsInClient.ContainsKey(reads[1].Member!));
        Assert.False(MayReadRowsInClient.ContainsKey(reads[2].Member!));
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

    /// <summary>Every read of an agent's rows in C# source: the line it is on, and the member it is in (<see cref="Member"/>),
    /// or null where it is in no member.</summary>
    private static List<(int Line, string? Member)> Reads(string text) =>
        [.. ReadsDeclared(text).Select(r => (r.Line, r.Member))];

    /// <summary>As <see cref="Reads"/>, with where the member each read is in is declared.</summary>
    private static List<(int Line, string? Member, int Declared)> ReadsDeclared(string text)
    {
        var root = CSharpSyntaxTree.ParseText(text, cancellationToken: TestContext.Current.CancellationToken)
            .GetRoot(TestContext.Current.CancellationToken);

        return
        [
            .. root.DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Where(name => RowNames.Contains(name.Identifier.ValueText))
                .Select(name => (
                    name.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                    Member(name),
                    ((SyntaxNode?)Enclosing(name) ?? PrimaryConstructorOf(name))?.SpanStart ?? -1)),
        ];
    }

    /// <summary>The type whose primary constructor (a record's positional parameters) a node is in, or null.</summary>
    private static TypeDeclarationSyntax? PrimaryConstructorOf(SyntaxNode node) =>
        Enclosing(node) is null && node.Ancestors().OfType<ParameterListSyntax>().FirstOrDefault()?.Parent is TypeDeclarationSyntax type
            ? type
            : null;

    /// <summary>The namespace and every type containing a declaration, outermost first, each type with its generic arity.</summary>
    private static List<string> Containers(SyntaxNode declaration) =>
    [
        .. declaration.AncestorsAndSelf().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(n => n.Name.ToString()),
        .. declaration.AncestorsAndSelf().OfType<BaseTypeDeclarationSyntax>().Reverse()
            .Select(t => t.Identifier.ValueText + (t is TypeDeclarationSyntax { TypeParameterList: { } generic } ? "`" + generic.Parameters.Count : "")),
    ];

    /// <summary>The method, constructor, property or field a node is in; a local function counts for its member.</summary>
    private static MemberDeclarationSyntax? Enclosing(SyntaxNode node) =>
        node.Ancestors().OfType<MemberDeclarationSyntax>()
            .FirstOrDefault(m => m is not BaseTypeDeclarationSyntax and not BaseNamespaceDeclarationSyntax);

    /// <summary>The member a node is in, as a key no other member shares: the namespace, every containing type with its
    /// generic arity, the member's name, its type-parameter count and its parameter types, as in
    /// <c>Parley.Web.Pages.GraphMenus.TaskPage(WorkingAgent)</c>, <c>Outer`1.Inner.Run``1(string)</c> or
    /// <c>Parley.Web.Pages.IndexModel.Count</c>; null where it is in no member.</summary>
    /// <remarks>
    /// <b>Qualified in full</b> (lens 3, round 8 on #120). A bare type name let a generic overload, a nested type of the same
    /// name, or a page model of the same name in another folder's namespace (Razor gives each folder its own
    /// <c>IndexModel</c>) pass as the member that was argued for.
    /// </remarks>
    private static string? Member(SyntaxNode node)
    {
        if (Enclosing(node) is not { } member)
        {
            // A record's positional parameters are its primary constructor: named as one, so the declaration can be allowed.
            return PrimaryConstructorOf(node) is { } type ? string.Join('.', Containers(type)) + ".(primary constructor)" : null;
        }

        var types = member.Ancestors().OfType<BaseTypeDeclarationSyntax>().Reverse()
            .Select(t => t.Identifier.ValueText + (t is TypeDeclarationSyntax { TypeParameterList: { } generic } ? "`" + generic.Parameters.Count : ""))
            .ToList();

        if (types.Count == 0)
        {
            return null;
        }

        var space = member.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(n => n.Name.ToString());

        static string Parameters(ParameterListSyntax list) =>
            "(" + string.Join(", ", list.Parameters.Select(p => string.Concat((p.Type?.ToString() ?? "").Where(c => !char.IsWhiteSpace(c))))) + ")";

        static string Generic(TypeParameterListSyntax? list) => list is { } l ? "``" + l.Parameters.Count : "";

        var name = member switch
        {
            MethodDeclarationSyntax method => method.Identifier.ValueText + Generic(method.TypeParameterList) + Parameters(method.ParameterList),
            ConstructorDeclarationSyntax constructor => constructor.Identifier.ValueText + Parameters(constructor.ParameterList),
            PropertyDeclarationSyntax property => property.Identifier.ValueText,
            FieldDeclarationSyntax field => string.Join(", ", field.Declaration.Variables.Select(v => v.Identifier.ValueText)),
            BaseMethodDeclarationSyntax other => other.Kind() + Parameters(other.ParameterList),
            _ => null,
        };

        return name is null ? null : string.Join('.', space.Concat(types).Append(name));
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

    /// <summary>The C# files a project under <paramref name="root"/> compiles from outside its folder: every
    /// <c>Compile Include</c> in its project file, as <c>src/InboxCollection.cs</c> is linked into Parley.Client.</summary>
    /// <remarks>MSBuild reads a backslash in an item path as a separator on every platform, so it is turned into this one's:
    /// on Linux and macOS a backslash is an ordinary character in a file name, and every linked file went unread there.</remarks>
    private static IEnumerable<string> Linked(string root) =>
        Directory.GetFiles(root, "*.csproj")
            .SelectMany(project => System.Xml.Linq.XDocument.Load(project).Descendants()
                .Where(e => e.Name.LocalName == "Compile" && e.Attribute("Include") is not null)
                .Select(e => Path.GetFullPath(Path.Combine(root, e.Attribute("Include")!.Value
                    .Replace("$(MSBuildThisFileDirectory)", "", StringComparison.Ordinal)
                    .Replace('\\', Path.DirectorySeparatorChar)))))
            .Where(File.Exists);

    [Fact]
    public void Parley_clients_scan_reads_the_files_it_links_from_outside_its_folder()
    {
        var linked = Linked(RepositoryPath("src/Parley.Client")).Select(Path.GetFileName).ToList();

        Assert.Contains("InboxCollection.cs", linked);
        Assert.Contains("FilePlacement.cs", linked);
    }

    [Fact]
    public void The_agent_is_built_from_no_rows_fact_but_its_name_and_turns()
    {
        // A new positional field on WorkingAgent filled from one row's fact (HomeFrozen from best.Agent.Frozen) would hand a
        // surface that fact under a name the scan cannot see (lens 3 on PR 120). Every argument and initialiser of whatever
        // could build or rebuild the agent in WorkNow may read a row's record only for its name and its turns. Held by syntax,
        // and only that far: a fact copied to a local first and the local passed is not seen. A new property on WorkingAgent
        // is caught by the reflection test beside this one, until someone reviews it.
        var code = File.ReadAllText(RepositoryPath("src/Parley.Client/Views/WorkNow.cs"));

        Assert.Equal(["Name", "Turns"], RowFactsBuiltInto(code).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("var a = new WorkingAgent(best.Agent.Name.Value, busiest.Now, HomeFrozen: best.Agent.Frozen);")]
    [InlineData("var a = new Parley.Client.Views.WorkingAgent(best.Agent.Frozen);")]
    [InlineData("WorkingAgent a = new(best.Agent.Frozen);")]
    [InlineData("var a = new WorkingAgent(x) { Folded = best.Agent.Frozen };")]
    [InlineData("var b = a with { Folded = best.Agent.Frozen };")]
    [InlineData("var a = new WorkingAgent(best.Agent?.Frozen ?? false);")]
    [InlineData("var a = new WorkingAgent(best?.Agent.Frozen ?? false);")]
    public void Each_shape_that_builds_the_agent_from_a_rows_freeze_is_seen(string code)
    {
        Assert.Contains("Frozen", RowFactsBuiltInto(code));
    }

    [Fact]
    public void The_agents_properties_are_the_ones_reviewed()
    {
        // A new property on WorkingAgent fails here until somebody reviews whether it carries one row's fact past the
        // agent-wide decision (lens 3 on PR 120).
        var properties = typeof(WorkingAgent).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .Order(StringComparer.Ordinal);

        Assert.Equal(
            ["Background", "Current", "FilterHidesRows", "Folded", "Key", "Name", "Now", "Offers", "PartlyRead", "Posts", "Queued", "Stalled", "Tasks", "TasksProject"],
            properties);
    }

    /// <summary>Each fact of a row's agent record (<c>x.Agent.Fact</c>) read by an argument or initialiser of whatever could
    /// build or rebuild a <c>WorkingAgent</c>.</summary>
    private static IEnumerable<string> RowFactsBuiltInto(string code)
    {
        var root = CSharpSyntaxTree.ParseText(code, cancellationToken: TestContext.Current.CancellationToken)
            .GetRoot(TestContext.Current.CancellationToken);

        // What could build or rebuild an agent: a creation naming WorkingAgent (bare or qualified), any target-typed new(...),
        // whose type syntax cannot tell, and any with expression, whose type syntax cannot tell either. Their arguments and
        // initialisers are read.
        static bool NamesTheAgent(TypeSyntax type) =>
            type is IdentifierNameSyntax { Identifier.ValueText: "WorkingAgent" }
            || type is QualifiedNameSyntax { Right.Identifier.ValueText: "WorkingAgent" };

        var built = root.DescendantNodes()
            .Where(node => node switch
            {
                ObjectCreationExpressionSyntax created => NamesTheAgent(created.Type),
                ImplicitObjectCreationExpressionSyntax => true,
                WithExpressionSyntax => true,
                _ => false,
            })
            .SelectMany(node => node switch
            {
                BaseObjectCreationExpressionSyntax created =>
                    (created.ArgumentList?.Arguments.Select(a => (SyntaxNode)a) ?? []).Concat(created.Initializer?.Expressions ?? []),
                WithExpressionSyntax with => with.Initializer.Expressions.Select(e => (SyntaxNode)e),
                _ => [],
            });

        // x.Agent.Fact, x?.Agent.Fact (a member binding for Agent) and x.Agent?.Fact (a conditional access on x.Agent).
        static bool IsAgent(ExpressionSyntax expression) =>
            expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Agent" }
                or MemberBindingExpressionSyntax { Name.Identifier.ValueText: "Agent" };

        return built.SelectMany(part => part.DescendantNodesAndSelf())
            .SelectMany(node => node switch
            {
                MemberAccessExpressionSyntax access when IsAgent(access.Expression) => [access.Name.Identifier.ValueText],
                ConditionalAccessExpressionSyntax { Expression: var agent, WhenNotNull: var then } when IsAgent(agent) =>
                    then.DescendantNodesAndSelf().OfType<MemberBindingExpressionSyntax>().Take(1).Select(b => b.Name.Identifier.ValueText),
                _ => Enumerable.Empty<string>(),
            });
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
