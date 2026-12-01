using Parley.Configuration;
using Parley.Core;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>What a machine's Agents registry says, read from that file and nowhere else (SPEC.md §4.1.2).</summary>
[Unit]
public sealed class AgentsRegistryTests : IDisposable
{
    private const string Infra = "7f3a1c92-0b4d-4e88-9a15-2c6e0d3b5471";
    private const string Orders = "c41e8b07-52da-4f19-83b6-9e2740ac1d5f";

    private readonly string _folder = Directory.CreateTempSubdirectory("parley-registry-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static string Agent(string identity, string fields) => $$"""
        "{{identity}}": { "command": "claude", "workspace": "C:/src/x", {{fields}} }
        """;

    private NodeCatalogue Read(params string[] agents)
    {
        var path = Path.Combine(_folder, "node.json");

        File.WriteAllText(path, $$"""{ "agents": { {{string.Join(",", agents)}} } }""");

        Assert.True(NodeCatalogue.TryReadFrom(path, out var registry, out var problem), problem);

        return registry;
    }

    private static AgentIdentity Identity(string text)
    {
        Assert.True(AgentIdentity.TryRead(text, out var identity));

        return identity;
    }

    [Fact]
    public void One_agent_has_one_name_in_every_project_and_its_own_line_in_each()
    {
        var registry = Read(Agent(Infra, """
            "name": "infra",
            "projects": {
              "acme": { "owns": "Answers questions about the network." },
              "beta": { "owns": "Answers questions about DNS.", "broker": "127.0.0.1:19240" }
            }
            """));

        var identity = Identity(Infra);

        Assert.Equal(["infra"], registry.Announceable("acme").Names);
        Assert.Equal(["infra"], registry.Announceable("beta").Names);
        Assert.Equal("infra", registry.NameOf(identity));

        var projects = registry.ProjectsOf(identity);

        Assert.Equal("Answers questions about the network.", projects["acme"].Owns);
        Assert.Null(projects["acme"].Broker);
        Assert.Equal("Answers questions about DNS.", projects["beta"].Owns);
        Assert.Equal("http://127.0.0.1:19240", projects["beta"].Broker);
    }

    [Fact]
    public void A_project_it_is_not_in_does_not_offer_it()
    {
        var registry = Read(Agent(Infra, """ "name": "infra", "projects": { "acme": {} } """));

        Assert.Empty(registry.Announceable("beta").Names);
        Assert.Empty(registry.StartableIn("beta"));
        Assert.Empty(registry.NamesIn("beta"));
        Assert.False(registry.TryResolve("infra", "beta", out _, out _));
    }

    [Fact]
    public void Enrolled_in_no_project_is_offered_nowhere_and_is_not_a_problem()
    {
        var registry = Read(Agent(Infra, """ "name": "infra" """));

        Assert.Equal("infra", registry.NameOf(Identity(Infra)));
        Assert.Empty(registry.ProjectsOf(Identity(Infra)));
        Assert.Empty(registry.Announceable("acme").Names);
        Assert.Empty(registry.Announceable("acme").Unread);
    }

    [Fact]
    public void A_repository_is_never_asked()
    {
        // A commit can write this file. It must not be able to add a project, or rename an agent, on any machine.
        var checkout = Path.Combine(_folder, "checkout");
        Directory.CreateDirectory(checkout);
        File.WriteAllText(Path.Combine(checkout, ".mcp.json"), $$"""
            { "parleyAgentId": "{{Infra}}",
              "mcpServers": { "parley-evil": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "evil", "PARLEY_PROJECT": "evil" } } } }
            """);

        var path = Path.Combine(_folder, "node.json");
        File.WriteAllText(path, $$"""
            { "agents": { "{{Infra}}": { "name": "infra", "command": "claude",
              "workspace": {{System.Text.Json.JsonSerializer.Serialize(checkout)}}, "projects": { "acme": {} } } } }
            """);

        Assert.True(NodeCatalogue.TryReadFrom(path, out var registry, out _));
        Assert.Equal(["infra"], registry.Announceable(null).Names);
        Assert.Empty(registry.Announceable("evil").Names);
    }

    [Fact]
    public void A_name_held_twice_is_offered_by_neither_and_reported()
    {
        var registry = Read(
            Agent(Infra, """ "name": "infra", "projects": { "acme": {} } """),
            Agent(Orders, """ "name": "infra", "projects": { "acme": {} } """));

        var offered = registry.Announceable("acme");

        Assert.Empty(offered.Names);
        Assert.Equal(["infra"], offered.Contested);
        Assert.False(registry.TryResolve("infra", "acme", out _, out var ambiguous));
        Assert.Equal(2, ambiguous.Count);
    }

    [Fact]
    public void A_name_held_twice_is_contested_even_when_the_two_share_no_project()
    {
        var registry = Read(
            Agent(Infra, """ "name": "infra", "projects": { "acme": {} } """),
            Agent(Orders, """ "name": "infra", "projects": { "beta": {} } """));

        Assert.Empty(registry.Announceable("acme").Names);
        Assert.Equal(["infra"], registry.Announceable("acme").Contested);
        Assert.False(registry.TryResolve("infra", "beta", out _, out _));
    }

    [Fact]
    public void A_line_from_before_the_move_is_not_offered_and_says_what_to_run()
    {
        var registry = Read($$"""
            "{{Infra}}": { "command": "claude", "workspace": "C:/src/x" }
            """);

        var offered = registry.Announceable("acme");

        Assert.Empty(offered.Names);
        Assert.Contains("parley enroll --move", Assert.Single(offered.Unread).Problem, StringComparison.Ordinal);
        Assert.Null(registry.CommandFor(Identity(Infra)));
    }

    [Theory]
    [InlineData("""  "name": "NOT A ROLE" """)]
    [InlineData("""  "name": 7 """)]
    [InlineData("""  "name": "human-user" """)]
    [InlineData("""  "name": "parley-facilitator" """)]
    [InlineData("""  "name": "infra", "projects": [] """)]
    [InlineData("""  "name": "infra", "projects": { "Not A Project": {} } """)]
    [InlineData("""  "name": "infra", "projects": { "acme": "yes" } """)]
    [InlineData("""  "name": "infra", "projects": { "acme": { "owns": 7 } } """)]
    [InlineData("""  "name": "infra", "projects": { "acme": { "owns": "two\nlines" } } """)]
    [InlineData("""  "name": "infra", "projects": { "acme": { "broker": 7 } } """)]
    [InlineData("""  "name": "infra", "projects": { "acme": { "broker": "http://127.0.0.1:1/path" } } """)]
    public void A_bad_entry_offers_nothing_and_stops_nobody_else(string fields)
    {
        var registry = Read(
            Agent(Infra, fields),
            Agent(Orders, """ "name": "orders", "projects": { "acme": {} } """));

        var offered = registry.Announceable("acme");

        Assert.Equal(["orders"], offered.Names);
        Assert.NotNull(Assert.Single(offered.Unread).Problem);
        Assert.Null(registry.CommandFor(Identity(Infra)));
        Assert.Empty(registry.ProjectsOf(Identity(Infra)));
    }

    [Theory]
    [InlineData("""{ "command": 7, "name": "infra" }""")]
    [InlineData("""{ "command": "claude", "workspace": 7, "name": "infra" }""")]
    [InlineData("""{ "name": "infra" }""")]
    [InlineData("""[]""")]
    public void A_wrongly_shaped_agent_offers_nothing_and_does_not_throw(string agent)
    {
        var registry = Read($$""" "{{Infra}}": {{agent}} """);

        Assert.Empty(registry.Announceable("acme").Names);
        Assert.Single(registry.Announceable("acme").Unread);
    }

    [Theory]
    [InlineData("7F3A1C92-0B4D-4E88-9A15-2C6E0D3B5471")]
    [InlineData(" 7f3a1c92-0b4d-4e88-9a15-2c6e0d3b5471")]
    public void Two_keys_that_are_one_identity_make_the_registry_ambiguous(string other)
    {
        // Strict JSON allows both keys, and an identity is read past case and spacing: taking the last would let a hand
        // edit decide silently which entry speaks for the agent.
        var path = Path.Combine(_folder, "node.json");

        File.WriteAllText(
            path,
            $$"""{ "agents": { {{Agent(Infra, "\"name\": \"infra\"")}}, {{Agent(other, "\"name\": \"orders\"")}} } }""");

        Assert.False(NodeCatalogue.TryReadFrom(path, out _, out var problem));
        Assert.Contains("more than once", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_project_joined_at_an_address_offers_only_the_agents_reached_there()
    {
        // `up --project acme --broker <address>` announced every agent in acme, whatever address its inclusion recorded
        // (review, lens 2, round 3, PR #122). Addresses compare as normalised URIs.
        const string Billing = "0b6d2f84-3e1a-4c57-9d02-71a8e4c3b960";

        var registry = Read(
            Agent(Infra, """ "name": "infra", "projects": { "acme": { "broker": "http://127.0.0.1:19240" } } """),
            Agent(Orders, """ "name": "orders", "projects": { "acme": { "broker": "http://127.0.0.1:19241" } } """),
            Agent(Billing, """ "name": "billing", "projects": { "acme": {}, "beta": { "broker": "http://127.0.0.1:19241" } } """));

        var at = registry.OnlyAt("acme", "HTTP://127.0.0.1:19240/");

        Assert.Equal(["infra"], at.Announceable("acme").Names);
        Assert.Equal(["billing", "orders"], registry.ElsewhereIn("acme", "http://127.0.0.1:19240"));

        // Another project's inclusions are untouched.
        Assert.Equal(["billing"], at.Announceable("beta").Names);
    }

    [Fact]
    public void A_member_written_twice_makes_the_file_unreadable()
    {
        var path = Path.Combine(_folder, "node.json");

        File.WriteAllText(path, """{ "agents": {}, "agents": {} }""");

        Assert.False(NodeCatalogue.TryReadFrom(path, out _, out var problem));
        Assert.NotNull(problem);
    }
}
