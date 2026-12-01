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
    /// <summary>Each member of the web console that may read an agent's rows, by its name and parameter list so an overload
    /// is a member of its own, and why that is not an act decided from one.</summary>
    private static readonly Dictionary<string, string> MayReadRows = new(StringComparer.Ordinal)
    {
        ["GraphMenus.FreezeEntries(WorkingAgent agent)"] = "Freeze and Unfreeze are per project, as a freeze is kept (SPEC.md §14).",
        ["GraphMenus.TaskPage(WorkingAgent agent)"] = "Finds the agent's name in the project that named its tasks; offers no act.",
        ["IndexModel.Searched(HeldUpAgent agent, string q)"] = "Matches the person's search against the agent's name in any project; offers no act.",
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
            var source = path.EndsWith(".cs", StringComparison.Ordinal);

            // Prose in a comment reads nothing, wherever on a line the comment sits, and code beside it is still read.
            foreach (Match read in RowRead().Matches(source ? Blanked(text, literals: false) : BlankedMarkup(text)))
            {
                var lineStart = text.LastIndexOf('\n', Math.Max(0, read.Index - 1)) + 1;
                var member = source ? Enclosing(text, read.Index) : null;

                if (member is null || !MayReadRows.ContainsKey(member))
                {
                    var line = text[..read.Index].Count(c => c == '\n') + 1;
                    var lineEnd = text.IndexOf('\n', read.Index);
                    var where = member
                        ?? (source
                            ? "in no member the scan can name, such as one with no access modifier: " + text[lineStart..(lineEnd < 0 ? text.Length : lineEnd)].Trim()
                            : "markup");
                    found.Add($"{Path.GetRelativePath(root, path)}:{line} ({where})");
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

        Assert.Equal("GraphMenus.Agent(WorkingAgent agent)", Enclosing(Source, Source.IndexOf("Posts", StringComparison.Ordinal)));

        // A Razor comment hides only itself, every line of a long one: code after it on the same line is still read.
        const string Markup = "@* a note *@ @agent.Posts[0].Name\n@* Posts\n   Posts *@\n<p>@agent.Offers.Home.Name</p>";
        var reads = RowRead().Matches(BlankedMarkup(Markup)).Select(m => m.Index).ToList();

        Assert.Equal([Markup.IndexOf("Posts[0]", StringComparison.Ordinal)], reads);
    }

    [Fact]
    public void An_overload_of_a_member_that_may_read_rows_is_a_member_of_its_own()
    {
        // An overload that picks a row and hands it on would otherwise pass as the allowed member (lens 3 on #120).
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
            """;

        var allowed = Enclosing(Source, Source.IndexOf("Posts", StringComparison.Ordinal));
        var overload = Enclosing(Source, Source.IndexOf("Posts.First", StringComparison.Ordinal));
        var constructor = Enclosing(Source, Source.LastIndexOf("Posts", StringComparison.Ordinal));

        Assert.Equal("GraphMenus.TaskPage(WorkingAgent agent)", allowed);
        Assert.True(MayReadRows.ContainsKey(allowed!));
        Assert.Equal("GraphMenus.TaskPage(WorkingAgent agent, string action)", overload);
        Assert.False(MayReadRows.ContainsKey(overload!));
        Assert.Equal("GraphMenus.GraphMenus(WorkingAgent agent)", constructor);
    }

    [Fact]
    public void The_scan_names_the_member_a_read_is_in_and_not_the_last_method_before_it()
    {
        // A property or a field declared after a method is its own member (lens 3 on #120), a lambda's braces do not end a
        // method early, and a brace in a string or a comment counts for nothing.
        const string Source = """
            public static class GraphMenus
            {
                public static IReadOnlyList<GraphEntry> TaskPage(WorkingAgent agent)
                {
                    var text = "}}{";
                    // }
                    return agent.Tasks.Select(t => { return t; }).Where(t => t.Posts is null).ToList();
                }

                public static int Count => agent.Posts.Count;

                private static readonly int Field = agent.Posts.Count;

                public static (List<AgentPost> Rows, int N) Pair(WorkingAgent agent) { return default; }
            }
            """;
        int At(string marker, int skip = 0)
        {
            var at = -1;

            for (var i = 0; i <= skip; i++)
            {
                at = Source.IndexOf(marker, at + 1, StringComparison.Ordinal);
            }

            return at;
        }

        Assert.Equal("GraphMenus.TaskPage(WorkingAgent agent)", Enclosing(Source, At("Posts")));
        Assert.Equal("GraphMenus.Count", Enclosing(Source, At("Posts", 1)));
        Assert.Equal("GraphMenus.Field", Enclosing(Source, At("Posts", 2)));
        Assert.Equal("GraphMenus.Pair(WorkingAgent agent)", Enclosing(Source, At("AgentPost")));

        // Between members is in none, so a read there is found; a type is never taken for a member.
        Assert.Null(Enclosing(Source, At("\n\n    public static int")));
        Assert.DoesNotMatch(MemberDeclaration(), "public sealed record GraphEntry(string Label, string Href);");
        Assert.DoesNotMatch(MemberDeclaration(), "public static class GraphMenus\n{");
    }

    /// <summary>A read of an agent's rows: its <c>Posts</c>, or a row by its type.</summary>
    [GeneratedRegex(@"\bPosts\b|\bAgentPost\b")]
    private static partial Regex RowRead();

    [GeneratedRegex(@"\b(?:class|record|struct|interface)\s+(\w+)")]
    private static partial Regex TypeDeclaration();

    /// <summary>A method, constructor, property or field: modifiers with an access modifier among them, a type (none for a
    /// constructor), a name, then what opens its body or ends it. Local functions carry no access modifier, so a read in one
    /// counts for its method.</summary>
    [GeneratedRegex(
        @"^[ \t]*(?=[^\n]*\b(?:public|private|internal|protected)\b)(?>(?:(?:public|private|internal|protected|static|readonly|async|override|sealed|virtual|abstract|new|partial|required|const|extern|volatile)\s+)+)(?!(?:class|record|struct|interface|enum|delegate)\b)(?:[\w<>\[\]?,.() ]+?\s+)?(\w+)\s*(?=\(|\{|=>|=|;)",
        RegexOptions.Multiline)]
    private static partial Regex MemberDeclaration();

    /// <summary>The type and member a position falls in, as <c>Type.Member(parameters)</c> for a method or constructor and
    /// <c>Type.Member</c> for a property or field, each the innermost whose extent holds it, or null where it is in no member
    /// the scan can name (markup, or between members).</summary>
    /// <remarks>The parameter list is part of the name, so an overload of a member that may read rows is a member of its
    /// own and must be argued for (lens 3 on #120).</remarks>
    private static string? Enclosing(string text, int at)
    {
        var code = Blanked(text);

        static (int Start, int End, string Name)? Innermost(IEnumerable<Match> declarations, string code, int at, bool parameters) =>
            declarations
                .Select(m => (Start: m.Index, End: Extent(code, m.Index + m.Length), Name: m.Groups[1].Value + (parameters ? Parameters(code, m.Index + m.Length) : "")))
                .Where(d => d.Start <= at && at < d.End)
                .OrderByDescending(d => d.Start)
                .Cast<(int, int, string)?>()
                .FirstOrDefault();

        var type = Innermost(TypeDeclaration().Matches(code), code, at, parameters: false);
        var member = Innermost(MemberDeclaration().Matches(code), code, at, parameters: true);

        return type is null || member is null || member.Value.Start < type.Value.Start ? null : $"{type.Value.Name}.{member.Value.Name}";
    }

    /// <summary>A method's parameter list as written, its spaces made one, or empty for a property or field.</summary>
    private static string Parameters(string code, int from)
    {
        var open = from;

        while (open < code.Length && char.IsWhiteSpace(code[open]))
        {
            open++;
        }

        if (open >= code.Length || code[open] != '(')
        {
            return "";
        }

        var depth = 0;

        for (var i = open; i < code.Length; i++)
        {
            depth += code[i] == '(' ? 1 : code[i] == ')' ? -1 : 0;

            if (depth == 0)
            {
                return string.Join(' ', code[open..(i + 1)].Split((char[])[' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                    .Replace("( ", "(", StringComparison.Ordinal)
                    .Replace(" )", ")", StringComparison.Ordinal);
            }
        }

        return "";
    }

    /// <summary>Where a declaration ends: at the brace that closes its body, or at the semicolon that ends an expression
    /// body, an initialiser or a positional record, counting brackets of every kind.</summary>
    private static int Extent(string code, int from)
    {
        var depth = 0;
        var expression = false;

        for (var i = from; i < code.Length; i++)
        {
            switch (code[i])
            {
                case '(' or '[':
                    depth++;
                    break;
                case ')' or ']':
                    depth--;
                    break;
                case '{':
                    depth++;
                    break;
                case '}':
                    depth--;

                    if (depth == 0 && !expression)
                    {
                        return i + 1;
                    }

                    break;
                case '=' when depth == 0 && !expression:
                    expression = true;
                    break;
                case ';' when depth == 0:
                    return i + 1;
            }
        }

        return code.Length;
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

    /// <summary>The source with every comment, string and character literal made spaces, so its brackets can be counted.</summary>
    /// <param name="text">The source.</param>
    /// <param name="literals">Whether strings and characters are made spaces too; false to blank comments only, as the
    /// scan for row reads does, since an interpolated string's holes are code.</param>
    private static string Blanked(string text, bool literals = true)
    {
        var code = text.ToCharArray();
        var i = 0;

        void Blank(int from, int to)
        {
            for (var k = from; k < to && k < code.Length; k++)
            {
                if (code[k] != '\n')
                {
                    code[k] = ' ';
                }
            }
        }

        while (i < text.Length)
        {
            if (text.AsSpan(i).StartsWith("//"))
            {
                var end = text.IndexOf('\n', i);
                end = end < 0 ? text.Length : end;
                Blank(i, end);
                i = end;
            }
            else if (text.AsSpan(i).StartsWith("/*"))
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                end = end < 0 ? text.Length : end + 2;
                Blank(i, end);
                i = end;
            }
            else if (text[i] == '"' || (text[i] is '$' or '@' && i + 1 < text.Length && text[i + 1] is '"' or '$' or '@'))
            {
                var start = i;
                var verbatim = false;

                while (i < text.Length && text[i] is '$' or '@')
                {
                    verbatim |= text[i] == '@';
                    i++;
                }

                var quotes = 0;

                while (i < text.Length && text[i] == '"')
                {
                    quotes++;
                    i++;
                }

                if (quotes >= 3)
                {
                    var close = new string('"', quotes);
                    var end = text.IndexOf(close, i, StringComparison.Ordinal);
                    i = end < 0 ? text.Length : end + quotes;
                }
                else if (quotes == 2)
                {
                    // An empty string.
                }
                else
                {
                    while (i < text.Length)
                    {
                        if (!verbatim && text[i] == '\\')
                        {
                            i += 2;
                        }
                        else if (text[i] == '"' && verbatim && i + 1 < text.Length && text[i + 1] == '"')
                        {
                            i += 2;
                        }
                        else if (text[i] == '"')
                        {
                            i++;
                            break;
                        }
                        else
                        {
                            i++;
                        }
                    }
                }

                if (literals)
                {
                    Blank(start, i);
                }
            }
            else if (text[i] == '\'')
            {
                var end = text[i + 1] == '\\' ? text.IndexOf('\'', i + 3) : i + 2;
                end = end < 0 ? text.Length : end + 1;

                if (literals)
                {
                    Blank(i, end);
                }

                i = end;
            }
            else
            {
                i++;
            }
        }

        return new string(code);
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
