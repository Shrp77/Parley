using Grpc.Core;
using Grpc.Net.Client;
using Parley.Core;
using Xunit;

namespace Parley.Client.Tests;

/// <summary>
/// The console's multi-project handling: one project's failure is that project's failure.
/// </summary>
[Integration]
public sealed class BrokerDirectoryTests
{
    private static ProjectSettings Project(string name, string endpoint) =>
        new(ProjectName.Create(name), $"{name}.db", endpoint, null);

    private static GrpcChannel Fake(string endpoint) => GrpcChannel.ForAddress(endpoint);

    [Fact]
    public void The_projects_and_what_was_left_out_of_them_come_from_one_look()
    {
        // Each look finds the folder in another state, as one repaired between looks does: a project left out, then not.
        ProjectSettings[] both = [Project("shop", "http://127.0.0.1:5405"), Project("warehouse", "http://127.0.0.1:5406")];
        var looks = 0;
        using var directory = new BrokerDirectory(
            () => ++looks % 2 == 1 ? new ProjectsRead([both[0]], "warehouse could not be read") : new ProjectsRead(both, null),
            Fake);

        for (var i = 0; i < 4; i++)
        {
            var read = directory.Read();

            // Never the short list without its problem, nor the problem beside the whole list.
            Assert.Equal(read.Projects.Count == 1, read.Problem is not null);
        }

        Assert.Equal(4, looks);
    }

    [Fact]
    public void A_message_naming_many_exchanges_looks_at_the_projects_once()
    {
        // A look reads the projects' folder: one for each name held the terminal for seconds at every key.
        var looks = 0;
        using var directory = new BrokerDirectory(
            () =>
            {
                looks++;

                return new ProjectsRead([Project("alpha", "http://127.0.0.1:5405")], null);
            },
            Fake);

        var named = directory.NamesForOneMessage();

        Assert.Equal(0, looks);

        var text = string.Concat(Enumerable.Range(1, 500).Select(n => $"Alpha#{n} api#{n}\n"));
        var found = Parley.Client.Rendering.ExchangeReferences.Find(text, named);

        Assert.Equal(500, found.Count);
        Assert.All(found, one => Assert.Equal("alpha", one.Project));
        Assert.Equal(1, looks);

        // A new message looks again, so a project made since is known.
        _ = directory.NamesForOneMessage()("alpha");

        Assert.Equal(2, looks);
    }

    [Fact]
    public async Task A_value_a_brokers_answer_carries_that_cannot_be_taken_is_that_projects_problem_neutralised_and_bounded()
    {
        // A broker that answers with an agent name outside the grammar, or a time that does not parse: the read fails as that
        // project's problem, never as every project's page, and what it sent is drawn plain and cut short.
        var said = "bad" + (char)0x202E + "value" + new string('x', 2000);
        var outcome = await BrokerDirectory.ReadAsync<int>(() => throw new BrokerAnswerUnreadable(said));

        Assert.False(outcome.Reachable);
        Assert.Contains("bad value", outcome.Problem, StringComparison.Ordinal);
        Assert.DoesNotContain((char)0x202E, outcome.Problem!);
        Assert.True(outcome.Problem!.Length < BrokerAnswerUnreadable.MostSaid + 100, $"{outcome.Problem.Length} characters.");
    }

    [Theory]
    [InlineData("argument")]
    [InlineData("format")]
    public async Task Parleys_own_failure_inside_a_read_is_never_reported_as_the_brokers(string kind)
    {
        // An argument check, or a parse, in Parley's own code fails as it would anywhere: blaming the broker would hide
        // Parley's bug behind a broker that did nothing wrong (lens 1 on PR 120).
        Task<int> Read() => kind == "argument" ? throw new ArgumentException("Parley's own check") : throw new FormatException("Parley's own parse");

        if (kind == "argument")
        {
            await Assert.ThrowsAsync<ArgumentException>(() => BrokerDirectory.ReadAsync(Read));
        }
        else
        {
            await Assert.ThrowsAsync<FormatException>(() => BrokerDirectory.ReadAsync(Read));
        }
    }

    [Fact]
    public async Task An_unreachable_broker_does_not_fail_the_read()
    {
        var outcome = await BrokerDirectory.ReadAsync<int>(
            () => throw new RpcException(new Status(StatusCode.Unavailable, "no broker")));

        Assert.False(outcome.Reachable);
        Assert.NotNull(outcome.Problem);
    }

    [Fact]
    public async Task One_unreachable_project_leaves_another_readable()
    {
        var down = await BrokerDirectory.ReadAsync<string>(
            () => throw new RpcException(new Status(StatusCode.Unavailable, "no broker")));

        var up = await BrokerDirectory.ReadAsync(() => Task.FromResult("roster"));

        Assert.False(down.Reachable);
        Assert.True(up.Reachable);
        Assert.Equal("roster", up.Value);
    }

    [Theory]
    [InlineData(false, "nothing was placed")]
    [InlineData(true, "may or may not have been placed")]
    public async Task A_placement_that_lost_its_connection_says_so_and_never_that_the_broker_is_not_answering(
        bool sentWhole, string said)
    {
        // Lens 1 run 124: a dropped placement reached the person as their file being unreadable, or not at all.
        var outcome = await BrokerDirectory.ReadAsync<int>(
            () => throw new RpcException(new Status(StatusCode.Unavailable, Files.PlacementSaid.Dropped(sentWhole))));

        Assert.False(outcome.Reachable);
        Assert.Contains(said, outcome.Problem, StringComparison.Ordinal);
        Assert.DoesNotContain("not answering", outcome.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refusal_that_is_not_unavailable_is_still_contained()
    {
        var outcome = await BrokerDirectory.ReadAsync<int>(
            () => throw new RpcException(new Status(StatusCode.Unimplemented, "no such method")));

        Assert.False(outcome.Reachable);
        Assert.Contains("refused", outcome.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_projects_holding_the_same_agent_name_stay_distinct()
    {
        // SPEC.md §4.1: names collide freely across projects, because each is a separate store.
        // Nothing may key on a name alone; the key is always (project, agent).
        using var directory = new BrokerDirectory(
            [Project("alpha", "http://127.0.0.1:1"), Project("beta", "http://127.0.0.1:2")],
            Fake);

        var alpha = directory.Find("alpha");
        var beta = directory.Find("beta");

        Assert.NotNull(alpha);
        Assert.NotNull(beta);
        Assert.NotEqual(alpha!.Endpoint, beta!.Endpoint);
    }

    [Fact]
    public void An_unknown_project_name_finds_nothing_rather_than_guessing()
    {
        using var directory = new BrokerDirectory([Project("alpha", "http://127.0.0.1:1")], Fake);

        Assert.Null(directory.Find("gamma"));
        Assert.Null(directory.Find(null));
    }

    [Fact]
    public void A_machine_with_no_manifest_reports_no_projects_and_no_problem()
    {
        // An ordinary machine, not a broken one. The distinction matters because the page must
        // not render "no projects" and "manifest unreadable" the same way.
        using var directory = new BrokerDirectory([], Fake);

        Assert.Empty(directory.Projects);
        Assert.Null(directory.ManifestProblem);
    }

    [Fact]
    public void An_unreadable_manifest_is_reported_rather_than_shown_as_emptiness()
    {
        using var directory = new BrokerDirectory([], Fake, "projects.json is not a JSON object.");

        Assert.Empty(directory.Projects);
        Assert.NotNull(directory.ManifestProblem);
    }

    [Fact]
    public void One_channel_is_held_per_endpoint()
    {
        var opened = 0;

        using var directory = new BrokerDirectory(
            [Project("alpha", "http://127.0.0.1:1")],
            endpoint =>
            {
                opened++;
                return GrpcChannel.ForAddress(endpoint);
            });

        var project = directory.Projects[0];
        _ = directory.ClientFor(project);
        _ = directory.ClientFor(project);

        Assert.Equal(1, opened);
    }
}
