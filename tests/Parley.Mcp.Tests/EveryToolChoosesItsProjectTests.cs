using System.Reflection;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;
using Xunit;

namespace Parley.Mcp.Tests;

/// <summary>
/// That every tool chooses the project it acts in through the one link-choosing function, from its own
/// <c>project</c> argument (SPEC.md §4.1.2; feature 034, T025).
/// </summary>
/// <remarks>
/// <para>
/// A wrong choice sends to the wrong project, and that cannot be seen from a test of any one tool: a tool that took
/// its link some other way would pass every test that runs it in one project. So the source is read. Every tool takes
/// <c>project</c>; its body calls <c>Choose(project)</c> or <c>ChooseEach(project)</c>, once; those two are the only
/// callers of <see cref="AdapterLinks.Choose"/> and <see cref="AdapterLinks.ChooseEach"/>; and nothing in the file
/// reaches a link any other way.
/// </para>
/// <para>
/// The rule itself, several projects and none named refused naming each, is <c>OneAdapterTests</c>'.
/// </para>
/// </remarks>
[Unit]
public sealed class EveryToolChoosesItsProjectTests
{
    private static readonly string Source = RepositoryFile.Read(Path.Combine("src", "Parley.Mcp", "ParleyTools.cs"));

    private static IEnumerable<MethodInfo> ToolMethods() =>
        typeof(ParleyTools)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() is not null);

    [Fact]
    public void Every_tool_takes_an_optional_project()
    {
        var missing = ToolMethods()
            .Where(m => m.GetParameters().SingleOrDefault(p => p.Name == "project") is not
                { ParameterType: var type, HasDefaultValue: true, DefaultValue: null } || type != typeof(string))
            .Select(m => m.Name)
            .ToArray();

        Assert.NotEmpty(ToolMethods());
        Assert.Empty(missing);
    }

    [Fact]
    public void Every_tool_chooses_its_link_from_its_project_once()
    {
        var offenders = new List<string>();

        foreach (var tool in ToolMethods())
        {
            var body = Body(tool.Name);
            var chosen = Regex.Matches(body, @"\bChoose(Each)?\(project\)").Count;
            var any = Regex.Matches(body, @"\bChoose(Each)?\(").Count;

            if (chosen != 1 || any != 1)
            {
                offenders.Add($"{tool.Name}: {chosen} choice(s) from project, {any} in all");
            }
        }

        Assert.Empty(offenders);
    }

    [Fact]
    public void Only_the_two_choosers_ask_the_links_and_nothing_else_reaches_a_link()
    {
        // The one rule is AdapterLinks.Choose. These are the only ways in from this file.
        Assert.Equal(
            ["_links.Choose(project)", "_links.ChooseEach(project)"],
            Regex.Matches(Source, @"_links\.Choose\w*\([^)]*\)").Select(m => m.Value));

        // No link kept on the tools, and none read from the list of projects behind the rule's back.
        Assert.DoesNotMatch(@"private\s+(readonly\s+)?BrokerLink", Source);
        Assert.DoesNotMatch(@"_links\.(Projects|WaitingByProject)\b", Source);
        Assert.DoesNotMatch(@"_links\.Over\(|AdapterLinks\.StartAsync", Source);
    }

    /// <summary>The text of one tool's method, from its signature to the next member.</summary>
    /// <param name="name">The method's name.</param>
    /// <returns>Its signature and body.</returns>
    private static string Body(string name)
    {
        var start = Source.IndexOf($"public async Task<JsonNode> {name}(", StringComparison.Ordinal);

        Assert.True(start >= 0, $"{name} is not declared as a tool is");

        var next = Regex.Match(Source[(start + 1)..], @"\n    (private|public|internal|/// <summary>)");

        return next.Success ? Source.Substring(start, next.Index + 1) : Source[start..];
    }
}
