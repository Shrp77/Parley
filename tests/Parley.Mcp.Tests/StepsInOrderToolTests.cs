using System.ComponentModel;
using System.Reflection;
using System.Text.Json.Nodes;
using Dapper;
using Parley.Broker;
using Parley.Core;
using Xunit;

namespace Parley.Mcp.Tests;

/// <summary>
/// What an agent sends and reads when the things it hands the person come in order (SPEC.md §5.3): <c>todos_in_order</c>,
/// which steps are held, which opened next and which were not handed over.
/// </summary>
/// <remarks>As <see cref="TodosToolTests"/>: the agent's own tool and the real server, the person played behind the wire.</remarks>
[Integration]
public sealed class StepsInOrderToolTests
{
    private const string Conversation = "spring-prices";
    private const string Second = "Merge https://example.com/acme/billing/pull/155";
    private const string Third = "Turn on the spring prices";

    private static readonly DateTimeOffset T0 = new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);
    private static readonly AgentName Person = AgentName.Create("human-user@test");
    private static readonly AgentName Billing = AgentName.Create("billing@test");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Broker.Broker Behind(ServerFixture fixture)
    {
        var broker = new Broker.Broker(fixture.Connection, BrokerOptions.Default);

        broker.ServeFrom(T0);

        return broker;
    }

    private static async Task<long> PersonAsksAsync(ServerFixture fixture, string ask)
    {
        var sent = await Behind(fixture).RequestAsync(
            Person, Billing, "human:human-user", new JsonObject { ["ask"] = ask }.ToJsonString(), T0.AddMinutes(1), Conversation, Ct);

        Assert.True(sent.Exchange is not null, $"refused: {sent.Admission.Rejection}");

        return sent.Exchange!.Id;
    }

    private static async Task<(ParleyTools Billing, long First, JsonNode Said)> HandOverAsync(ServerFixture fixture)
    {
        var (_, billing) = await fixture.LaunchAsync(Billing.Value, Ct);
        var asked = await PersonAsksAsync(fixture, "Turn on the spring prices.");
        _ = await billing.InboxAsync(cancellationToken: Ct);

        var said = await billing.ResultAsync(
            asked, "done", "Ready.", todos: ["Merge pull request 152", Second, Third], todos_in_order: true, cancellationToken: Ct);

        Assert.True((bool)said["ok"]!, said.ToJsonString());

        return (billing, (long)said["todos_for_the_person"]![0]!["exchange_id"]!, said);
    }

    [Fact]
    public async Task The_reply_names_the_first_exchange_and_what_is_held_under_it()
    {
        await using var fixture = new ServerFixture(T0);
        var (billing, first, said) = await HandOverAsync(fixture);

        var held = said["todos_for_the_person"]!.AsArray().Skip(1).ToList();

        Assert.Equal([Second, Third], held.Select(t => (string?)t!["todo"]));
        Assert.All(held, t =>
        {
            Assert.Equal(first, (long)t!["held_under"]!);
            Assert.Null(t["exchange_id"]);
        });
        Assert.Contains("not asked yet", (string?)said["held_note"], StringComparison.Ordinal);

        // Any reader of the exchange gets them as somebody's words, in an envelope.
        var read = await billing.ReadExchangeAsync(first, cancellationToken: Ct);
        Assert.StartsWith("[parley:", (string?)read["held_steps"], StringComparison.Ordinal);
        Assert.Contains(Second, (string?)read["held_steps"], StringComparison.Ordinal);

        // And the agent's own list names them, so it does not hand one over twice.
        _ = await PersonAsksAsync(fixture, "Which one is first?");
        var message = Assert.Single((await billing.InboxAsync(cancellationToken: Ct))["messages"]!.AsArray())!;
        var own = Assert.Single(message["your_open_questions_to_them"]!.AsArray())!;
        Assert.Equal([Second, Third], own["steps_held_under_it"]!.AsArray().Select(s => (string?)s));
    }

    [Fact]
    public async Task The_mail_that_says_a_step_is_done_names_the_one_opened_next()
    {
        await using var fixture = new ServerFixture(T0);
        var (billing, first, _) = await HandOverAsync(fixture);

        var done = await Behind(fixture).ResultAsync(
            first, Person, "human:human-user", $$"""{"outcomes":[{"id":"{{PayloadShape.WholeRequest}}","outcome":"done","text":"Done."}]}""",
            T0.AddMinutes(5), Ct);
        Assert.True(done.Succeeded, $"refused: {done.Error}");

        var mail = Assert.Single((await billing.InboxAsync(cancellationToken: Ct))["messages"]!.AsArray())!;

        Assert.Equal(Second, (string?)mail["next_opened"]!["todo"]);
        Assert.NotEqual(first, (long)mail["next_opened"]!["exchange_id"]!);
        Assert.Null(mail["not_handed_over"]);
    }

    [Fact]
    public async Task The_mail_that_says_it_ended_any_other_way_lists_what_was_not_handed_over()
    {
        await using var fixture = new ServerFixture(T0);
        var (billing, first, _) = await HandOverAsync(fixture);

        _ = await new OperatorConsole(fixture.Connection).CloseRequestAsync(first, null, T0.AddMinutes(5), cancellationToken: Ct);

        var mail = Assert.Single((await billing.InboxAsync(cancellationToken: Ct))["messages"]!.AsArray())!;

        Assert.Equal([Second, Third], mail["not_handed_over"]!.AsArray().Select(s => (string?)s));
        Assert.Contains("still make sense", (string?)mail["not_handed_over_note"], StringComparison.Ordinal);
        Assert.Null(mail["next_opened"]);
    }

    [Fact]
    public async Task An_agent_that_takes_the_first_back_reads_it_in_the_reply()
    {
        await using var fixture = new ServerFixture(T0);
        var (billing, first, _) = await HandOverAsync(fixture);

        var said = await billing.ClarifyAsync(first, "The prices stay as they are.", withdraw: true, cancellationToken: Ct);

        Assert.Equal("closed", (string?)said["exchange"]);
        Assert.Equal([Second, Third], said["not_handed_over"]!.AsArray().Select(s => (string?)s));

        // Had that reply been lost, sending it again is refused, and the refusal says where the steps still are.
        var again = await billing.ClarifyAsync(first, "The prices stay as they are.", withdraw: true, cancellationToken: Ct);
        Assert.Contains("parley_read_exchange", (string?)again["why"], StringComparison.Ordinal);

        var record = (string?)(await billing.ReadExchangeAsync(first, cancellationToken: Ct))["held_steps"];
        Assert.Contains("not_handed_over", record, StringComparison.Ordinal);
        Assert.Contains(Third, record, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reply_that_names_more_steps_than_it_carries_says_how_many()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, billing) = await fixture.LaunchAsync(Billing.Value, Ct);
        var todos = new List<long>();

        // Fifteen to-dos of nine steps, each 300 characters.
        for (var todo = 0; todo < 15; todo++)
        {
            var asked = await PersonAsksAsync(fixture, $"take {todo}");
            var handed = await billing.ResultAsync(
                asked, "done", "Ready.",
                todos: [$"first {todo}", .. Enumerable.Range(1, 9).Select(at => $"{todo}-{at} ".PadRight(300, 'x'))],
                todos_in_order: true, cancellationToken: Ct);
            todos.Add((long)handed["todos_for_the_person"]![0]!["exchange_id"]!);
        }

        var said = await billing.ResultAsync(
            await PersonAsksAsync(fixture, "all done"), "done", "Good.", settles: [.. todos], cancellationToken: Ct);

        var listed = said["not_handed_over"]!.AsArray().Count;
        Assert.InRange(listed, 100, 134);
        Assert.Equal(135, listed + (int)said["more_not_handed_over"]!);
    }

    [Fact]
    public async Task Not_your_turn_says_where_a_lost_reply_is_kept()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, billing) = await fixture.LaunchAsync(Billing.Value, Ct);
        var asked = await PersonAsksAsync(fixture, "Turn on the spring prices.");
        _ = await billing.ClarifyAsync(asked, "All of them?", cancellationToken: Ct);

        var again = await billing.ClarifyAsync(asked, "All of them?", cancellationToken: Ct);

        Assert.Equal("notyourturn", (string?)again["refused"]);
        Assert.Contains("parley_read_exchange", (string?)again["why"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_order_of_one_is_refused_and_nothing_is_sent()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, billing) = await fixture.LaunchAsync(Billing.Value, Ct);
        var asked = await PersonAsksAsync(fixture, "Turn on the spring prices.");

        var said = await billing.ResultAsync(
            asked, "done", "Ready.", todos: ["Merge 152", "Merge 152"], todos_in_order: true, cancellationToken: Ct);

        Assert.Equal("malformed", (string?)said["refused"]);
        Assert.Equal(ResultTodos.OrderNeedsTwo, (string?)said["why"]);
    }

    /// <summary>
    /// What each text says to do with the steps past a limit works, and never has two of them open (SPEC.md §5.3). The Result
    /// closed its exchange, so the agent owes none when the last is done, and only a Request is left to it.
    /// </summary>
    [Fact]
    public async Task Eleven_steps_are_handed_over_as_the_refusal_says_and_never_two_at_once()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, billing) = await fixture.LaunchAsync(Billing.Value, Ct);
        var asked = await PersonAsksAsync(fixture, "Turn on the spring prices.");
        string[] steps = [.. Enumerable.Range(1, 13).Select(n => $"Step {n}")];

        var refused = await billing.ResultAsync(asked, "done", "Ready.", todos: steps, todos_in_order: true, cancellationToken: Ct);
        Assert.Contains("only when the last of those is done: " + ResultTodos.RestInOrder, (string?)refused["why"], StringComparison.Ordinal);
        Assert.DoesNotContain("Send the rest as a parley_request", (string?)refused["why"], StringComparison.Ordinal);

        var said = await billing.ResultAsync(
            asked, "done", "Ready. Three more come after these.", todos: steps[..10], todos_in_order: true, cancellationToken: Ct);
        Assert.True((bool)said["ok"]!, said.ToJsonString());

        foreach (var step in steps[..10])
        {
            await DoneAsync(fixture, step);
        }

        Assert.Empty(OpenSteps(fixture));

        // Owing none: that exchange cannot be answered again, so the next goes as a Request.
        Assert.False((bool)(await billing.ResultAsync(asked, "done", "More.", todos: steps[10..], todos_in_order: true, cancellationToken: Ct))["ok"]!);
        _ = await billing.InboxAsync(cancellationToken: Ct);
        await AsksAsync(billing, steps[10]);
        await DoneAsync(fixture, steps[10]);

        // Owing one: the rest go in its todos.
        var more = await billing.ResultAsync(
            await PersonAsksAsync(fixture, "What is next?"), "answered", "These.", todos: steps[11..], todos_in_order: true, cancellationToken: Ct);
        Assert.True((bool)more["ok"]!, more.ToJsonString());
        await DoneAsync(fixture, steps[11]);
        await DoneAsync(fixture, steps[12]);
    }

    [Fact]
    public async Task A_step_past_what_one_exchange_holds_is_told_to_wait_for_all_of_them()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, billing) = await fixture.LaunchAsync(Billing.Value, Ct);
        JsonNode said = new JsonObject();

        // Nine behind the first, nine more, then nine of which two fit.
        for (var turn = 0; turn < 3; turn++)
        {
            said = await billing.ResultAsync(
                await PersonAsksAsync(fixture, $"take {turn}"), "done", "Ready.",
                todos: ["Step 0", .. Enumerable.Range((turn * 9) + 1, 9).Select(n => $"Step {n}")], todos_in_order: true, cancellationToken: Ct);
        }

        Assert.Equal(7, said["todos_for_the_person"]!.AsArray().Count(t => (string?)t!["not_opened"] == ResultTodos.TooManyHeld));
        Assert.Contains("it comes after all of them", (string?)said["held_note"], StringComparison.Ordinal);
        Assert.Contains(
            "Keep the order: hand it over only when no step before it is open, " + ResultTodos.RestInOrder, (string?)said["todos_note"], StringComparison.Ordinal);
        Assert.DoesNotContain("as a parley_request when you can", (string?)said["todos_note"], StringComparison.Ordinal);

        for (var step = 0; step <= ResultTodos.MostHeld; step++)
        {
            await DoneAsync(fixture, $"Step {step}");
        }

        Assert.Empty(OpenSteps(fixture));
        await AsksAsync(billing, "Step 21");
        await DoneAsync(fixture, "Step 21");
    }

    [Fact]
    public async Task Steps_not_handed_over_go_again_in_order_and_one_asked_for_elsewhere_is_not_said_to_be_unasked()
    {
        await using var fixture = new ServerFixture(T0);
        var (billing, first, _) = await HandOverAsync(fixture);
        await AsksAsync(billing, Third);

        _ = await new OperatorConsole(fixture.Connection).CloseRequestAsync(first, null, T0.AddMinutes(5), cancellationToken: Ct);

        var mail = Assert.Single((await billing.InboxAsync(cancellationToken: Ct))["messages"]!.AsArray())!;
        var note = (string)mail["not_handed_over_note"]!;

        Assert.Contains(Third, mail["not_handed_over"]!.AsArray().Select(s => (string?)s));
        Assert.DoesNotContain("the person was not asked", note, StringComparison.Ordinal);
        Assert.Contains("leave out any that another request of yours already asks for", note, StringComparison.Ordinal);
        Assert.EndsWith("Hand over the rest in order, after next_opened and all held under it if it is named: " + ResultTodos.RestInOrder, note, StringComparison.Ordinal);

        var record = (string?)(await billing.ReadExchangeAsync(first, cancellationToken: Ct))["held_steps"];
        Assert.Contains("was put to the person from here; another exchange may ask for one.", record, StringComparison.Ordinal);

        await DoneAsync(fixture, Third);
        await AsksAsync(billing, Second);
        await DoneAsync(fixture, Second);
    }

    [Fact]
    public async Task A_first_step_that_could_not_be_opened_keeps_the_order_in_what_is_said_of_the_rest()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, billing) = await fixture.LaunchAsync(Billing.Value, Ct);
        var asked = await PersonAsksAsync(fixture, "Turn on the spring prices.");
        fixture.Connection.Execute("UPDATE agents SET status = 'retired' WHERE name = @N;", new { N = Billing.Value });

        var said = await billing.ResultAsync(asked, "done", "Ready.", todos: [Second, Third], todos_in_order: true, cancellationToken: Ct);

        Assert.Contains("Keep the order", (string?)said["todos_note"], StringComparison.Ordinal);
        Assert.DoesNotContain("as a parley_request when you can", (string?)said["todos_note"], StringComparison.Ordinal);
    }

    /// <summary>A closing note counts the step as done, so a reply that says it will not be has another way, which works (SPEC.md §5.6).</summary>
    [Fact]
    public async Task A_step_the_person_says_no_to_is_taken_back_without_opening_the_next()
    {
        await using var fixture = new ServerFixture(T0);
        var (billing, first, _) = await HandOverAsync(fixture);
        var no = await Behind(fixture).ClarifyAsync(
            first, Person, "human:human-user", """{"text":"No, leave 152 out."}""", T0.AddMinutes(5), cancellationToken: Ct);
        Assert.True(no.Succeeded, $"refused: {no.Error}");

        var told = typeof(ParleyTools).GetMethod(nameof(ParleyTools.ClarifyAsync))!.GetParameters()
            .Single(p => p.Name == "accept_reply").GetCustomAttribute<DescriptionAttribute>()!.Description;
        Assert.Contains("this says it was done and opens the next one", told, StringComparison.Ordinal);
        Assert.Contains("say so with parley_clarify, then take it back with another and withdraw", told, StringComparison.Ordinal);

        Assert.True((bool)(await billing.ClarifyAsync(first, "Then I take it back.", cancellationToken: Ct))["ok"]!);
        var said = await billing.ClarifyAsync(first, "152 is left out.", withdraw: true, cancellationToken: Ct);

        Assert.Equal([Second, Third], said["not_handed_over"]!.AsArray().Select(s => (string?)s));
        Assert.Empty(OpenSteps(fixture));
    }

    /// <summary>What waits on the person from the agent now.</summary>
    private static List<(long Id, string Ask)> OpenSteps(ServerFixture fixture) =>
    [
        .. fixture.Connection.Query<(long, string)>(
            """
            SELECT e.id, json_extract(m.payload_json, '$.ask') FROM exchanges e
            JOIN messages m ON m.exchange_id = e.id AND m.type = 'request'
            WHERE e.state <> 'CLOSED' AND e.requester = @Agent AND e.receiver = @Person ORDER BY e.id;
            """,
            new { Agent = Billing.Value, Person = Person.Value })
    ];

    /// <summary>The person marks this step done, which must be the only one open.</summary>
    private static async Task DoneAsync(ServerFixture fixture, string step)
    {
        var (id, ask) = Assert.Single(OpenSteps(fixture));
        Assert.Equal(step, ask);

        var done = await Behind(fixture).ResultAsync(
            id, Person, "human:human-user", $$"""{"outcomes":[{"id":"{{PayloadShape.WholeRequest}}","outcome":"done","text":"Done."}]}""",
            T0.AddMinutes(5), Ct);
        Assert.True(done.Succeeded, $"refused: {done.Error}");
    }

    private static async Task AsksAsync(ParleyTools billing, string step)
    {
        var said = await billing.RequestAsync(Person.Value, step, Conversation, cancellationToken: Ct);
        Assert.True((bool)said["ok"]!, said.ToJsonString());
    }

    [Fact]
    public void The_agent_is_told_when_to_use_the_order_and_when_a_step_is_not_a_todo_yet()
    {
        var method = typeof(ParleyTools).GetMethod(nameof(ParleyTools.ResultAsync))!;
        var said = method.GetParameters().Single(p => p.Name == "todos_in_order").GetCustomAttribute<DescriptionAttribute>()!.Description;

        Assert.Contains("wait for nothing but the person's step before", said, StringComparison.Ordinal);
        Assert.Contains("another agent, a build or a review, is not a todo yet", said, StringComparison.Ordinal);
        Assert.Contains("a pull request's address may stand in one", said, StringComparison.Ordinal);
        Assert.Contains("the rest only when the last of those is done", said, StringComparison.Ordinal);

        // Read alone, the todos argument must not send away a merge that only waits for the step before.
        Assert.Contains(
            "A merge that waits for anything but the todo before it",
            method.GetParameters().Single(p => p.Name == "todos").GetCustomAttribute<DescriptionAttribute>()!.Description,
            StringComparison.Ordinal);
        Assert.Contains("see todos_in_order", method.GetCustomAttribute<DescriptionAttribute>()!.Description, StringComparison.Ordinal);
    }
}
