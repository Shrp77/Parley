using Grpc.Net.Client;
using Microsoft.Data.Sqlite;
using Parley.Cli.Tests;
using Parley.Client;
using Parley.Client.Seating;
using Parley.Client.Views;
using Parley.Core;
using Parley.Store;
using Terminal.Gui.Views;
using Xunit;

namespace Parley.Terminal.Tests;

/// <summary>
/// A driven surface, seated, looking at a conversation somebody has already said something in.
/// </summary>
/// <remarks>
/// <para>
/// <b>One fixture, because there were two and about to be four.</b> Every driven test of the room needs the
/// same seven steps — a store, a registry, a loopback broker, a shell, a seat taken through the real dialog,
/// a peer's Request, and a walk into the conversation — and a copy per file is how two of them come to seat
/// somebody differently and disagree about what the room should show.
/// </para>
/// <para>
/// <b>Seeded from a peer, because membership is derived</b> (SPEC.md §5.0): a conversation with no traffic has
/// no participants at all, so an unseeded one would test a room with nobody in it. A person opens a
/// conversation that exists; this is that.
/// </para>
/// </remarks>
internal sealed class Seated : IAsyncDisposable
{
    /// <summary>The conversation the fixture opens.</summary>
    internal const string Conversation = "room";

    /// <summary>Who the person is: the role of the seat the broker provides.</summary>
    /// <remarks>
    /// It was <c>arvind</c>, typed into the Join dialog. There is no dialog now and no name to type: the broker writes
    /// <c>human-user@&lt;project&gt;</c> and the shell attaches as it when the project opens.
    /// </remarks>
    internal const string Me = PersonSeat.Role;

    /// <summary>A peer that is in the conversation and waiting on this person.</summary>
    internal static AgentName Orders { get; } = AgentName.Create("orders@test");

    /// <summary>A peer that is in the project and not in the conversation.</summary>
    internal static AgentName Billing { get; } = AgentName.Create("billing@test");

    /// <summary>What the menu of an agent’s row is called: its role, since its machine is the one the tests run as.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The title.</returns>
    internal static string MenuOf(AgentName agent) => agent.Role;

    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly LoopbackOperator _broker;
    private readonly BrokerDirectory _directory;
    private readonly SeatBook _seats;

    /// <summary>A second project's store and broker, when the fixture was asked for one.</summary>
    private (SqliteConnection Connection, LoopbackOperator Broker)? _beta;

    private Seated(
        SqliteConnection connection,
        LoopbackOperator broker,
        BrokerDirectory directory,
        SeatBook seats,
        Driving.Session driving,
        Shell shell)
    {
        _connection = connection;
        _broker = broker;
        _directory = directory;
        _seats = seats;

        Session = driving;
        Shell = shell;
    }

    /// <summary>The surface, seated and looking at the conversation.</summary>
    internal Shell Shell { get; }

    /// <summary>The driven session, for laying out and reading the screen.</summary>
    /// <remarks>
    /// Named for what it is rather than for the class that opens it: a property called <c>Driving</c> shadows
    /// the static <c>Driving</c> inside this type, so its own helpers could no longer reach <c>Driving.Open</c>.
    /// </remarks>
    internal Driving.Session Session { get; }

    /// <summary>The operator endpoint, for asking what the broker actually recorded.</summary>
    internal string Address => _broker.Address;

    /// <summary>The operator client, for asking what the broker actually recorded.</summary>
    internal BrokerClient Operators => new(_broker.Operators);

    /// <summary>A second project, <c>beta</c>, with its own broker, when asked for (for what must not cross projects).</summary>
    internal static ProjectName Beta { get; } = ProjectName.Create("beta");

    /// <summary>The second project's operator client.</summary>
    internal BrokerClient BetaOperators => new(_beta!.Value.Broker.Operators);

    /// <summary>Opens one.</summary>
    /// <param name="cancellationToken">Stops the reads.</param>
    /// <param name="width">How wide the terminal is.</param>
    /// <param name="height">How tall the terminal is.</param>
    /// <param name="addressing">Where who-each-line-goes-to is kept, or null for this run only.</param>
    /// <param name="mailEvery">How often the waiting count is asked for, or null (the default) not to poll at all.</param>
    /// <param name="followEvery">How often the open conversation is read again, or null (the default) not to follow.</param>
    /// <param name="withBeta">Whether to add a second project, beta, on its own broker, for what must not cross projects.</param>
    /// <param name="root">A deployment folder to follow, so what the terminal reads there (settings.json) is real; none by default.</param>
    /// <param name="through">What every call to the broker goes through, so a test can hold an answer back; nothing by default.</param>
    /// <returns>The fixture.</returns>
    internal static async Task<Seated> OpenAsync(
        CancellationToken cancellationToken,
        int width = 140,
        int height = 40,
        AddressBook? addressing = null,
        TimeSpan? mailEvery = null,
        TimeSpan? followEvery = null,
        bool withBeta = false,
        string? root = null,
        HttpMessageHandler? through = null)
    {
        var connection = ParleyDatabase.OpenInMemory();
        var agents = new AgentRepository(connection);

        foreach (var agent in new[] { Orders, Billing })
        {
            await agents.UpsertAsync(
                new AgentRecord(agent, "mcp", AgentTier.Pull, null, null, null, false, AgentStatus.Active),
                cancellationToken).ConfigureAwait(false);
        }

        var broker = LoopbackOperator.Start(connection);
        (SqliteConnection Connection, LoopbackOperator Broker)? beta = null;

        if (withBeta)
        {
            var betaConnection = ParleyDatabase.OpenInMemory();

            foreach (var agent in new[] { Orders, Billing })
            {
                await new AgentRepository(betaConnection).UpsertAsync(
                    new AgentRecord(agent, "mcp", AgentTier.Pull, null, null, null, false, AgentStatus.Active),
                    cancellationToken).ConfigureAwait(false);
            }

            beta = (betaConnection, LoopbackOperator.Start(betaConnection));
        }

        ProjectSettings[] projects =
        [
            new ProjectSettings(Walking.Alpha, "unused.db", broker.Address, null),
            .. beta is { } b ? [new ProjectSettings(Beta, "unused-beta.db", b.Broker.Address, null)] : Array.Empty<ProjectSettings>(),
        ];

        // With a root the terminal follows a deployment folder, so what it reads there (settings.json) is real.
        if (root is not null)
        {
            Parley.Configuration.ProjectManifest.Write(root, projects);
        }

        var directory = root is null
            ? new BrokerDirectory(projects, address => through is null
                ? GrpcChannel.ForAddress(address)
                : GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpHandler = through }))
            : BrokerDirectory.FollowingRoot(root, address => GrpcChannel.ForAddress(address));

        var seats = new SeatBook(directory.AgentsFor);
        var driving = Driving.Open(width, height);

        // The mail poll and the follow are off: both queue reads on their own schedule, which would make
        // `Settled` mean "nothing is in flight just now" rather than "the screen is true".
        var shell = new Shell(directory)
        {
            Seats = seats, MailEvery = mailEvery, FollowEvery = null, Addressing = addressing ?? new AddressBook(null),
        };

        driving.Show(shell);

        // After `Show`, which turns following off on every driven surface; a test that asks for it gets it back.
        shell.FollowEvery = followEvery;

        await shell.RefreshAsync(cancellationToken).ConfigureAwait(false);
        await shell.Settled.ConfigureAwait(false);

        await Walking.GoAsync(shell, Viewing.Project).ConfigureAwait(false);
        await shell.Settled.ConfigureAwait(false);

        // **Seated by opening the project, with no key pressed**: the broker provides the person seat and
        // the shell takes it. This fixture typed a name into a Join dialog until then; that the seat is here without one
        // is itself the property FR-014 asks for.
        Assert.NotNull(shell.Held);
        Assert.True(PersonSeat.Is(shell.Held!.Seat.Name), $"seated as '{shell.Held.Seat.Name}'");

        var sent = await SpeakAsync(broker, Orders, T0, speaking => speaking.RequestAsync(
            Orders,
            shell.Held!.Seat.Name,
            "model-a",
            """{"ask":"is the build green?"}""",
            T0.AddMinutes(1),
            Conversation,
            cancellationToken), cancellationToken).ConfigureAwait(false);

        Assert.True(sent.Exchange is not null, $"the fixture's request was refused: {sent.Admission.Rejection}");

        await Walking.GoAsync(shell, Viewing.Conversation, Conversation).ConfigureAwait(false);
        await shell.Settled.ConfigureAwait(false);

        return new Seated(connection, broker, directory, seats, driving, shell) { _beta = beta };
    }

    /// <summary>The person's seat, as the broker named it.</summary>
    internal AgentName Person => _seats.Known(Walking.Alpha.Value)!.Name;

    /// <summary>Does one thing as a participant, straight on the store, in the broker's own turn.</summary>
    /// <remarks>
    /// Never on the connection directly: the surface under test is reading through the same broker meanwhile, and a SQLite
    /// connection does not survive two threads. That failed two smoke runs at random, in <c>SqliteConnection.RemoveCommand</c>.
    /// </remarks>
    private static Task<T> SpeakAsync<T>(
        LoopbackOperator broker, AgentName who, DateTimeOffset at, Func<Broker.Broker, Task<T>> say, CancellationToken cancellationToken) =>
        broker.Runtime.UseConnectionAsync(
            async (connection, _, token) =>
            {
                var speaking = new Broker.Broker(connection, Parley.Broker.BrokerOptions.Default);

                await speaking.StartAsync(who, at, token).ConfigureAwait(false);

                return await say(speaking).ConfigureAwait(false);
            },
            cancellationToken);

    /// <summary>Sends a request straight to the broker, as somebody other than this surface.</summary>
    /// <param name="from">Who asks: an agent, or the person on another surface.</param>
    /// <param name="to">Who is asked.</param>
    /// <param name="ask">What is asked.</param>
    /// <param name="conversation">Where.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <returns>The exchange the request opened.</returns>
    internal async Task<long> AsksAsync(
        AgentName from, AgentName to, string ask, string conversation, CancellationToken cancellationToken)
    {
        var sent = await SpeakAsync(_broker, from, DateTimeOffset.UtcNow, speaking => speaking.RequestAsync(
            from,
            to,
            "model-a",
            System.Text.Json.JsonSerializer.Serialize(new { ask }),
            DateTimeOffset.UtcNow,
            conversation,
            cancellationToken), cancellationToken).ConfigureAwait(false);

        Assert.True(sent.Exchange is not null, $"the request was refused: {sent.Admission.Rejection}");

        return sent.Exchange!.Id;
    }

    /// <summary>Has an agent collect everything waiting for it, straight from the broker.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>When it is marked delivered.</returns>
    internal async Task CollectsAsync(AgentName agent, CancellationToken cancellationToken) =>
        _ = await SpeakAsync(
            _broker,
            agent,
            DateTimeOffset.UtcNow,
            speaking => speaking.DrainInboxAsync(agent, DateTimeOffset.UtcNow, cancellationToken: cancellationToken),
            cancellationToken).ConfigureAwait(false);

    /// <summary>Has an agent ask back on an exchange, straight to the broker.</summary>
    /// <param name="from">The agent.</param>
    /// <param name="exchange">The exchange.</param>
    /// <param name="text">What it says.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <returns>When it is stored.</returns>
    internal async Task ClarifiesAsync(AgentName from, long exchange, string text, CancellationToken cancellationToken)
    {
        var said = await SpeakAsync(_broker, from, DateTimeOffset.UtcNow, speaking => speaking.ClarifyAsync(
            exchange, from, "model-a", System.Text.Json.JsonSerializer.Serialize(new { text }), DateTimeOffset.UtcNow,
            cancellationToken), cancellationToken).ConfigureAwait(false);

        Assert.True(said.Stored, $"the clarification was refused: {said.Error}");
    }

    /// <summary>Has an agent take its own request to the person back, straight to the broker (SPEC.md §5.6).</summary>
    /// <param name="from">The agent.</param>
    /// <param name="exchange">The exchange.</param>
    /// <param name="reason">Why the person need not answer it any more.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <returns>When it is stored.</returns>
    internal async Task WithdrawsAsync(AgentName from, long exchange, string reason, CancellationToken cancellationToken)
    {
        var said = await SpeakAsync(_broker, from, DateTimeOffset.UtcNow, speaking => speaking.ClarifyAsync(
            exchange, from, "model-a", System.Text.Json.JsonSerializer.Serialize(new { text = reason }), DateTimeOffset.UtcNow,
            cancellationToken, withdraw: true), cancellationToken).ConfigureAwait(false);

        Assert.True(said.Withdrawn, $"the withdrawal was refused: {said.Error}");
    }

    /// <summary>Has an agent say a conversation is finished, straight to the broker, which begins a poll.</summary>
    /// <param name="from">The agent.</param>
    /// <param name="conversation">The conversation.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <returns>When it is stored.</returns>
    internal async Task ConcludesAsync(AgentName from, string conversation, CancellationToken cancellationToken) =>
        _ = await SpeakAsync(
            _broker,
            from,
            DateTimeOffset.UtcNow,
            speaking => speaking.ConcludeAsync(conversation, from, finished: true, DateTimeOffset.UtcNow, cancellationToken),
            cancellationToken).ConfigureAwait(false);

    /// <summary>Beta's person seat, as beta's broker holds it.</summary>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>The seat's name.</returns>
    internal async Task<AgentName> BetaPersonAsync(CancellationToken cancellationToken) =>
        (await _beta!.Value.Broker.Runtime.UseConnectionAsync(
            (connection, _, token) => new AgentRepository(connection).PersonAsync(cancellationToken: token), cancellationToken).ConfigureAwait(false))
        ?? throw new InvalidOperationException("beta's broker holds no person seat");

    /// <summary>Sends a request straight to beta's broker, as an agent there.</summary>
    /// <param name="from">Who asks.</param>
    /// <param name="to">Who is asked.</param>
    /// <param name="ask">What is asked.</param>
    /// <param name="conversation">Where.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <returns>The exchange the request opened in beta.</returns>
    /// <remarks>Exchange numbers are unique only within a project, which is what a test of crossing projects needs to use.</remarks>
    internal async Task<long> BetaAsksAsync(
        AgentName from, AgentName to, string ask, string conversation, CancellationToken cancellationToken)
    {
        var sent = await SpeakAsync(_beta!.Value.Broker, from, DateTimeOffset.UtcNow, speaking => speaking.RequestAsync(
            from, to, "model-a", System.Text.Json.JsonSerializer.Serialize(new { ask }), DateTimeOffset.UtcNow, conversation,
            cancellationToken), cancellationToken).ConfigureAwait(false);

        Assert.True(sent.Exchange is not null, $"the request was refused: {sent.Admission.Rejection}");

        return sent.Exchange!.Id;
    }

    /// <summary>Has an agent answer a request with a Result that hands the person things to do (SPEC.md §5.3).</summary>
    /// <param name="from">The agent answering.</param>
    /// <param name="exchange">The request it answers.</param>
    /// <param name="todos">What it hands the person.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <param name="inOrder">Whether each waits for the one before it.</param>
    /// <returns>The exchange of each to-do.</returns>
    internal async Task<IReadOnlyList<long>> ResultsWithTodosAsync(
        AgentName from, long exchange, IReadOnlyList<string> todos, CancellationToken cancellationToken, bool inOrder = false)
    {
        var said = await SpeakAsync(_broker, from, DateTimeOffset.UtcNow, speaking => speaking.ResultAsync(
            exchange,
            from,
            "model-a",
            """{"outcomes":[{"id":"request","outcome":"done","text":"Fixed; it is in a pull request."}]}""",
            DateTimeOffset.UtcNow,
            cancellationToken,
            todos: todos,
            todosInOrder: inOrder), cancellationToken).ConfigureAwait(false);

        Assert.True(said.Succeeded, $"the result was refused: {said.Error}");

        return [.. said.Todos.Select(t => t.ExchangeId)];
    }

    /// <summary>Lays the screen out, which is what makes a frame true.</summary>
    /// <remarks>
    /// The harness never pumps the loop, so a frame read without this is whatever was last drawn — which for
    /// a region sized from the space left over is nothing at all.
    /// </remarks>
    internal void Lay() => Session.App.LayoutAndDraw(true);

    /// <summary>Has the person ask an agent something in a conversation, and goes to that conversation.</summary>
    /// <param name="to">Who is asked, which makes them a participant.</param>
    /// <param name="conversation">Where; a new name starts one.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <param name="go">Whether to go to the conversation afterwards, or leave the screen to find out by itself.</param>
    /// <returns>When the request is stored and the screen agrees.</returns>
    /// <remarks>
    /// The person rather than the agent, because that is how an agent joins a conversation: a person may name any
    /// conversation (principle 2.10), and an agent naming one it is not in is refused as not assignable.
    /// </remarks>
    internal async Task AskAsync(AgentName to, string conversation, CancellationToken cancellationToken, bool go = true)
    {
        var sent = await SpeakAsync(_broker, to, T0, speaking => speaking.RequestAsync(
            Shell.Held!.Seat.Name,
            to,
            "human",
            $$"""{"ask":"which of you should I talk to in {{conversation}}?"}""",
            T0.AddMinutes(2),
            conversation,
            cancellationToken), cancellationToken).ConfigureAwait(false);

        Assert.True(sent.Exchange is not null, $"the request was refused: {sent.Admission.Rejection}");

        if (go)
        {
            await Walking.GoAsync(Shell, Viewing.Conversation, conversation).ConfigureAwait(false);
            await Shell.Settled.ConfigureAwait(false);
        }
    }

    /// <summary>Puts the cursor in a pane.</summary>
    /// <typeparam name="T">The region to focus.</typeparam>
    internal void Focus<T>()
        where T : FrameView
    {
        Shell.Focus(Shell.Panes.ToList().FindIndex(pane => pane is T));

        Assert.IsType<T>(Shell.Panes[Shell.FocusedRegion]);
    }

    /// <summary>Puts the cursor on the first row of a list whose text contains something.</summary>
    /// <param name="list">The list.</param>
    /// <param name="saying">What the row says.</param>
    internal void Row(GuardedList list, string saying) => Session.Row(list, saying);

    public async ValueTask DisposeAsync()
    {
        Shell.Dispose();
        Session.Dispose();
        _seats.Dispose();
        _directory.Dispose();

        await _broker.DisposeAsync().ConfigureAwait(false);

        _connection.Dispose();

        if (_beta is { } beta)
        {
            await beta.Broker.DisposeAsync().ConfigureAwait(false);
            beta.Connection.Dispose();
        }
    }
}
