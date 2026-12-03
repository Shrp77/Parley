using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Parley.Configuration;
using Parley.Core;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>Every change to an agent in the Agents registry edits its fields in place (SPEC.md §4.1.2).</summary>
[Unit]
public sealed partial class AgentsRegistryWritesTests : IDisposable
{
    private const string Infra = "7f3a1c92-0b4d-4e88-9a15-2c6e0d3b5471";
    private const string Orders = "c41e8b07-52da-4f19-83b6-9e2740ac1d5f";

    private static readonly ProjectName Acme = ProjectName.Create("acme");
    private static readonly ProjectName Beta = ProjectName.Create("beta");

    private readonly string _folder = Directory.CreateTempSubdirectory("parley-registry-writes-").FullName;

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static AgentIdentity Identity(string text)
    {
        Assert.True(AgentIdentity.TryRead(text, out var identity));

        return identity;
    }

    private NodeCatalogue Reread(JsonObject agents)
    {
        var path = Path.Combine(_folder, "node.json");

        File.WriteAllText(path, new JsonObject { ["agents"] = agents.DeepClone() }.ToJsonString());

        Assert.True(NodeCatalogue.TryReadFrom(path, out var registry, out var problem), problem);

        return registry;
    }

    [Fact]
    public void Enrolling_then_including_in_two_projects_reads_back_as_one_agent_in_both()
    {
        var agents = new JsonObject();
        var infra = Identity(Infra);

        Assert.Null(AgentsRegistry.Enrol(agents, infra, "infra", "C:/src/infra"));
        Assert.True(AgentsRegistry.Include(agents, infra, Acme));
        Assert.True(AgentsRegistry.Include(agents, infra, Beta, broker: "127.0.0.1:19240"));
        Assert.True(AgentsRegistry.SetOwns(agents, infra, Acme, "Answers questions about the network."));

        var registry = Reread(agents);

        Assert.Equal("infra", registry.NameOf(infra));
        Assert.Equal(["infra"], registry.Announceable("acme").Names);
        Assert.Equal(["infra"], registry.Announceable("beta").Names);
        Assert.Equal("Answers questions about the network.", registry.ProjectsOf(infra)["acme"].Owns);
        Assert.Null(registry.ProjectsOf(infra)["beta"].Owns);
    }

    [Fact]
    public void Every_change_keeps_what_it_does_not_know_about()
    {
        var infra = Identity(Infra);
        var agents = JsonNode.Parse($$"""
            {
              "{{Infra}}": {
                "name": "infra", "command": "claude", "workspace": "C:/src/infra", "kept": 1,
                "projects": { "acme": { "owns": "Answers questions.", "kept": 2 } }
              }
            }
            """)!.AsObject();

        Assert.Null(AgentsRegistry.Enrol(agents, infra, "infra", "C:/src/infra"));
        Assert.True(AgentsRegistry.Include(agents, infra, Acme));
        Assert.True(AgentsRegistry.Include(agents, infra, Beta));
        Assert.True(AgentsRegistry.SetOwns(agents, infra, Acme, "Answers questions about DNS."));
        Assert.Null(AgentsRegistry.Rename(agents, infra, "network"));
        Assert.True(AgentsRegistry.Exclude(agents, infra, Beta));

        var agent = agents[Infra]!.AsObject();

        Assert.Equal(1, agent["kept"]!.GetValue<int>());
        Assert.Equal(2, agent["projects"]!["acme"]!["kept"]!.GetValue<int>());
        Assert.Equal("Answers questions about DNS.", agent["projects"]!["acme"]!["owns"]!.GetValue<string>());
        Assert.Equal("network", agent["name"]!.GetValue<string>());
    }

    [Fact]
    public void A_name_another_agent_holds_is_refused_and_nothing_is_written()
    {
        var agents = new JsonObject();

        Assert.Null(AgentsRegistry.Enrol(agents, Identity(Infra), "infra", "C:/src/infra"));
        Assert.Null(AgentsRegistry.Enrol(agents, Identity(Orders), "orders", "C:/src/orders"));
        var before = agents.ToJsonString();

        Assert.Contains("C:/src/infra", AgentsRegistry.Enrol(agents, Identity(Orders), "infra", "C:/src/orders"),
            StringComparison.Ordinal);
        Assert.Contains("C:/src/infra", AgentsRegistry.Rename(agents, Identity(Orders), "infra"),
            StringComparison.Ordinal);
        Assert.Equal(before, agents.ToJsonString());
    }

    [Fact]
    public void Including_under_another_name_does_not_rename_the_agent_everywhere()
    {
        var agents = new JsonObject();
        var infra = Identity(Infra);

        Assert.Null(AgentsRegistry.Enrol(agents, infra, "infra", "C:/src/infra"));

        var refused = AgentsRegistry.Enrol(agents, infra, "network", "C:/src/infra");

        Assert.Contains("'infra'", refused, StringComparison.Ordinal);
        Assert.Equal("infra", agents[Infra]!["name"]!.GetValue<string>());
    }

    [Fact]
    public void A_line_is_not_written_for_a_project_the_agent_is_not_in()
    {
        var agents = new JsonObject();
        var infra = Identity(Infra);

        Assert.Null(AgentsRegistry.Enrol(agents, infra, "infra", "C:/src/infra"));

        Assert.False(AgentsRegistry.SetOwns(agents, infra, Acme, "Answers questions."));
        Assert.Empty(agents[Infra]!["projects"]!.AsObject());
    }

    [Fact]
    public void Forgetting_is_refused_while_the_agent_is_still_in_a_project()
    {
        var agents = new JsonObject();
        var infra = Identity(Infra);

        Assert.Null(AgentsRegistry.Enrol(agents, infra, "infra", "C:/src/infra"));
        Assert.True(AgentsRegistry.Include(agents, infra, Acme));

        Assert.Contains("'acme'", AgentsRegistry.Forget(agents, infra), StringComparison.Ordinal);
        Assert.True(agents.ContainsKey(Infra));

        Assert.True(AgentsRegistry.Exclude(agents, infra, Acme));
        Assert.Null(AgentsRegistry.Forget(agents, infra));
        Assert.False(agents.ContainsKey(Infra));
    }

    [Theory]
    [InlineData("human-user")]
    [InlineData("parley-facilitator")]
    [InlineData("Infra")]
    [InlineData("infra\n")]
    public void A_name_no_agent_can_have_is_refused(string name)
    {
        var agents = new JsonObject();

        Assert.NotNull(AgentsRegistry.Enrol(agents, Identity(Infra), name, "C:/src/infra"));
        Assert.Empty(agents);
    }

    [Theory]
    [InlineData("""{ "command": "claude", "workspace": "C:/src/infra" }""", "before this version")]
    [InlineData("""{ "name": 5, "projects": {} }""", "name")]
    [InlineData("""{ "name": null, "projects": {} }""", "name")]
    [InlineData("""{ "name": "infra", "command": 5, "projects": {} }""", "command")]
    [InlineData("""{ "name": "infra", "projects": [] }""", "projects")]
    [InlineData("""{ "name": "infra", "projects": null }""", "projects")]
    public void A_hand_edit_the_reader_would_report_is_refused_and_left_as_it_is(string entry, string named)
    {
        var agents = JsonNode.Parse($$"""{ "{{Infra}}": {{entry}} }""")!.AsObject();
        var before = agents.ToJsonString();

        var refused = AgentsRegistry.Enrol(agents, Identity(Infra), "infra", "C:/src/infra");

        Assert.Contains(named, refused, StringComparison.Ordinal);
        Assert.Equal(before, agents.ToJsonString());
    }

    [Fact]
    public void The_move_upgrades_a_line_from_before_in_place_keeping_its_command_and_what_it_does_not_know()
    {
        var infra = Identity(Infra);
        var agents = JsonNode.Parse($$"""
            { "{{Infra}}": { "command": "claude --model opus", "workspace": "C:/src/infra", "kept": 1 } }
            """)!.AsObject();

        Assert.Null(AgentsRegistry.Carry(agents, infra, "infra", "C:/elsewhere"));

        var agent = agents[Infra]!.AsObject();

        Assert.Equal("infra", agent["name"]!.GetValue<string>());
        Assert.Equal("claude --model opus", agent["command"]!.GetValue<string>());
        Assert.Equal("C:/src/infra", agent["workspace"]!.GetValue<string>());
        Assert.Equal(1, agent["kept"]!.GetValue<int>());
        Assert.Empty(agent["projects"]!.AsObject());
        Assert.Equal("infra", Reread(agents).NameOf(infra));
    }

    [Fact]
    public void The_move_refuses_a_name_another_agent_holds_naming_the_holder_and_writes_nothing()
    {
        var agents = new JsonObject();

        Assert.Null(AgentsRegistry.Enrol(agents, Identity(Orders), "orders", "C:/src/orders"));

        var before = agents.ToJsonString();
        var refused = AgentsRegistry.Carry(agents, Identity(Infra), "orders", "C:/src/infra");

        Assert.Contains("C:/src/orders", refused, StringComparison.Ordinal);
        Assert.Equal(before, agents.ToJsonString());
    }

    [Fact]
    public void An_entry_from_before_the_move_is_enrolled_once_its_checkout_names_no_projects()
    {
        var agents = JsonNode.Parse($$"""{ "{{Infra}}": { "command": "claude", "workspace": "C:/src/infra" } }""")!.AsObject();

        Assert.Contains("--move", AgentsRegistry.EnrolRefusal(agents, Identity(Infra), "infra"), StringComparison.Ordinal);
        Assert.Null(AgentsRegistry.Enrol(agents, Identity(Infra), "infra", "C:/src/infra", launchNamesProjects: false));
        Assert.Equal("infra", Reread(agents).NameOf(Identity(Infra)));
    }

    [Fact]
    public void An_entry_under_an_upper_case_key_is_the_same_agent_to_every_writer()
    {
        // Handed in directly, not through Enrolment.AgentsOf: AgentsRegistry finds the entry by parsed identity itself.
        var agents = new JsonObject
        {
            [Infra.ToUpperInvariant()] = JsonNode.Parse("""{ "name": "infra", "command": "claude", "workspace": "C:/src/infra", "projects": {} }"""),
        };

        Assert.Contains(
            "this agent is already called 'infra'",
            AgentsRegistry.EnrolRefusal(agents, Identity(Infra), "shipping", launchNamesProjects: false),
            StringComparison.Ordinal);

        Assert.Null(AgentsRegistry.Enrol(agents, Identity(Infra), "infra", "C:/src/infra", launchNamesProjects: false));
        Assert.True(AgentsRegistry.Include(agents, Identity(Infra), Acme));

        Assert.Equal([Infra], agents.Select(pair => pair.Key));
        Assert.NotNull(agents[Infra]!["projects"]!["acme"]);
    }

    [Fact]
    public void An_inclusion_that_is_not_an_object_is_refused_as_a_hand_edit_and_kept()
    {
        var agents = new JsonObject();

        Assert.Null(AgentsRegistry.Enrol(agents, Identity(Infra), "infra", "C:/src/infra"));
        agents[Infra]!["projects"]!["acme"] = "hand edited";

        Assert.Contains("not an object", AgentsRegistry.IncludeRefusal(agents, Identity(Infra), Acme), StringComparison.Ordinal);
        Assert.False(AgentsRegistry.Include(agents, Identity(Infra), Acme, "http://127.0.0.1:19100"));
        Assert.Equal("hand edited", agents[Infra]!["projects"]!["acme"]!.GetValue<string>());
    }

    [Fact]
    public void Forgetting_an_agent_whose_projects_are_not_an_object_is_refused()
    {
        var agents = new JsonObject();

        Assert.Null(AgentsRegistry.Enrol(agents, Identity(Infra), "infra", "C:/src/infra"));
        agents[Infra]!["projects"] = new JsonArray("acme");

        Assert.Contains("not an object", AgentsRegistry.Forget(agents, Identity(Infra)), StringComparison.Ordinal);
        Assert.NotNull(agents[Infra]);
    }

    [Fact]
    public void An_entry_that_is_not_an_object_is_left_for_the_person_to_see()
    {
        var agents = new JsonObject { [Infra] = "hand edited" };

        Assert.NotNull(AgentsRegistry.Enrol(agents, Identity(Infra), "infra", "C:/src/infra"));
        Assert.False(AgentsRegistry.Include(agents, Identity(Infra), Acme));
        Assert.Equal("hand edited", agents[Infra]!.GetValue<string>());
    }

    /// <summary>
    /// Nothing outside <c>AgentsRegistry</c> assigns an agent's whole object, which is how #103 lost a marker.
    /// </summary>
    [Fact]
    public void Only_the_registry_writes_an_agent_and_only_field_by_field()
    {
        var src = Path.Combine(RepositoryRoot(), "src");
        var offenders = new List<string>();

        // The projects that read or write node.json. Every other project builds JSON for other reasons.
        foreach (var project in new[] { "Parley.Setup", "Parley.Cli", "Parley.Terminal", "Parley.Web", "Parley.Configuration" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(src, project), "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    || string.Equals(Path.GetFileName(file), "AgentsRegistry.cs", StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (var line in File.ReadLines(file))
                {
                    if (Offends(line))
                    {
                        offenders.Add($"{Path.GetRelativePath(src, file)}: {line.Trim()}");
                    }
                }
            }
        }

        Assert.Empty(offenders);
    }

    /// <summary>The scan's patterns catch each way of replacing an agent, and pass the one line that makes the registry.</summary>
    [Theory]
    [InlineData("agents[key] = new JsonObject { [\"command\"] = \"claude\" };", true)]
    [InlineData("registry[identity.ToString()] = built;", true)]
    [InlineData("listed[key] = other.DeepClone();", true)]
    [InlineData("node[\"agents\"]![id] = JsonNode.Parse(text);", true)]
    [InlineData("agents.Add(key, new JsonObject());", true)]
    [InlineData("catalogue[\"agents\"] = agents;", false)]
    [InlineData("agent[\"name\"] == name", false)]
    public void The_scan_catches_what_it_is_for(string line, bool offends) => Assert.Equal(offends, Offends(line));

    private static bool Offends(string line) =>
        (ObjectAssigned().IsMatch(line) || IntoAgents().IsMatch(line))
        && !line.Contains("catalogue[\"agents\"] = agents;", StringComparison.Ordinal);

    // Anything indexed assigned a whole object, or added as one.
    [GeneratedRegex(@"\[[^\]]+\]\s*=\s*(new\s+JsonObject|JsonNode\.Parse|[^;]*\.DeepClone\(\))|\.Add\(\s*[^,()]+,\s*(new\s+JsonObject|JsonNode)")]
    private static partial Regex ObjectAssigned();

    // Anything assigned into something that holds agents, whatever the value.
    [GeneratedRegex(@"\b\w*(agents|listed|registry|catalogue)\s*\[[^\]]+\]\s*=[^=]", RegexOptions.IgnoreCase)]
    private static partial Regex IntoAgents();

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SPEC.md")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("No repository root above the test binary.");
    }
}
