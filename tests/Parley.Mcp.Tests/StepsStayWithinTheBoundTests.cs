using System.Text.Json.Nodes;
using Parley.Broker;
using Parley.Core;
using Xunit;

namespace Parley.Mcp.Tests;

/// <summary>
/// No reply an agent can get passes its bound because of held steps, in any script, and no step that ended is lost on the way
/// (SPEC.md §5.3, §10.1): one test for each kind of reply that carries a step.
/// </summary>
/// <remarks>Each writes what it measured. JSON writes a letter outside ASCII in six characters, so each runs in both.</remarks>
[Integration]
public sealed class StepsStayWithinTheBoundTests
{
    private const string Conversation = "spring-prices";
    private const char Latin = 'x';
    private const char Chinese = '\u4e2d';

    private static readonly DateTimeOffset T0 = new(2026, 12, 26, 9, 0, 0, TimeSpan.Zero);
    private static readonly AgentName Person = AgentName.Create("human-user@test");
    private static readonly AgentName Billing = AgentName.Create("billing@test");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Step(int todo, int at, char letter) => $"{todo:00}-{at:00} ".PadRight(ResultTodos.LongestLine, letter);

    private static async Task<long> PersonAsksAsync(ServerFixture fixture, string ask)
    {
        var broker = new Broker.Broker(fixture.Connection, BrokerOptions.Default);
        broker.ServeFrom(T0);

        var sent = await broker.RequestAsync(
            Person, Billing, "human:human-user", new JsonObject { ["ask"] = ask }.ToJsonString(), T0.AddMinutes(1), Conversation, Ct);

        Assert.True(sent.Exchange is not null, $"refused: {sent.Admission.Rejection}");

        return sent.Exchange!.Id;
    }

    /// <summary>Hands over to-dos with steps behind each, nine at a time as one Result can.</summary>
    private static async Task<IReadOnlyList<long>> HandOverAsync(
        ServerFixture fixture, ParleyTools billing, int todos, int steps, char letter)
    {
        var opened = new List<long>();

        for (var todo = 0; todo < todos; todo++)
        {
            for (var from = 0; from < steps; from += 9)
            {
                var said = await billing.ResultAsync(
                    await PersonAsksAsync(fixture, $"take {todo} from {from}"), "done", "Ready.",
                    todos: [$"First {todo} ".PadRight(ResultTodos.LongestLine, letter), .. Enumerable.Range(from, Math.Min(9, steps - from)).Select(at => Step(todo, at, letter))],
                    todos_in_order: true, cancellationToken: Ct);

                if (from == 0) { opened.Add((long)said["todos_for_the_person"]![0]!["exchange_id"]!); }
            }
        }

        return opened;
    }

    private static async Task CloseAsync(ServerFixture fixture, IEnumerable<long> todos, string? reason = null)
    {
        foreach (var todo in todos)
        {
            _ = await new OperatorConsole(fixture.Connection).CloseRequestAsync(todo, reason, T0.AddMinutes(5), cancellationToken: Ct);
        }
    }

    private static IReadOnlyList<string> Lines(JsonNode? list) => [.. (list?.AsArray() ?? []).Select(line => (string)line!)];

    private static IEnumerable<JsonNode> Questions(JsonNode entry) =>
        (entry["your_requests_waiting_on_the_person"] ?? entry["your_open_questions_to_them"])?.AsArray().Select(one => one!) ?? [];

    private static IReadOnlyList<string> Held(JsonNode entry) => [.. Questions(entry).SelectMany(one => Lines(one["steps_held_under_it"]))];

    private static int HeldAndLeftOut(JsonNode entry) =>
        Held(entry).Count + Questions(entry).Sum(one => (int?)one["more_steps_held"] ?? 0);

    /// <summary>What the bound of a collection counts: each message's envelope, the steps and the questions beside it.</summary>
    private static int Carried(JsonArray messages) => messages.Sum(message =>
        ((string)message!["message"]!).Length
        + Lines(message["not_handed_over"]).Concat(Held(message)).Concat(Questions(message).Select(one => (string)one["you_asked"]!))
            .Sum(StepLines.SizeOf));

    private static void Measured(string what, char letter, JsonNode reply) => TestContext.Current.TestOutputHelper?.WriteLine(
        $"MEASURED {what} {(letter == Latin ? "ascii" : "chinese")} {reply.ToJsonString().Length}");

    [Theory]
    [InlineData(Latin)]
    [InlineData(Chinese)]
    public async Task A_result_that_settles_and_hands_over_at_once(char letter)
    {
        await using var fixture = new ServerFixture(T0);
        var (_, billing) = await fixture.LaunchAsync(Billing.Value, Ct);
        var open = await HandOverAsync(fixture, billing, 40, 20, letter);

        // The most one Result carries at once: what it settles ends 400 steps, it holds nine more, and twenty others stay open.
        var said = await billing.ResultAsync(
            await PersonAsksAsync(fixture, "all merged"), "done", "Good.", settles: [.. open.Take(20)],
            todos: ["One more", .. Enumerable.Range(0, 9).Select(at => Step(99, at, letter))], todos_in_order: true, cancellationToken: Ct);
        Measured("parley_result", letter, said);

        var handed = said["todos_for_the_person"]!.AsArray().Select(one => (string)one!["todo"]!).ToList();
        var ended = Lines(said["not_handed_over"]);

        Assert.Equal(10, handed.Count);
        Assert.Equal(400, ended.Count + (int)said["more_not_handed_over"]!);
        Assert.Equal(20 * 20, HeldAndLeftOut(said));
        Assert.InRange(handed.Concat(ended).Concat(Held(said)).Sum(StepLines.SizeOf), 1, StepLines.Characters);
        Assert.InRange(said.ToJsonString().Length, 1, HistoryLimits.ReplyCharacters);
        Assert.Contains(ParleyTools.MoreCannotBeRead, (string?)said["not_handed_over_note"], StringComparison.Ordinal);
        Assert.Equal(ParleyTools.MoreStepsHeld, (string?)said["more_steps_held_note"]);
    }

    [Theory]
    [InlineData(Latin)]
    [InlineData(Chinese)]
    public async Task A_clarify_that_settles(char letter)
    {
        await using var fixture = new ServerFixture(T0);
        var (_, billing) = await fixture.LaunchAsync(Billing.Value, Ct);
        var open = await HandOverAsync(fixture, billing, 20, 20, letter);

        var said = await billing.ClarifyAsync(await PersonAsksAsync(fixture, "all merged"), "Which day?", settles: [.. open], cancellationToken: Ct);
        Measured("parley_clarify", letter, said);

        var ended = Lines(said["not_handed_over"]);
        Assert.Equal(400, ended.Count + (int)said["more_not_handed_over"]!);
        Assert.InRange(ended.Sum(StepLines.SizeOf), 1, StepLines.Characters);
        Assert.InRange(said.ToJsonString().Length, 1, HistoryLimits.ReplyCharacters);
    }

    [Theory]
    [InlineData(Latin)]
    [InlineData(Chinese)]
    public async Task A_request_to_the_person_lists_what_else_waits(char letter)
    {
        await using var fixture = new ServerFixture(T0);
        var (_, billing) = await fixture.LaunchAsync(Billing.Value, Ct);
        _ = await HandOverAsync(fixture, billing, 20, 9, letter);

        var said = await billing.RequestAsync(Person.Value, "May I start?", conversation_id: Conversation, cancellationToken: Ct);
        Measured("parley_request", letter, said);

        Assert.Equal(20, Questions(said).Count());
        Assert.Equal(180, HeldAndLeftOut(said));
        Assert.InRange(Held(said).Sum(StepLines.SizeOf), 1, StepLines.Characters);
        Assert.InRange(said.ToJsonString().Length, 1, HistoryLimits.ReplyCharacters);
    }

    [Theory]
    [InlineData(Latin)]
    [InlineData(Chinese)]
    public async Task Taking_one_back_names_every_step_it_held(char letter)
    {
        await using var fixture = new ServerFixture(T0);
        var (_, billing) = await fixture.LaunchAsync(Billing.Value, Ct);
        var open = await HandOverAsync(fixture, billing, 1, 20, letter);

        var said = await billing.ClarifyAsync(open[0], "Not needed.", withdraw: true, cancellationToken: Ct);
        Measured("parley_clarify withdraw", letter, said);

        Assert.Equal(Enumerable.Range(0, 20).Select(at => Step(0, at, letter)), Lines(said["not_handed_over"]));
        Assert.Null(said["more_not_handed_over"]);
        Assert.InRange(said.ToJsonString().Length, 1, StepLines.Characters);
    }

    [Theory]
    [InlineData(Latin)]
    [InlineData(Chinese)]
    public async Task Collections_bring_every_step_of_thirty_endings(char letter)
    {
        await using var fixture = new ServerFixture(T0);
        var (_, billing) = await fixture.LaunchAsync(Billing.Value, Ct);
        await CloseAsync(fixture, await HandOverAsync(fixture, billing, 30, 20, letter));

        var told = new List<string>();
        var collections = 0;

        while (await billing.InboxAsync(cancellationToken: Ct) is { } inbox && inbox["messages"]!.AsArray() is { Count: > 0 } messages)
        {
            if (++collections == 1) { Measured("parley_inbox endings", letter, inbox); }

            Assert.InRange(Carried(messages), 1, HistoryLimits.ReplyCharacters);
            Assert.All(messages, message => Assert.Null(message!["more_not_handed_over"]));
            told.AddRange(messages.SelectMany(message => Lines(message!["not_handed_over"])));
        }

        Assert.Equal(
            Enumerable.Range(0, 30).SelectMany(todo => Enumerable.Range(0, 20).Select(at => Step(todo, at, letter))), told);
    }

    [Theory]
    [InlineData(Latin)]
    [InlineData(Chinese)]
    public async Task A_collection_lists_the_steps_still_held_in_the_room_the_mail_left(char letter)
    {
        await using var fixture = new ServerFixture(T0);
        var (_, billing) = await fixture.LaunchAsync(Billing.Value, Ct);
        _ = await HandOverAsync(fixture, billing, 20, 9, letter);
        _ = await billing.InboxAsync(cancellationToken: Ct);
        _ = await PersonAsksAsync(fixture, "Which is first?");

        for (var i = 0; i < 4; i++)
        {
            _ = await PersonAsksAsync(fixture, $"{i} ".PadRight(10_000, 'y'));
        }

        var inbox = await billing.InboxAsync(cancellationToken: Ct);
        Measured("parley_inbox still open", letter, inbox);

        // The mail and the questions come first, five messages or, with questions in Chinese, four, and then as many of the steps as there is room for.
        var messages = inbox["messages"]!.AsArray();
        Assert.InRange(Carried(messages), 1, HistoryLimits.ReplyCharacters);

        var beside = Assert.Single(messages, message => Questions(message!).Any())!;
        Assert.Equal(20, Questions(beside).Count());
        Assert.Equal(180, HeldAndLeftOut(beside));
        Assert.Equal(letter == Latin ? 5 : 4, messages.Count);
    }

    [Theory]
    [InlineData(Latin)]
    [InlineData(Chinese)]
    public async Task An_ending_whose_steps_do_not_fit_beside_a_debt_comes_alone(char letter)
    {
        await using var fixture = new ServerFixture(T0);
        var (_, billing) = await fixture.LaunchAsync(Billing.Value, Ct);
        var open = await HandOverAsync(fixture, billing, 1, 20, letter);
        _ = await billing.InboxAsync(cancellationToken: Ct);

        var debt = await PersonAsksAsync(fixture, new string('y', 60_000));
        await CloseAsync(fixture, open);

        var first = await billing.InboxAsync(cancellationToken: Ct);
        Measured("parley_inbox ending beside a long debt", letter, first);
        var ending = Assert.Single(first["messages"]!.AsArray())!;

        Assert.Equal(open[0], (long)ending["exchange_id"]!);
        Assert.Equal(20, Lines(ending["not_handed_over"]).Count);
        Assert.Equal(1, (int)first["messages_waiting"]!);
        Assert.Equal(debt, (long)Assert.Single((await billing.InboxAsync(cancellationToken: Ct))["messages"]!.AsArray())!["exchange_id"]!);
    }

    /// <summary>The person's own long words end the to-do: they and its steps pass one collection together, and one page of a read.</summary>
    [Theory]
    [InlineData(Latin)]
    [InlineData(Chinese)]
    public async Task Steps_and_long_messages_each_have_a_page_of_a_read(char letter)
    {
        await using var fixture = new ServerFixture(T0);
        var (_, billing) = await fixture.LaunchAsync(Billing.Value, Ct);
        var open = await HandOverAsync(fixture, billing, 1, 20, letter);
        _ = await billing.InboxAsync(cancellationToken: Ct);

        var words = new string('y', 58_000);
        var broker = new Broker.Broker(fixture.Connection, BrokerOptions.Default);
        broker.ServeFrom(T0);
        Assert.True((await broker.ResultAsync(
            open[0], Person, "human:human-user",
            $$"""{"outcomes":[{"id":"{{PayloadShape.WholeRequest}}","outcome":"blocked","blocker":"conflict","text":"{{words}}"}]}""",
            T0.AddMinutes(5), Ct)).Succeeded);

        var inbox = await billing.InboxAsync(cancellationToken: Ct);
        Measured("parley_inbox long ending", letter, inbox);
        var mail = Assert.Single(inbox["messages"]!.AsArray())!;

        Assert.InRange(Carried(inbox["messages"]!.AsArray()), words.Length, HistoryLimits.ReplyCharacters);
        Assert.Equal(20, Lines(mail["not_handed_over"]).Count + (int)mail["more_not_handed_over"]!);
        Assert.Contains(ParleyTools.MoreCanBeRead, (string?)mail["not_handed_over_note"], StringComparison.Ordinal);

        // What did not fit is on the first page of the record, whole. The to-do and the long words come on the pages after.
        var pages = new List<JsonNode>();
        var after = 0L;

        do
        {
            var page = await billing.ReadExchangeAsync(open[0], after, cancellationToken: Ct);
            pages.Add(page);
            after = (long?)page["next_after"] ?? 0;
        }
        while (after > 0 && pages.Count < 5);

        Measured("parley_read_exchange", letter, pages.MaxBy(page => page.ToJsonString().Length)!);
        Assert.All(pages, page => Assert.InRange(
            ((string?)page["held_steps"] ?? string.Empty).Length + page["messages"]!.AsArray().Sum(message => ((string)message!["envelope"]!).Length),
            1, HistoryLimits.ReplyCharacters));
        Assert.Contains("00-19 ", (string?)pages[0]["held_steps"], StringComparison.Ordinal);
        Assert.All(pages.Skip(1), page => Assert.Null(page["held_steps"]));
        Assert.Equal(2, pages.SelectMany(page => page["messages"]!.AsArray()).Count());
    }

    /// <summary>A first message too long to share a page with the steps, which then have the first page to themselves.</summary>
    [Theory]
    [InlineData(Latin)]
    [InlineData(Chinese)]
    public async Task Steps_have_the_first_page_to_themselves_where_the_first_message_is_long(char letter)
    {
        await using var fixture = new ServerFixture(T0);
        var (_, billing) = await fixture.LaunchAsync(Billing.Value, Ct);
        var open = await HandOverAsync(fixture, billing, 10, 20, letter);
        var asked = await PersonAsksAsync(fixture, new string('y', 60_000));
        _ = await billing.ResultAsync(asked, "done", "Good.", settles: [.. open], cancellationToken: Ct);

        var first = await billing.ReadExchangeAsync(asked, cancellationToken: Ct);
        Measured("parley_read_exchange long request", letter, first);

        Assert.InRange(((string)first["held_steps"]!).Length, 1, StepLines.Characters + 2_000);
        Assert.Empty(first["messages"]!.AsArray());
        Assert.Equal(2, (int)first["messages_remaining"]!);

        var rest = await billing.ReadExchangeAsync(asked, (long)first["next_after"]!, cancellationToken: Ct);
        Assert.Equal(2, rest["messages"]!.AsArray().Count);
        Assert.Null(rest["held_steps"]);
        Assert.Null(rest["next_after"]);
    }
}
