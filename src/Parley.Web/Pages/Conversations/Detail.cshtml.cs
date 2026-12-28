using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Core;
using Parley.Client.Files;
using Parley.Client.Rendering;
using Parley.Client.Seating;
using Parley.Client;
using Parley.Client.Views;
using Parley.Web.Seating;

namespace Parley.Web.Pages.Conversations;

/// <summary>
/// One conversation, as a chat transcript that says who saw what.
/// </summary>
/// <remarks>
/// The view this feature exists for. It is a chat because that is the form a person reads
/// fastest, and it is annotated because a plain thread would say that every participant read
/// every message — which is the opposite of what SPEC.md §5.0 describes, and would have the
/// operator reasoning about a disagreement neither agent could have had.
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
/// <param name="seats">The seats this console is holding, for the composer's voice.</param>
/// <param name="notices">What the console tells the person, which the bell lists.</param>
/// <param name="starts">When the person last asked for each agent to start from here.</param>
/// <param name="stillOpen">What the person last asked about in this console, which the Inbox shows too.</param>
[RequestSizeLimit(Parley.Web.Pages.Projects.FilesModel.PlaceLimitBytes)]
[RequestFormLimits(MultipartBodyLengthLimit = Parley.Web.Pages.Projects.FilesModel.PlaceLimitBytes)]
public sealed class DetailModel(
    BrokerDirectory directory, SeatBook seats, Parley.Web.Notifications.NotificationLog notices, StartsAsked starts, StillOpenAsks stillOpen) : PageModel
{
    /// <summary>Asks for an agent that stopped owing an answer here to start, in one press (feature 059).</summary>
    /// <param name="agent">The agent the notice names.</param>
    /// <param name="followed">Whether the page's script asked, which reads the conversation itself afterwards.</param>
    /// <param name="anyway">The same agent, when the button pressed was the one that lets it start though memory is short.</param>
    /// <returns>Nothing for the script; the way back to the conversation otherwise.</returns>
    /// <remarks>
    /// <b>Decided again here</b>, from the same reading the notice was drawn from: a page open since before the person stopped the agent, or
    /// since before it began to work, asks for nothing. What became of it is said by the notice, and kept in the bell.
    /// </remarks>
    public async Task<IActionResult> OnPostStartAsync([FromForm] string? agent, [FromForm] bool followed = false, [FromForm] string? anyway = null)
    {
        if (directory.Find(Project) is not { } project || string.IsNullOrWhiteSpace(Id))
        {
            return RedirectToPage("/Index");
        }

        await ReadAsync(project, Id).ConfigureAwait(false);

        var resting = NotWorkingNow.FirstOrDefault(entry => entry.Who.Agent.Value == (anyway ?? agent));

        if (resting is { Who: { Memory: { } wait } waiting } && anyway is null)
        {
            // Pressed on a page drawn before it waited: that button asked for a start, and one waits already.
            notices.Add(project.Name.Value, Id, waiting.Agent.Value, $"{MemoryHolds.Amounts(wait)} {MemoryHolds.Next}", true);
        }
        else if (resting is { Who: { Memory: not null, Start: { } waits } held } && directory.Find(waits.Project) is { } holds)
        {
            var went = await BrokerDirectory.ReadAsync(() => new BrokerClient(directory.ClientFor(holds))
                .StartAnywayAsync(AgentName.Create(waits.Name), "a person let it through from a conversation in the web UI", HttpContext.RequestAborted))
                .ConfigureAwait(false);

            // Nothing waited any more, so nothing was asked and there is no start to speak of.
            if (went.Problem is not null || went.Value)
            {
                var pressed = starts.LetThrough(held.Key);

                if (went.Problem is not null)
                {
                    starts.Refuse(held.Key, pressed);
                }
            }

            notices.Add(
                project.Name.Value,
                Id,
                held.Agent.Value,
                went.Problem ?? (went.Value ? MemoryHolds.LetThrough : MemoryHolds.NoLonger),
                went.Problem is null);
        }
        else if (resting is { Starting: null, Who: { Start: { } at } who }
            && directory.Find(at.Project) is { } asks
            && starts.TryBegin(who.Key) is { } pressed)
        {
            // A broker that took too long, a connection that dropped, or a page closed meanwhile, may still have passed it on: it is left to the minute a start
            // has, not said at once to have failed and offered again.
            var unsure = false;
            var asked = await BrokerDirectory.ReadAsync(async () =>
            {
                try
                {
                    return await new BrokerClient(directory.ClientFor(asks))
                        .StartAsync(AgentName.Create(at.Name), "a person started it from a conversation in the web UI", HttpContext.RequestAborted)
                        .ConfigureAwait(false);
                }
                catch (Grpc.Core.RpcException failure) when (failure.StatusCode is Grpc.Core.StatusCode.DeadlineExceeded
                    or Grpc.Core.StatusCode.Cancelled or Grpc.Core.StatusCode.Unavailable or Grpc.Core.StatusCode.Internal)
                {
                    unsure = true;
                    throw;
                }
            }).ConfigureAwait(false);

            var did = asked.Value is { Asked: true, Setup: null };

            if (!did && !unsure)
            {
                starts.Refuse(who.Key, pressed);
            }

            notices.Add(
                project.Name.Value,
                Id,
                who.Agent.Value,
                did ? "It was asked to start."
                    : asked.Value?.Setup is { } setup ? $"It was not started: {SetupHolds.Reason(setup.Kind)}."
                    : asked.Problem ?? "It was not asked to start: no node on its machine can start it.",
                did);
        }

        if (followed)
        {
            return new NoContentResult();
        }

        // Sent back to the conversation and not drawn here, so a reload of the page does not press again.
        return RedirectToPage(new { project = project.Name.Value, id = Id, working = Working ? "true" : null });
    }

    /// <summary>The header a send's answer carries: <c>all</c>, <c>some</c> or <c>none</c> of the recipients took the words.</summary>
    /// <remarks>
    /// <b>A send shows as sending until it lands</b> (owner, exchange 139). The page's script posts the composer with
    /// <c>fetch</c> and reads this, never the page's words, to know whether the pending message has landed or did not go.
    /// </remarks>
    public const string SendHeader = "Parley-Send";

    /// <summary>Says in a header what became of a send, before the page is written.</summary>
    /// <param name="context">The handler about to run.</param>
    /// <param name="next">Runs it.</param>
    /// <returns>When the handler has run.</returns>
    public override async Task OnPageHandlerExecutionAsync(
        Microsoft.AspNetCore.Mvc.Filters.PageHandlerExecutingContext context,
        Microsoft.AspNetCore.Mvc.Filters.PageHandlerExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        _sending = context.HandlerMethod?.MethodInfo.Name == nameof(OnPostAsync);

        await next().ConfigureAwait(false);

        if (_sending)
        {
            Response.Headers[SendHeader] = SendState;

            // What was just sent has no strip yet, so the filter would hide it, and the person could think it did not go and send it
            // again (feature 076).
            Working &= SendState == "none";
        }
    }

    private bool _sending;

    /// <summary>What became of a send: <c>all</c> when the words went to everybody and nothing is left to say, <c>some</c>
    /// when some recipients took them, <c>none</c> otherwise.</summary>
    /// <remarks>
    /// Read off what the page keeps, not its words: the box is emptied only when everybody took them (a reply only when it
    /// went), and a problem said after the words went (files that did not follow) is not "all".
    /// </remarks>
    public string SendState =>
        Says is null && SendProblem is null && Sent.Count > 0 ? "all"
        : Sent.Any(result => result.Outcome.StartsWith("Sent.", StringComparison.Ordinal)) ? "some"
        : "none";

    /// <summary>Whether this page answers a send that somebody took.</summary>
    /// <remarks>The page's filter is remembered by the browser, so its script is told: it must not hide what was just sent.</remarks>
    public bool JustSent => _sending && SendState != "none";

    /// <summary>The composer's draft key, so the browser drops what it kept once a send went to everybody.</summary>
    /// <remarks>The composer keeps its draft until the server says the words went (<c>data-draft-until-sent</c>).</remarks>
    public string? SentDraft => _sending && SendState == "all" ? DraftKey : null;

    /// <summary>The key the composer keeps its draft under: this project and conversation.</summary>
    public string DraftKey => $"{Project}/conversation/{Id}";

    /// <summary>Which project this conversation belongs to.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Project { get; set; }

    /// <summary>Which conversation.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Id { get; set; }

    /// <summary>The messages, in the order the broker recorded them.</summary>
    public IReadOnlyList<Message> Messages { get; private set; } = [];

    /// <summary>The files placed in it, oldest first, which the transcript draws where they were placed (SPEC.md §9.5).</summary>
    public IReadOnlyList<SharedFile> Files { get; private set; } = [];

    /// <summary>What each placed text file's tile says (<see cref="TextGlimpses"/>).</summary>
    public TextTiles Tiles { get; private set; } = TextTiles.None;

    /// <summary>What is left of it, when an operator destroyed it.</summary>
    /// <remarks>
    /// Null for every conversation that still exists, and for an identifier that never named one.
    /// A destroyed conversation and one that never existed are different answers, and an operator
    /// who cannot tell them apart cannot tell a destroy from a store that lost something.
    /// </remarks>
    public DestroyedConversation? Destroyed { get; private set; }

    /// <summary>Everyone party to any exchange in it.</summary>
    public IReadOnlyList<AgentName> Participants { get; private set; } = [];

    /// <summary>The project's agents that have not taken part, offered beside the ones that have.</summary>
    /// <remarks>
    /// <see cref="Parley.Client.Rendering.RoomRoster.NotInIt"/>, the one rule the terminal's room reads too, so the page and
    /// the room cannot disagree about who is offered. Ticking one and sending addresses them, which brings them in.
    /// </remarks>
    public IReadOnlyList<AgentName> NotInIt { get; private set; } = [];

    /// <summary>The agents typing <c>@</c> offers in the box: everyone Choose recipients offers, the person aside.</summary>
    public IReadOnlyList<string> Mentionable =>
        [.. Participants.Concat(NotInIt).Where(agent => !PersonSeat.Is(agent)).Select(agent => agent.Value).Distinct(StringComparer.Ordinal)];

    /// <summary>Where each exchange stands, by identifier.</summary>
    public IReadOnlyDictionary<long, ExchangeSnapshot> Exchanges { get; private set; } =
        new Dictionary<long, ExchangeSnapshot>();

    /// <summary>What the registry says about each participant, by name.</summary>
    /// <remarks>
    /// Read beside the transcript so the roster can say whether an agent is running, startable
    /// or stranded. A participant is derived from the traffic (§5.0) and may have been retired
    /// or purged since it spoke, so a name in this conversation is not a promise of a row in the
    /// registry — anything missing is shown as unknown rather than invented.
    /// </remarks>
    public IReadOnlyDictionary<string, AgentRecord> Roll { get; private set; } =
        new Dictionary<string, AgentRecord>(StringComparer.Ordinal);

    /// <summary>What is waiting on the person here, one entry per agent, as the terminal's room lists it.</summary>
    /// <remarks>
    /// <see cref="Parley.Client.Seating.WaitingOnYou"/>, the one derivation both surfaces read, so the page and the room
    /// cannot disagree about who is waiting on the person or how many questions each has.
    /// </remarks>
    public IReadOnlyList<WaitingOn> WaitingOnYou { get; private set; } = [];

    /// <summary>The same as one list in the conversation's order, with who was asked whether it is still open.</summary>
    public WaitingHere Waiting { get; private set; } = WaitingHere.Nothing;

    /// <summary>This conversation's parent and children (SPEC.md §5.0).</summary>
    public ConversationLinks Links { get; private set; } = ConversationLinks.None;

    /// <summary>Every move in or out of this conversation, oldest first (SPEC.md §5.0).</summary>
    public IReadOnlyList<MoveRecord> Moves { get; private set; } = [];

    /// <summary>Settled pairs split across this and another conversation (SPEC.md §5.6).</summary>
    public IReadOnlyList<SettledElsewhere> SettledAcross { get; private set; } = [];

    /// <summary>Where an agent's next message went instead of here (SPEC.md §5.0).</summary>
    public IReadOnlyList<WroteElsewhere> WroteAcross { get; private set; } = [];

    /// <summary>Every read an agent made of an exchange here, and the project's newest searches (SPEC.md §5.8).</summary>
    public IReadOnlyList<HistoryRead> Reads { get; private set; } = [];

    /// <summary>One line for each agent that searched the history lately: how many searches and its newest.</summary>
    public IReadOnlyList<string> SearchLines => Reading.SearchLines(Reads);

    /// <summary>Says who read an exchange, for the line under its first message.</summary>
    /// <param name="exchangeId">The exchange.</param>
    /// <returns>For example <c>Read by billing@acme at 09:30</c>, or empty when nobody read it.</returns>
    /// <remarks>The one wording the terminal and the text export use (<c>Reading.ReadLine</c>).</remarks>
    public string ReadsOf(long exchangeId) =>
        Reading.ReadLine((_readsBy ??= Reads.Where(r => r.ExchangeId is not null).ToLookup(r => r.ExchangeId!.Value))[exchangeId].ToList(), null) ?? string.Empty;

    private ILookup<long, HistoryRead>? _readsBy;

    /// <summary>What is waiting on the person in this project's other conversations, oldest first.</summary>
    public IReadOnlyList<Delivered> Elsewhere { get; private set; } = [];

    /// <summary>What is waiting on the person in the project's other conversations, for a page to show beside this one.</summary>
    /// <returns>The list, 503 when the broker could not be read, or 404 for a project this console does not know.</returns>
    /// <remarks>
    /// Its own handler, read far less often than <see cref="OnGetFollowAsync"/>: it exports every open conversation the
    /// person is in. A partial with no frame, so it keeps no seat, and it reads what is owed without collecting anything,
    /// so unlike opening the Inbox it marks nothing delivered.
    /// </remarks>
    public async Task<IActionResult> OnGetWaitingElsewhereAsync()
    {
        if (directory.Find(Project) is not { } project || string.IsNullOrWhiteSpace(Id))
        {
            return NotFound();
        }

        var read = await BrokerDirectory.ReadAsync(async () =>
            await PersonOwes.ReadAsync(
                new BrokerClient(directory.ClientFor(project)), PersonSeat.On(project.Name), HttpContext.RequestAborted)
                .ConfigureAwait(false)).ConfigureAwait(false);

        if (read.Value is not { } owed)
        {
            return Unavailable(read.Problem);
        }

        Elsewhere = [.. owed.Where(item => !string.Equals(item.Message.ConversationId, Id, StringComparison.Ordinal))];

        Response.Headers.CacheControl = "no-store";

        return Partial("_WaitingElsewhere", this);
    }

    /// <summary>The start of a question, short enough for one line of the list.</summary>
    /// <param name="question">The question.</param>
    /// <returns>Up to a hundred characters, on one line, with an ellipsis when cut.</returns>
    public static string Start(WaitingQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);

        return Start(question.Asked);
    }

    /// <summary>The start of something an agent said, short enough for one line of a list.</summary>
    /// <param name="asked">What it said.</param>
    /// <returns>Up to a hundred characters, on one line, with an ellipsis when cut.</returns>
    /// <remarks>Another participant's words, so neutralised before they are drawn, as <see cref="InboxModel.Glimpse"/> does.</remarks>
    public static string Start(string asked)
    {
        ArgumentNullException.ThrowIfNull(asked);

        var flat = string.Join(' ', PlacedText.Neutralised(asked).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        return flat.Length <= 100
            ? flat
            : string.Concat(flat.AsSpan(0, char.IsHighSurrogate(flat[98]) ? 98 : 99), "\u2026");
    }

    /// <summary>What each participant is doing, as the terminal's room says it.</summary>
    public IReadOnlyDictionary<AgentName, Activity> ParticipantActivity { get; private set; } =
        new Dictionary<AgentName, Activity>();

    /// <summary>Who is at work here, and who owes a word on a Request and is not working, each drawn at the foot of its Request
    /// (features 076 and 080).</summary>
    /// <remarks>An entry whose <see cref="WorkHere.On"/> is null is work for the conversation alone: only the bar says it.</remarks>
    public IReadOnlyList<WorkHere> Work { get; private set; } = [];

    /// <summary>One of <see cref="Work"/> for each agent at work, which the bar above the message box names.</summary>
    public IReadOnlyList<WorkHere> AtWork => [.. Work.Where(entry => entry.Busy is not null).DistinctBy(entry => entry.Agent)];

    /// <summary>Whether any Request has a strip, so the bar has something to show.</summary>
    public bool HasStrips => Work.Any(entry => entry.On is not null);

    /// <summary>The state this conversation is in, as the list's tags say it (SPEC.md §11.6).</summary>
    public IReadOnlyList<StateTag> Tags { get; private set; } = [];

    /// <summary>Who stopped working for a Request here and has sent nothing since, each said on its Request.</summary>
    public IReadOnlyList<StoppedWork> Stopped { get; private set; } = [];

    /// <summary>What is said at the end once nothing is open and nobody is at work here, or null while that is not known to be so.</summary>
    public string? Finished { get; private set; }

    /// <summary>Why what the agents are doing could not be read, or null. Then nobody is said to be at work, nor anything finished.</summary>
    public string? AgentsProblem { get; private set; }

    /// <summary>The lines an entry says of agents that stopped working for it with nothing sent since.</summary>
    /// <param name="turn">The entry: one message, or a Request sent to several.</param>
    /// <returns>A sentence for each agent; empty for most entries.</returns>
    public IReadOnlyList<string> StoppedOn(IReadOnlyList<Message> turn)
    {
        ArgumentNullException.ThrowIfNull(turn);

        return Stopped.Count == 0 ? [] :
        [
            .. turn.SelectMany(message => Stopped.Where(line => line.On.Entry == message.Id)).Select(line => line.Says(ShortName(line.Agent))),
        ];
    }

    /// <summary>Those of <see cref="Work"/> who owe a word and are not working, which the bar names on a line of their own.</summary>
    /// <remarks>Not one the person stopped, which <see cref="StoppedHere"/> says.</remarks>
    public IReadOnlyList<WorkHere> AtRest => [.. Work.Where(entry => entry.Resting is { Reason: not RestReason.ByThePerson })];

    /// <summary>The agents in this conversation that the person stopped, whether or not they owe a word here (feature 079).</summary>
    public IReadOnlyList<AgentEverywhere> StoppedHere { get; private set; } = [];

    /// <summary>Who read the person's message here, owes the answer and is not working (feature 059).</summary>
    public IReadOnlyList<RestingHere> NotWorkingNow { get; private set; } = [];

    /// <summary>Whether the page shows only the Requests with a strip, worked on or stopped, and the latest message about each.</summary>
    /// <remarks>
    /// In the address, so the bar's Show is a link that works with no script. With one, the page's filter does it in place and keeps
    /// the address in step.
    /// </remarks>
    [BindProperty(SupportsGet = true)]
    public bool Working { get; set; }

    /// <summary>This page's address, showing everything or only the Requests with a strip.</summary>
    /// <param name="working">Whether only those.</param>
    /// <returns>The path, which keeps an embedded page embedded.</returns>
    public string ShowPath(bool working) =>
        $"/Conversations/Detail?project={Uri.EscapeDataString(Project ?? string.Empty)}&id={Uri.EscapeDataString(Id ?? string.Empty)}"
        + (working ? "&working=true" : string.Empty)
        + (ConsoleHost.Embedded(HttpContext) ? "&embed=1" : string.Empty);

    /// <summary>The agents an entry's strip says something of.</summary>
    /// <param name="turn">The entry: one message, or a Request sent to several.</param>
    /// <returns>One for each agent, in the order the Request names them; empty for an entry with no strip.</returns>
    public IReadOnlyList<WorkHere> WorkOn(IReadOnlyList<Message> turn)
    {
        ArgumentNullException.ThrowIfNull(turn);

        return Work.Count == 0 ? [] : [.. turn.SelectMany(message => Work.Where(entry => entry.On?.Entry == message.Id))];
    }

    /// <summary>Whether an entry is a Request with a strip, worked on or stopped, or the latest message about one.</summary>
    /// <param name="turn">The entry: one message, or a Request sent to several.</param>
    /// <returns>Whether <em>Being worked on</em> keeps it.</returns>
    public bool WorkedOn(IReadOnlyList<Message> turn)
    {
        ArgumentNullException.ThrowIfNull(turn);

        _workedOn ??= [.. Work.Select(entry => entry.On).OfType<RequestHere>().SelectMany(on => new[] { on.Entry, Threads[on.Exchange][^1].Id })];

        return turn.Any(message => _workedOn.Contains(message.Id));
    }

    private HashSet<long>? _workedOn;

    /// <summary>The anchor of the entry a Request is drawn in, which for a send to several agents is its first message's.</summary>
    /// <param name="request">The Request.</param>
    /// <returns>For example <c>#m12</c>.</returns>
    public string EntryOf(RequestHere request)
    {
        _entries ??= Turns().SelectMany(turn => turn.Select(message => (message.Id, Entry: turn[0].Id))).ToDictionary(pair => pair.Id, pair => pair.Entry);

        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"#m{_entries.GetValueOrDefault(request.Entry, request.Entry)}");
    }

    private Dictionary<long, long>? _entries;

    /// <summary>Everyone a message can go to: the message box's boxes, and the Choose recipients dialog's rows.</summary>
    /// <returns>The participants, the person first, then the project's agents not in it yet, each by role.</returns>
    /// <remarks>
    /// What each is doing is in the words both surfaces use (<see cref="Activities"/>, then the registry); the mark becomes the
    /// dot's colour.
    /// </remarks>
    public IReadOnlyList<RecipientRow> RecipientRows()
    {
        RecipientRow Row(AgentName who, bool inIt)
        {
            Roll.TryGetValue(who.Value, out var known);

            var (state, tone) = ParticipantActivity.TryGetValue(who, out var doing)
                    && Activities.Says(doing, DateTimeOffset.UtcNow) is { Length: > 0 } says
                ? (says, doing.Doing switch
                {
                    Parley.Client.Views.Doing.Working or Parley.Client.Views.Doing.Background => "working",
                    Parley.Client.Views.Doing.Stopped or Parley.Client.Views.Doing.Held => "stopped",
                    Parley.Client.Views.Doing.NotRunning => "off",
                    _ => "on",
                })
                : known is null
                    ? ("not in the registry", "off")
                    : (Roster.State(known), known.Status == AgentStatus.Active && known.Presence is AgentPresence.Running or AgentPresence.Here ? "on" : "off");

            return new RecipientRow(who, inIt, PersonSeat.Is(who), known is not null && Roster.HasStatedWhatItOwns(known) ? known.Owns : null, state, tone);
        }

        static IEnumerable<AgentName> InOrder(IEnumerable<AgentName> names) =>
            names.OrderBy(who => !PersonSeat.Is(who)).ThenBy(who => who.Role, StringComparer.Ordinal).ThenBy(who => who.Machine, StringComparer.Ordinal);

        var inIt = new HashSet<string>(Participants.Select(p => p.Value), StringComparer.Ordinal);

        return
        [
            .. InOrder(Participants.Distinct()).Select(who => Row(who, inIt: true)),
            .. InOrder(NotInIt.Where(who => !inIt.Contains(who.Value)).Distinct()).Select(who => Row(who, inIt: false)),
        ];
    }

    /// <summary>Why this project could not be read, when it could not.</summary>
    public string? Problem { get; private set; }

    /// <summary>When the broker answered.</summary>
    public DateTimeOffset AsOf { get; private set; }

    /// <summary>Who the operator is writing to.</summary>
    [BindProperty, FromForm]
    public IList<string> Targets { get; set; } = [];

    /// <summary>Whether to write to everybody in this conversation instead of a chosen few.</summary>
    /// <remarks>
    /// It expands to <see cref="Participants"/> — this conversation's, not the project's. The
    /// terminal's equivalent is project-wide because that is where it is offered, from the list of
    /// conversations rather than from inside one. The two surfaces are not disagreeing: each offers
    /// everybody in the thing it is looking at.
    /// </remarks>
    [BindProperty, FromForm]
    public bool Everyone { get; set; }

    /// <summary>What the operator wrote.</summary>
    /// <remarks>
    /// Bound on a POST only, so a link carrying <c>Says=</c> opens an empty box: what is in the box is what the person
    /// typed, or the words of the roadmap item the broker's reservation names, never anything a link supplied.
    /// </remarks>
    [BindProperty, FromForm]
    public string? Says { get; set; }

    /// <summary>What the person pasted or dropped into the box, to place and name in the message.</summary>
    [BindProperty, FromForm]
    public IList<IFormFile> Attachments { get; set; } = [];

    /// <summary>Files an earlier press placed before its send failed, each as its name and hash, so they are not uploaded again.</summary>
    /// <remarks>Only ever words in a message the person is sending: nothing is opened or fetched from these.</remarks>
    [BindProperty, FromForm]
    public IList<string> Attached { get; set; } = [];

    /// <summary>The exchange this is an answer to, when the person chose to reply to an agent's question.</summary>
    /// <remarks>
    /// Chosen by the person, never inferred (SPEC.md 5.6): the button is on the question being answered. Without it the
    /// words are a new Request, as everything else a person writes is.
    /// </remarks>
    [BindProperty, FromForm]
    public long? ReplyTo { get; set; }

    /// <summary>The agent whose question <see cref="ReplyTo"/> answers, or null when that question no longer waits here.</summary>
    /// <remarks>Read only for a page that answers a refused send: the page's script names it for a reply being written.</remarks>
    public AgentName? ReplyingTo => ReplyTo is { } exchange ? Waiting.Entry(exchange)?.From : null;

    /// <summary>Whether a message is an agent's question back to the person that is still waiting on them.</summary>
    /// <param name="message">The message.</param>
    /// <returns><see langword="true"/> for the latest thing said to the person on an exchange the person owes the next move on.</returns>
    /// <remarks>
    /// Who owes comes from the wait-for graph and never from the transcript's last message. An agent may settle its question
    /// by handing the turn back (SPEC.md §5.6), which writes no message, so the transcript would go on saying the person owes
    /// what they do not.
    /// </remarks>
    public bool AwaitsReply(Message message) =>
        message.Type is MessageType.Clarify or MessageType.Request
        && message.To.Role == "human-user"
        && WaitingOnYou.Any(on => on.Questions.Any(question => question.Exchange == message.ExchangeId))
        && Messages.Last(m => m.ExchangeId == message.ExchangeId).Id == message.Id;

    /// <summary>What a reply that leaves an entry open, or closes it with an outcome, does to the steps held under it (SPEC.md §5.3).</summary>
    /// <param name="exchange">The entry's exchange.</param>
    /// <param name="outcome">The outcome, or empty for leaving it open.</param>
    /// <returns>The sentence, or <see langword="null"/> when it holds none.</returns>
    public string? OfSteps(long exchange, string outcome) =>
        Waiting.Entry(exchange) is { Question.HeldSteps: { Count: > 0 } held } ? HeldStepWords.Chosen(outcome, held) : null;

    /// <summary>The steps held under an entry while the agent owes the next word, for the Request that opened it.</summary>
    /// <param name="message">The entry's message.</param>
    /// <returns>
    /// The steps in order; empty for any other message, once the exchange has ended, and while it waits on the person, when they
    /// are drawn with the buttons on the entry that waits.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="message"/> is <see langword="null"/>.</exception>
    public IReadOnlyList<string> HeldUnder(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return message.Type == MessageType.Request
            && Exchanges.TryGetValue(message.ExchangeId, out var snapshot)
            && snapshot is { State: ExchangeState.Open, HeldSteps.Count: > 0 }
            && !Messages.Any(said => said.ExchangeId == message.ExchangeId && AwaitsReply(said))
                ? snapshot.HeldSteps
                : [];
    }

    /// <summary>Whether an exchange was opened by an agent's Request to the person, so the person's Result closes it.</summary>
    /// <param name="exchangeId">The exchange.</param>
    /// <returns>True when its first message is a Request to the person from somebody else.</returns>
    /// <remarks>
    /// Read from the exchange's first message, never the one waiting: after the person and the agent have each asked back
    /// once, what waits is the agent's Clarify, and the Request is still the agent's to the person, whose Result closes it.
    /// Reading the waiting message's type dropped Mark as done there, a to-do's included (owner, exchange #168).
    /// </remarks>
    public bool OpenedByAnAgent(long exchangeId) =>
        Messages.FirstOrDefault(m => m.ExchangeId == exchangeId) is { Type: MessageType.Request } opened
        && PersonSeat.Is(opened.To)
        && !PersonSeat.Is(opened.From);

    /// <summary>The outcome the person chose, when their words close an agent's Request as well as answer it.</summary>
    /// <remarks>Empty means a reply that leaves it open, which is a Clarify (SPEC.md 5.6).</remarks>
    [BindProperty, FromForm]
    public string? Outcome { get; set; }

    /// <summary>The agent's Request the person marks done with one press.</summary>
    [BindProperty, FromForm]
    public long Finishing { get; set; }

    /// <summary>Which of the one-press buttons the person pressed, as its own form says: <c>MarkDone</c> or <c>CloseTodo</c>.</summary>
    /// <remarks>
    /// The address picks the handler, and a link can carry one, so each handler also checks the form it was sent is its own:
    /// a press of Close can never send Mark done, nor the reverse.
    /// </remarks>
    [BindProperty, FromForm]
    public string? Pressed { get; set; }

    /// <summary>Sends the Done Result, with no words, on one agent's Request waiting on the person (SPEC.md §5.3).</summary>
    /// <returns>The page, saying what happened.</returns>
    /// <remarks>
    /// <b>Mark as done, not Close without answering</b> (owner, exchanges #133 and #144): the person did what was asked, and
    /// the Inbox's Done already says so with no words. It is the person's own Result, through the seat, so the broker checks
    /// the exchange is theirs to answer; closing without answering stays on All Agents' Held-up work.
    /// </remarks>
    public async Task<IActionResult> OnPostMarkDoneAsync()
    {
        if (directory.Find(Project) is not { } project)
        {
            return RedirectToPage("/Index");
        }

        if (!string.Equals(Pressed, "MarkDone", StringComparison.Ordinal))
        {
            return await NotPressedAsync("Nothing was marked done").ConfigureAwait(false);
        }

        var token = HttpContext.RequestAborted;
        var seated = await PersonSeats.EnsureAsync(seats, directory, project, token).ConfigureAwait(false);

        if (seated.Hold is not { } hold)
        {
            SendProblem = $"Nothing was marked done: {seated.Problem}";

            await OnGetAsync().ConfigureAwait(false);

            return Page();
        }

        var answered = await new SeatVoice(directory.AgentsFor(project), hold.Seat)
            .ResultAsync(hold, Finishing, [(PayloadShape.WholeRequest, string.Empty, SeatVoice.MayGoWithoutWords)], token)
            .ConfigureAwait(false);

        Sent = [("Done", answered.Says)];
        // The flag, not the words: a Result that went says "Sent, and…", which Tell's match on "Sent." reads as refused.
        notices.Add(project.Name.Value, Id, "Done", answered.Says, answered.Closed);
        EndedOnItsEntry = answered.Closed;

        await OnGetAsync().ConfigureAwait(false);

        return Page();
    }

    /// <summary>
    /// Closes one to-do without an answer, the conversation page's Close beside Mark done (SPEC.md §5.3, §10.2's
    /// <c>close_request</c>).
    /// </summary>
    /// <returns>The page, saying what happened.</returns>
    /// <remarks>
    /// <para>
    /// <b>A to-do waiting on the person, and nothing else</b> (owner, exchange #251: to-dos only). The broker would close any
    /// open Request the person is party to, so this page checks first, against a fresh read of this conversation, that the
    /// exchange is an open to-do in it that waits on the person, as the button is drawn only then and the terminal's and
    /// Inbox's Close check the same: a post naming anything else closes nothing.
    /// </para>
    /// <para>
    /// No reason is sent. The press is the person's choice not to do it, and the agent is told by the broker's own sentence.
    /// </para>
    /// </remarks>
    public async Task<IActionResult> OnPostCloseTodoAsync()
    {
        if (directory.Find(Project) is not { } project)
        {
            return RedirectToPage("/Index");
        }

        if (!string.Equals(Pressed, "CloseTodo", StringComparison.Ordinal))
        {
            return await NotPressedAsync("Nothing was closed").ConfigureAwait(false);
        }

        await OnGetAsync().ConfigureAwait(false);

        if (!IsOpenTodo(Finishing) || !WaitingOnYou.Any(on => on.Questions.Any(question => question.Exchange == Finishing)))
        {
            SendProblem = "Nothing was closed: that is not a to-do waiting on you in this conversation.";

            return Page();
        }

        var read = await BrokerDirectory.ReadAsync(async () =>
            await new BrokerClient(directory.ClientFor(project))
                .CloseRequestAsync(Finishing, null, HttpContext.RequestAborted)
                .ConfigureAwait(false)).ConfigureAwait(false);

        var closed = read is { Reachable: true, Value: true };
        var says = !read.Reachable
            ? read.Problem ?? "The broker could not be reached, so nothing was closed."
            : closed ? "Closed, and the agent is told." : "That to-do is not open, so nothing changed.";

        Sent = [("Closed", says)];
        notices.Add(project.Name.Value, Id, "Closed", says, closed);
        EndedOnItsEntry = closed;

        await OnGetAsync().ConfigureAwait(false);

        return Page();
    }

    /// <summary>
    /// Asks each agent with something waiting on the person here whether it still does, to-dos included (SPEC.md §5.6,
    /// exchange #394).
    /// </summary>
    /// <returns>The page, whose list then says who was asked and when.</returns>
    /// <remarks>
    /// <see cref="StillOpen.AskAsync"/>, the round the Inbox and the terminal run, for this one conversation. It closes
    /// nothing. One round runs at a time in this console, whichever page asked: two at once would each ask an agent the other
    /// had not finished asking.
    /// </remarks>
    public async Task<IActionResult> OnPostStillOpenAsync()
    {
        if (directory.Find(Project) is not { } project || string.IsNullOrWhiteSpace(Id))
        {
            return RedirectToPage("/Index");
        }

        if (!string.Equals(Pressed, "StillOpen", StringComparison.Ordinal))
        {
            return await NotPressedAsync("Nobody was asked").ConfigureAwait(false);
        }

        if (!stillOpen.TryBeginRound())
        {
            SendProblem = InboxModel.AlreadyAsking;
        }
        else
        {
            try
            {
                await AskWhichAreStillOpenAsync(project, Id).ConfigureAwait(false);
            }
            finally
            {
                stillOpen.EndRound();
            }
        }

        await OnGetAsync().ConfigureAwait(false);

        return Page();
    }

    private async Task AskWhichAreStillOpenAsync(ProjectSettings project, string id)
    {
        var token = HttpContext.RequestAborted;
        var seated = await PersonSeats.EnsureAsync(seats, directory, project, token).ConfigureAwait(false);

        if (seated.Hold is not { } hold)
        {
            SendProblem = $"Nobody was asked: {seated.Problem}";

            return;
        }

        var voice = new SeatVoice(directory.AgentsFor(project), hold.Seat);
        var read = await BrokerDirectory.ReadAsync(async () =>
            await StillOpen.AskAsync(
                new BrokerClient(directory.ClientFor(project)), voice, project.Name.Value, stillOpen.Latest(), id, token)
                .ConfigureAwait(false)).ConfigureAwait(false);

        if (read.Value is not { } round)
        {
            SendProblem = $"Nobody was asked: {read.Problem}";

            return;
        }

        stillOpen.Replace(project.Name.Value, id, round.Asks);

        var says = StillOpen.Says(round, here: true);

        Sent = [("Still open?", says)];
        notices.Add(project.Name.Value, id, "Still open?", says, round.Problems.Count == 0);

        // The list itself says who was asked and when, so what went as asked is there to look up.
        EndedOnItsEntry = round.Problems.Count == 0;
    }

    /// <summary>Refuses a one-press post whose form is not the handler's own, and draws the page again.</summary>
    /// <param name="nothing">What did not happen, such as "Nothing was closed".</param>
    /// <returns>The page, saying so.</returns>
    /// <remarks>
    /// A form that names no button is the message box's, so what did not happen is the send: the person who pressed Send was
    /// told that nothing was marked done (exchange 428).
    /// </remarks>
    private async Task<IActionResult> NotPressedAsync(string nothing)
    {
        SendProblem = $"{(Pressed is null ? "Your message was not sent" : nothing)}, because this page's address belongs to another button. "
            + "Try again. If it is refused again, reload the page first.";

        await OnGetAsync().ConfigureAwait(false);

        return Page();
    }

    /// <summary>Whether an exchange is a to-do in this conversation that is still open (SPEC.md §5.3).</summary>
    /// <param name="exchangeId">The exchange.</param>
    /// <returns><see langword="true"/> for an open to-do; Close is offered on nothing else.</returns>
    public bool IsOpenTodo(long exchangeId) =>
        Exchanges.TryGetValue(exchangeId, out var snapshot)
        && snapshot.State == ExchangeState.Open
        && ResultTodos.IsTodo(snapshot.RequestGroup);

    /// <summary>Whether an exchange is a to-do (SPEC.md §5.3), open or ended.</summary>
    /// <param name="exchangeId">The exchange.</param>
    /// <returns><see langword="true"/> for a to-do.</returns>
    public bool IsTodo(long exchangeId) =>
        Exchanges.TryGetValue(exchangeId, out var snapshot) && ResultTodos.IsTodo(snapshot.RequestGroup);

    /// <summary>
    /// How a to-do ended or a request was withdrawn, drawn on its entry; <see langword="null"/> for one still open or any
    /// other exchange.
    /// </summary>
    /// <param name="message">A message of the conversation.</param>
    /// <returns>
    /// The ending, for the Request that opened it, or what is left of it once retention has taken that; otherwise
    /// <see langword="null"/>.
    /// </returns>
    public TodoEnding? EndingOf(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return Endings.TryGetValue(message.ExchangeId, out var ending) && TodoEndings.CarriesState(message, Whole) ? ending : null;
    }

    /// <summary>Whether a whole entry is left out, because its to-do's state already says it (SPEC.md §5.3).</summary>
    /// <param name="turn">The entry: one message, or a Request sent to several.</param>
    /// <returns><see langword="true"/> when every message of it folds into its to-do.</returns>
    public bool Folded(IReadOnlyList<Message> turn)
    {
        ArgumentNullException.ThrowIfNull(turn);

        return turn.Count > 0 && turn.All(Folds);
    }

    private bool Folds(Message message) => TodoEndings.Folds(message, Whole);

    private IReadOnlyDictionary<long, TodoEnding> Endings => _endings ??= TodoEndings.All(Whole);

    private IReadOnlyDictionary<long, TodoEnding>? _endings;

    /// <summary>The agents a link ticked for the person, so they can untick before sending.</summary>
    /// <remarks>Only a head start on <see cref="Targets"/>: it is read on a GET and nothing is addressed until Send.</remarks>
    [BindProperty(SupportsGet = true)]
    public IList<string> With { get; set; } = [];

    /// <summary>The seat this person holds in this project, or null if they hold none.</summary>
    /// <remarks>
    /// The composer always speaks as the person. A surface without a seat has no name in the
    /// registry to send as, and the console must not invent one — SPEC.md §13 rests on a name belonging to
    /// whoever launched the process claiming it.
    /// </remarks>
    public SeatHold? Seat { get; private set; }

    /// <summary>What became of each message, once any were sent.</summary>
    public IReadOnlyList<(string Agent, string Outcome)> Sent { get; private set; } = [];

    /// <summary>Whether everything went as asked, so what became of it is there to look up rather than to read.</summary>
    /// <remarks>
    /// <para>
    /// A message sent from the composer stays in plain view otherwise: a refused send, or one whose receiver nothing can
    /// start, is something the person has to act on.
    /// </para>
    /// <para>
    /// A Mark done, Mark as done or Close that ended its exchange counts as asked whatever else it says (exchange #257): the
    /// transcript already shows how it ended (a to-do on its own entry, any other Request in its state and the Result), so
    /// opening the composer to say so again covers the place the person pressed it. One that did not end it stays in plain
    /// view.
    /// </para>
    /// </remarks>
    public bool SentAsAsked => Sent.Count > 0
        && (EndedOnItsEntry || Sent.All(result => Parley.Client.Seating.SeatVoice.GoesOnUnaided(result.Outcome)));

    /// <summary>Whether this post was a Mark done or Close that ended its exchange, which the entry itself now shows.</summary>
    private bool EndedOnItsEntry { get; set; }

    /// <summary>Why nothing could be sent, when nothing could.</summary>
    public string? SendProblem { get; private set; }

    /// <summary>The messages as the page draws them: a send to several agents is one turn, not one per agent.</summary>
    /// <returns>Each turn, in the order the broker recorded its first message.</returns>
    public IReadOnlyList<IReadOnlyList<Message>> Turns() => _turns ??= MovePicking.Turns(Messages);

    private IReadOnlyList<IReadOnlyList<Message>>? _turns;

    /// <summary>The message that opened the exchange a message belongs to, as far as this conversation holds it.</summary>
    /// <param name="message">A message in the conversation.</param>
    /// <returns>The first of its exchange's messages here, which is the message itself when it opened the exchange.</returns>
    public Message ThreadStart(Message message) => Threads[message.ExchangeId][0];

    /// <summary>How many messages belong to the exchanges of one entry in the transcript.</summary>
    /// <param name="turn">The entry: one message, or a Request sent to several, each its own exchange.</param>
    /// <returns>The count, leaving out what folds into a to-do's state, since it is not drawn (SPEC.md §5.3).</returns>
    public int ThreadSize(IReadOnlyList<Message> turn) =>
        turn.Sum(message => Threads[message.ExchangeId].Count(other => !Folds(other)));

    /// <summary>A few words of a message on one line, for saying which thread another message continues.</summary>
    /// <param name="message">The message.</param>
    /// <returns>The words, shortened. Razor encodes them, as it does every peer's words.</returns>
    public static string ThreadExcerpt(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);

        const int Longest = 90;

        var words = string.Join(' ', PayloadShape.Spoken(message.PayloadJson).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        return words.Length <= Longest ? words : words[..Longest] + "…";
    }

    private Dictionary<long, List<Message>> Threads => _threads ??= Messages
        .GroupBy(message => message.ExchangeId)
        .ToDictionary(thread => thread.Key, thread => thread.ToList());

    private Dictionary<long, List<Message>>? _threads;

    /// <summary>Says where the exchange a message belongs to stands.</summary>
    /// <param name="message">The message.</param>
    /// <returns>The state in words, or empty when the export did not include the exchange.</returns>
    /// <remarks>
    /// Read from the export rather than inferred from the messages, because an exchange a person closed
    /// and one that was finished can carry the same last message — and an operator opens a conversation
    /// precisely because something went wrong.
    /// </remarks>
    public string StateOf(Message message) =>
        Exchanges.TryGetValue(message.ExchangeId, out var snapshot)
            ? snapshot.State == ExchangeState.Open ? "still open, awaiting a result" : Reading.State(snapshot)
            : string.Empty;

    /// <summary>What a reply settled (SPEC.md §5.6), from the record rather than its words.</summary>
    /// <param name="message">The message.</param>
    /// <returns>The sentence, or empty when it settled nothing.</returns>
    public string SettledBy(Message message) =>
        Reading.Settled(message, Whole) is { Count: > 0 } settled ? Reading.SettledLine(settled) : string.Empty;

    /// <summary>Where a Request to a role stands, beneath its first Request (SPEC.md §5.5).</summary>
    /// <param name="message">The message.</param>
    /// <returns>The sentence, or empty for any other message.</returns>
    public string RoleRequestOf(Message message) => Reading.RoleRequest(message, Whole) ?? string.Empty;

    /// <summary>The conversation as one export, for the derivations that read messages and exchanges together.</summary>
    private ConversationExport Whole => _whole ??= new ConversationExport([.. Messages], [.. Exchanges.Values], null);

    private ConversationExport? _whole;

    /// <summary>Whether the exchange a message belongs to was closed by a person rather than finished.</summary>
    /// <param name="message">The message.</param>
    /// <returns><see langword="true"/> when its exchange closed with outcome <c>closed</c>.</returns>
    public bool ClosedUnfinished(Message message) =>
        Exchanges.TryGetValue(message.ExchangeId, out var snapshot) && snapshot.Outcome == ExchangeOutcome.Closed;

    /// <summary>The chip at the right of a message's header: its exchange's number and how that exchange stands.</summary>
    /// <param name="message">The message.</param>
    /// <returns>The chip; <see cref="ChipKind.Unknown"/>, its number alone, when the export did not include the exchange.</returns>
    /// <remarks>
    /// Read from the exchange's record, as <see cref="StateOf"/> is, never from the messages (FR-010). A to-do says how it
    /// ended in the words its own entry uses (<see cref="TodoEndings"/>). Any other closed exchange reads Closed and never
    /// says who closed it: outcome <c>closed</c> is written when the person closes an exchange and when the agents close
    /// their conversation by consensus (SPEC.md §5.0). A closed exchange whose outcome the broker did not send reads the same.
    /// </remarks>
    public ExchangeChip ChipOf(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var id = message.ExchangeId;

        if (!Exchanges.TryGetValue(id, out var snapshot))
        {
            return new ExchangeChip(id, ChipKind.Unknown, string.Empty, null);
        }

        if (snapshot.State == ExchangeState.Open)
        {
            return new ExchangeChip(id, ChipKind.Open, "Open", ChipIcons.Open);
        }

        if (ResultTodos.IsTodo(snapshot.RequestGroup) && Endings.TryGetValue(id, out var ending))
        {
            return ending.Kind switch
            {
                TodoEndKind.Done or TodoEndKind.Answered or TodoEndKind.Acknowledged =>
                    new ExchangeChip(id, ChipKind.Done, TodoEndings.Label(ending), TodoIcons.For(TodoEndKind.Done)),
                TodoEndKind.Closed => new ExchangeChip(id, ChipKind.Closed, "Closed", TodoIcons.For(ending.Kind)),
                TodoEndKind.ClosedWithConversation => new ExchangeChip(id, ChipKind.Closed, "Closed", TodoIcons.For(ending.Kind)),
                TodoEndKind.Settled => Settled(id, ending.SettledBy),
                TodoEndKind.Accepted => new ExchangeChip(id, ChipKind.Done, "Closed", TodoIcons.Done),
                TodoEndKind.Withdrawn => Withdrawn(id),
                _ => new ExchangeChip(id, ChipKind.Blocked, "Blocked", ChipIcons.Blocked),
            };
        }

        return snapshot.Outcome switch
        {
            ExchangeOutcome.Complete => new ExchangeChip(id, ChipKind.Done, "Done", TodoIcons.Done),
            ExchangeOutcome.Blocked => new ExchangeChip(id, ChipKind.Blocked, "Blocked", ChipIcons.Blocked),
            ExchangeOutcome.Closed or null => new ExchangeChip(id, ChipKind.Closed, "Closed", TodoIcons.Closed),
            ExchangeOutcome.Settled => Settled(id, snapshot.SettledBy),
            // The agent's own request, closed by its note after the person's reply (SPEC.md §5.6): it came to an end, so it
            // takes Done's colour and icon, and the person's word for it, Closed (exchange #379).
            ExchangeOutcome.Accepted => new ExchangeChip(id, ChipKind.Done, "Closed", TodoIcons.Done),
            ExchangeOutcome.Withdrawn => Withdrawn(id),
            _ => throw new ArgumentOutOfRangeException(nameof(message), snapshot.Outcome, "Not an outcome."),
        };

        // Taken back by the agent that asked (SPEC.md §5.6): the neutral colour of settled, since nobody answered it, and the
        // tick, since nothing is owed on it any more.
        static ExchangeChip Withdrawn(long id) => new(id, ChipKind.Settled, "Withdrawn", TodoIcons.Done);

        static ExchangeChip Settled(long id, long? by) => new(
            id,
            ChipKind.Settled,
            by is { } other ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Settled in #{other}") : "Settled",
            ChipIcons.Settled);
    }

    /// <summary>Who wrote a message, as its header says it at a glance: a role, You, or Parley.</summary>
    /// <param name="message">The message.</param>
    /// <returns>The short name; the full address is in the header's details.</returns>
    /// <remarks>From the attribution and the address, as <see cref="Speaker.From"/> is, never from the words.</remarks>
    public string ShortFrom(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var full = Speaker.From(message);

        return !string.Equals(full, message.From.Value, StringComparison.Ordinal) ? full
            : PersonSeat.Is(message.From) ? "You"
            : ShortName(message.From);
    }

    /// <summary>Who a message was for, as its header says it at a glance: a role, you, or Parley.</summary>
    /// <param name="message">The message.</param>
    /// <returns>The short name.</returns>
    public string ShortTo(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return Facilitation.Is(message.To) ? Facilitation.DisplayName
            : PersonSeat.Is(message.To) ? "you"
            : ShortName(message.To);
    }

    /// <summary>An agent's name in a header: its role, or its full address where the role alone would mislead.</summary>
    /// <param name="agent">An agent that is neither the person's seat nor Parley.</param>
    /// <returns>The role, or the address in full.</returns>
    /// <remarks>
    /// A role reads as somebody else when it is <c>you</c> or <c>parley</c> in any letter case, which the header uses for the
    /// person and for Parley itself, and it names two agents when two participants of this conversation share it (one role
    /// on two machines). Either way the full address is the only true name.
    /// </remarks>
    public string ShortName(AgentName agent) =>
        string.Equals(agent.Role, "you", StringComparison.OrdinalIgnoreCase)
        || string.Equals(agent.Role, Facilitation.DisplayName, StringComparison.OrdinalIgnoreCase)
        || SharedRoles.Contains(agent.Role)
            ? agent.Value
            : agent.Role;

    /// <summary>Every role that more than one participant of the conversation holds, the person and Parley aside.</summary>
    private HashSet<string> SharedRoles => _sharedRoles ??= Messages
        .SelectMany(m => new[] { m.From, m.To })
        .Where(agent => !PersonSeat.Is(agent) && !Facilitation.Is(agent))
        .Select(agent => (agent.Role, agent.Value))
        .Distinct()
        .GroupBy(agent => agent.Role, StringComparer.OrdinalIgnoreCase)
        .Where(role => role.Count() > 1)
        .Select(role => role.Key)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private HashSet<string>? _sharedRoles;

    /// <summary>An address in full, as the header's details give it, saying which is the person's.</summary>
    /// <param name="name">The full name the transcript draws.</param>
    /// <param name="agent">The address it stands for.</param>
    /// <returns>For example <c>human-user@alpha (you)</c>.</returns>
    public static string Address(string name, AgentName agent) =>
        PersonSeat.Is(agent) && string.Equals(name, agent.Value, StringComparison.Ordinal) ? name + " (you)" : name;

    /// <summary>What kind of message an entry is, as the header's details say it.</summary>
    /// <param name="turn">The entry: one message, or a Request sent to several.</param>
    /// <returns>For example <c>Request, a to-do</c> or <c>Request, sent to 2 agents</c>.</returns>
    public string TypeOf(IReadOnlyList<Message> turn)
    {
        ArgumentNullException.ThrowIfNull(turn);

        var message = turn[0];
        var kind = message.Type.ToString();

        return turn.Count > 1 ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{kind}, sent to {turn.Count} agents")
            : message.Type == MessageType.Request && IsTodo(message.ExchangeId) ? kind + ", a to-do"
            : Reading.IsClosingNote(message, Whole) ? "Closing note"
            : Reading.IsWithdrawal(message, Whole) ? "Reason for withdrawing"
            : kind;
    }

    /// <summary>Who closed an exchange with this note, beneath it, and the sentence its title gives (SPEC.md §5.6).</summary>
    /// <param name="message">The message.</param>
    /// <returns>
    /// The short line and the whole sentence for a closing note that is not a to-do's, whose ending is on the to-do itself;
    /// <see langword="null"/> for any other message.
    /// </returns>
    /// <remarks>From the record, never the note's words (<see cref="Reading.IsClosingNote"/>).</remarks>
    public (string Label, string Title)? ClosedByOf(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);

        // Reading's rule, so the words and who is named agree with the terminal and the written transcript.
        if (Reading.ClosedBy(message, Whole) is not { } label)
        {
            return null;
        }

        return (label, label + " · " + LocalTime.DayMonthTime(message.CreatedUtc, PersonClock.Here)
            + ": it took your reply as the answer. Nothing waits on you.");
    }

    /// <summary>How a to-do ended or a request was withdrawn, for the header's details and the title of its mark.</summary>
    /// <param name="message">The message.</param>
    /// <returns>The sentence, or empty for a message that carries no such ending (<see cref="EndingOf"/>).</returns>
    /// <remarks>
    /// The ending in the words of its mark on the entry, with the day and time that mark leaves to its title. Where a
    /// to-do came from is not said here: <see cref="Reading.TodoLine"/> already says it beneath the Request.
    /// </remarks>
    public string TodoLineOf(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return EndingOf(message) is { } ending
            ? TodoEndings.Label(ending) + " on " + LocalTime.Day(ending.AtUtc, PersonClock.Here) + " at "
                + LocalTime.ShortClock(ending.AtUtc, PersonClock.Here) + "."
                + ending.Kind switch
                {
                    TodoEndKind.Settled or TodoEndKind.Accepted => string.Empty,
                    TodoEndKind.Withdrawn => " Nothing waits on you.",
                    _ => " The agent was told.",
                }
            : string.Empty;
    }

    /// <summary>Where a following page asks for the conversation again, drawn as this page is.</summary>
    public string FollowPath => ShowPath(Working) + "&handler=Follow";

    /// <summary>A digest of a rendered region, which a following page compares to decide whether anything changed.</summary>
    /// <param name="html">The region as rendered.</param>
    /// <returns>SHA-256 of its UTF-8 bytes, in lowercase hex.</returns>
    public static string Digest(string html)
    {
        ArgumentNullException.ThrowIfNull(html);

        return Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(html)));
    }

    /// <summary>The conversation's changing region again, for a page that is following it.</summary>
    /// <returns>
    /// The region, or 503 carrying the reason when the broker could not be read, or 404 for a project this
    /// console does not know.
    /// </returns>
    /// <remarks>
    /// <para>
    /// <b>The transcript follows its conversation.</b> A move can change its middle, and
    /// the page keeps the message a reader is looking at where it was, so a page never changes under a reader
    /// mid-sentence, and a reader at the bottom sees an answer arrive without reloading.
    /// </para>
    /// <para>
    /// <b>The whole region rather than the messages after one the reader has.</b> A new message is not the
    /// only change: an earlier exchange closes, a participant's standing in the roster moves, a note about
    /// who could see a message gains a name. The terminal reads the whole export and redraws when the text
    /// differs, and this is that, with the page comparing digests so nothing is touched when nothing changed.
    /// </para>
    /// <para>
    /// <b>A read that follows must not keep a seat.</b> The frame touches a seat on every render, because a
    /// page render is evidence somebody is at the console and <see cref="SeatBook.IdleAfter"/> is the only
    /// thing that releases a seat whose person has gone. A tab polling every few seconds is not a person, and
    /// a follow that counted would hold a seat for as long as a browser stayed open — which is the case the
    /// idle release exists for. So this returns a partial, which has no frame, and reads no seat.
    /// </para>
    /// <para>
    /// A failed read changes nothing on the page: it answers 503 and the page keeps what it shows and says it
    /// may be out of date. A 200 with an empty region would replace a conversation with nothing because of a
    /// moment's trouble reaching the broker.
    /// </para>
    /// </remarks>
    public async Task<IActionResult> OnGetFollowAsync()
    {
        var project = directory.Find(Project);

        if (project is null || string.IsNullOrWhiteSpace(Id))
        {
            return NotFound();
        }

        await ReadAsync(project, Id).ConfigureAwait(false);

        Response.Headers.CacheControl = "no-store";

        return Problem is null ? Partial("_Follow", this) : Unavailable(Problem);
    }

    /// <summary>The transcript as text, with its annotations intact.</summary>
    /// <returns>A file the operator can take away.</returns>
    /// <remarks>
    /// <para>
    /// The annotations travel with it. An export that dropped them would be the misleading
    /// artefact the whole view exists to prevent, one step further from anybody who could catch
    /// it — read somewhere else, by somebody who never saw the page.
    /// </para>
    /// <para>
    /// A broker that did not answer produces no file at all. Writing an empty transcript would be
    /// the same artefact by a different route: a plausible document, saved and filed, in which a
    /// conversation that happened appears never to have — and unlike a blank page on screen,
    /// nothing about the file says the read failed.
    /// </para>
    /// </remarks>
    public async Task<IActionResult> OnGetTranscriptAsync([FromQuery] string? times = null)
    {
        var project = directory.Find(Project);

        if (project is null || string.IsNullOrWhiteSpace(Id))
        {
            return RedirectToPage("/Index");
        }

        var read = await BrokerDirectory.ReadAsync(async () =>
            await new BrokerClient(directory.ClientFor(project))
                .ExportAsync(Id, HttpContext.RequestAborted).ConfigureAwait(false))
            .ConfigureAwait(false);

        if (read.Value is not { } export)
        {
            return Unavailable(read.Problem);
        }

        return File(TextExport(Id, Project, export, times), "text/plain; charset=utf-8", $"{Id}.txt");
    }

    /// <summary>The text file Export TXT downloads.</summary>
    /// <param name="id">The conversation.</param>
    /// <param name="project">The project it was read from.</param>
    /// <param name="export">What the broker exported.</param>
    /// <param name="times"><c>utc</c> for UTC, and anything else for the reader's own time.</param>
    /// <returns>The file's bytes.</returns>
    /// <remarks>
    /// The whole export, as <see cref="RawExport"/> writes it: a destroyed conversation's file says it was destroyed
    /// rather than reading as one that never had a message, and an item's names the item (SPEC.md §10.2).
    /// </remarks>
    public static byte[] TextExport(string id, string? project, ConversationExport export, string? times = null) =>
        System.Text.Encoding.UTF8.GetBytes(Transcript.Write(
            id, project, export, string.Equals(times, "utc", StringComparison.Ordinal) ? PersonClock.Here.InUtc() : PersonClock.Here));

    /// <summary>The messages as the operator surface returned them, for machine use.</summary>
    /// <returns>A file the operator can take away.</returns>
    /// <remarks>
    /// Refuses on an unreadable project for the same reason as the transcript, and it matters
    /// more here: this one is what something else parses, and empty arrays are a valid answer
    /// meaning the conversation had no messages.
    /// </remarks>
    public async Task<IActionResult> OnGetRawAsync()
    {
        var project = directory.Find(Project);

        if (project is null || string.IsNullOrWhiteSpace(Id))
        {
            return RedirectToPage("/Index");
        }

        var read = await BrokerDirectory.ReadAsync(async () =>
            await new BrokerClient(directory.ClientFor(project))
                .ExportAsync(Id, HttpContext.RequestAborted).ConfigureAwait(false))
            .ConfigureAwait(false);

        if (read.Value is not { } export)
        {
            return Unavailable(read.Problem);
        }

        // A file and not a page: a JSON body answered to a link replaced the console in the tab, with no way back.
        return File(RawExport(Id, export), "application/json", $"{Id}.json");
    }

    /// <summary>The JSON file the Export JSON link downloads.</summary>
    /// <param name="id">The conversation.</param>
    /// <param name="export">What the broker exported.</param>
    /// <returns>The file's bytes.</returns>
    /// <remarks>
    /// Everything SPEC.md §10.2 says export returns, not only the messages and exchanges. For a destroyed
    /// conversation those are two empty arrays, which is the answer a store that lost something would give;
    /// the destroyed record is what tells the two apart, so leaving it out made the file say the wrong thing.
    /// </remarks>
    public static byte[] RawExport(string id, ConversationExport export) =>
        System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            new
            {
                conversation = id,
                messages = export.Messages,
                exchanges = export.Exchanges,
                parent = export.Links?.Parent,
                parentBy = export.Links?.How?.ToString(),
                children = export.Links?.Children ?? [],
                moves = export.Moves ?? [],
                settledElsewhere = export.SettledElsewhere ?? [],
                wroteElsewhere = (export.WroteElsewhere ?? []).Select(w => new
                {
                    message = w.Message,
                    afterMessage = w.AfterMessage,
                    from = w.From.Value,
                    to = w.To.Value,
                    conversation = w.Conversation,
                }).ToArray(),
                destroyed = export.Destroyed is { } gone
                    ? new
                    {
                        id = gone.Id,
                        destroyedUtc = gone.DestroyedUtc,
                        messages = gone.Messages,
                        participants = gone.Participants.Select(p => p.Value).ToArray()
                    }
                    : null,
                item = export.Item
            },
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
            {
                WriteIndented = true
            });

    /// <summary>Keys exchange snapshots by their identifier, tolerating a repeated one.</summary>
    /// <param name="exchanges">What the export returned.</param>
    /// <returns>One snapshot per identifier.</returns>
    /// <remarks>
    /// <c>ToDictionary</c> throws on a duplicate key, and the throw would be outside what
    /// <see cref="BrokerDirectory.ReadAsync{T}"/> contains — so a broker that returned the same
    /// exchange twice would not produce a page saying so, it would produce no page at all. That
    /// is a broker defect either way; the difference is whether the operator can see it or is
    /// looking at a blank error while the deployment it describes carries on.
    /// </remarks>
    private static IReadOnlyDictionary<long, ExchangeSnapshot> Snapshots(
        IReadOnlyList<ExchangeSnapshot> exchanges)
    {
        var keyed = new Dictionary<long, ExchangeSnapshot>();

        foreach (var exchange in exchanges)
        {
            keyed[exchange.ExchangeId] = exchange;
        }

        return keyed;
    }

    /// <summary>Sends the operator's words to the agents they picked.</summary>
    /// <returns>The page, reporting what became of each.</returns>
    /// <remarks>
    /// <para>
    /// One Request per agent, because a refusal is per agent: a pair at its cap, or a close that would make a cycle,
    /// says nothing about the others, and a single "sent" would hide the case the person needs to see. It is always
    /// the person's voice: the message is in the conversation like any other, attributed to the seat, and every §7
    /// refusal applies to it unchanged.
    /// </para>
    /// </remarks>
    public async Task<IActionResult> OnPostAsync()
    {
        var project = directory.Find(Project);

        if (project is null || string.IsNullOrWhiteSpace(Id))
        {
            return RedirectToPage("/Index");
        }

        // **The page this returns ticks what the person sent to**, never what an address names: `With=` in one a post was
        // sent to would otherwise tick an agent the person had not chosen.
        With = [.. Targets];

        // **Everybody, resolved here rather than by checking boxes in a browser.** The alternative
        // is script that ticks them, which would make the one composer that sends to several
        // agents stop working without script.
        //
        // It is read after the page is loaded because the roster it expands to has to be the one
        // the server holds now, not the one the form was rendered from: a participant who joined
        // between the render and the post is in this conversation, and "everybody" that quietly
        // meant "everybody a minute ago" is the kind of thing nobody notices until it matters.
        if (Everyone)
        {
            await OnGetAsync().ConfigureAwait(false);

            Targets = [.. Participants.Select(who => who.Value)];
        }

        var hasFiles = Attachments.Count > 0 || Attached.Count > 0;

        // Done alone may go with no words, as in the Inbox (SeatVoice.MayGoWithoutWords); everything else needs some.
        var doneWithoutWords = ReplyTo is not null && Outcome == SeatVoice.MayGoWithoutWords;

        if ((ReplyTo is null && Targets.Count == 0) || (string.IsNullOrWhiteSpace(Says) && !hasFiles && !doneWithoutWords))
        {
            SendProblem = ReplyTo is null && Targets.Count == 0
                ? "Nobody was picked, so nothing was sent."
                : "Nothing was written, so nothing was sent.";

            await OnGetAsync().ConfigureAwait(false);

            return Page();
        }

        var token = HttpContext.RequestAborted;
        var sent = new List<(string, string)>();

        // **Always the person's voice.** The broker provides the seat and this takes it; when it
        // cannot be taken, nothing is sent and the reason is said.
        var seated = await PersonSeats.EnsureAsync(seats, directory, project, token).ConfigureAwait(false);

        if (seated.Hold is not { } hold)
        {
            SendProblem = $"Nothing was sent: {seated.Problem}";

            await OnGetAsync().ConfigureAwait(false);

            return Page();
        }

        // **Placed before anything is sent**, so a message never names a file that is not there. The one exception is a
        // conversation that does not exist yet: the person places only into one that does, so its first words start it
        // and the files follow in a second message.
        var broker = new BrokerClient(directory.ClientFor(project));
        var placing = await PlaceAttachmentsAsync(broker, Id, token).ConfigureAwait(false);

        if (placing.Problem is { } placeProblem)
        {
            SendProblem = placeProblem;

            await OnGetAsync().ConfigureAwait(false);

            return Page();
        }

        var words = Attaching.Message(Says, Attached);
        var followWithFiles = placing.ConversationNotStarted;

        if (followWithFiles)
        {
            words = string.IsNullOrWhiteSpace(Says) ? Attaching.FilesFollow : Says;
        }

        // **A reply the person chose to give to a question**, on that exchange, so it answers the question rather than
        // standing beside it as a new Request that leaves the question open. The broker checks the exchange is theirs to
        // answer.
        if (ReplyTo is { } exchange)
        {
            var speaking = new SeatVoice(directory.AgentsFor(project), hold.Seat);

            var answered = string.IsNullOrEmpty(Outcome)
                ? await speaking.ClarifyAsync(hold, exchange, words, token).ConfigureAwait(false)
                : await speaking.ResultAsync(hold, exchange, [(PayloadShape.WholeRequest, words, Outcome)], token)
                    .ConfigureAwait(false);

            Sent = [("Reply", answered.Says)];
            // The flag, not the words: a Result that went says "Sent, and…", which Tell's match on "Sent." reads as refused.
            notices.Add(project.Name.Value, Id, "Reply", answered.Says, answered.Closed);

            // Refused, the words and what they answer stay, so that fixing them does not turn them into a new Request.
            if (answered.Closed)
            {
                Says = null;
                Attached = [];
                ReplyTo = null;
                Outcome = null;
            }

            await OnGetAsync().ConfigureAwait(false);

            return Page();
        }

        // The person is never one of their own recipients. "Everyone in this conversation" includes the seat that is
        // sending, and the broker rightly refuses a request to oneself, which read as a failure and kept the words in the box.
        var others = Targets.Where(target => !string.Equals(target, hold.Seat.Name.Value, StringComparison.Ordinal)).ToList();

        if (others.Count == 0)
        {
            SendProblem = "Nobody was picked, so nothing was sent.";

            await OnGetAsync().ConfigureAwait(false);

            return Page();
        }

        Targets = others;

        var voice = new SeatVoice(directory.AgentsFor(project), hold.Seat);

        // Sent as written. An item's words reach the agent because they were in the box when its conversation opened,
        // where the person could change them, never as text added here that the person cannot see or shorten.
        var said = words;

        foreach (var target in Targets)
        {
            if (!AgentName.TryCreate(target, out var agent))
            {
                sent.Add((target, "That is not a name an agent can have."));
                continue;
            }

            sent.Add((target, await voice
                .RequestAsync(agent, said, Id, token)
                .ConfigureAwait(false)));
        }

        Sent = sent;

        foreach (var (who, outcome) in sent)
        {
            Tell(project.Name.Value, who, outcome);
        }

        // Cleared once it has gone to everybody. When any was refused the words stay, so they can be fixed or sent again
        // without being typed twice.
        if (sent.All(result => result.Item2.StartsWith("Sent.", StringComparison.Ordinal)))
        {
            Says = null;

            if (!followWithFiles)
            {
                Attached = [];
            }
        }

        var reached = sent
            .Where(result => result.Item2.StartsWith("Sent.", StringComparison.Ordinal))
            .Select(result => result.Item1)
            .ToList();

        // **Nobody took the words, so the files were never placed**: in a conversation not started yet they follow the
        // first words, and a browser cannot fill a file field again. Said, so a retry is not the words alone (review,
        // lens 1 round 22).
        if (followWithFiles && reached.Count == 0 && Attachments.Count > 0)
        {
            SendProblem = "Nobody took your words, so the files you attached were not placed. Attach them again when you send.";
        }

        if (followWithFiles && reached.Count > 0)
        {
            await SendFilesAfterTheFirstWordsAsync(broker, voice, reached, reached.Count == sent.Count, token).ConfigureAwait(false);
        }

        await OnGetAsync().ConfigureAwait(false);

        return Page();
    }

    private Task<(string? Problem, bool ConversationNotStarted)> PlaceAttachmentsAsync(
        BrokerClient broker, string conversation, CancellationToken token) =>
        ComposerFiles.PlaceAsync(broker, conversation, Attachments, Attached, token);

    private async Task SendFilesAfterTheFirstWordsAsync(
        BrokerClient broker, SeatVoice voice, List<string> reached, bool everybody, CancellationToken token)
    {
        var named = await ComposerFiles
            .PlaceAndNameAsync(
                broker, voice, Id!, Attachments, Attached,
                ComposerFiles.AgentsNamed(reached), token)
            .ConfigureAwait(false);

        if (named.Problem is { } problem)
        {
            SendProblem = $"Your words went, and the files did not. {problem}";
            return;
        }

        var refused = named.Told.Any(t => !t.Sent);

        if (refused)
        {
            SendProblem = "Your words went, and the message naming the files did not reach everybody. Press Send to try again.";
            return;
        }

        // Kept while anybody the words were meant for has not had them: a retry sends the words again to those, and they
        // need the files named with them. Cleared here, the retry gave them the words alone (review, lens 1 round 21).
        if (everybody)
        {
            Attached = [];
        }
    }

    /// <summary>Keeps what the broker answered, for the bell.</summary>
    /// <param name="project">The project.</param>
    /// <param name="who">Who it is about.</param>
    /// <param name="outcome">What the broker said.</param>
    private void Tell(string project, string who, string outcome) =>
        notices.Add(project, Id, who, outcome, outcome.StartsWith("Sent.", StringComparison.Ordinal));

    /// <summary>Says the project could not be read, rather than producing an empty export.</summary>
    /// <param name="problem">What the read reported.</param>
    /// <returns>A refusal carrying the reason.</returns>
    private ObjectResult Unavailable(string? problem) =>
        new(problem ?? "This project's broker did not answer.")
        {
            StatusCode = StatusCodes.Status503ServiceUnavailable
        };

    /// <summary>Reads the conversation.</summary>
    /// <returns>The page, or a redirect when the project is not one this machine knows.</returns>
    public async Task<IActionResult> OnGetAsync()
    {
        var project = directory.Find(Project);

        if (project is null || string.IsNullOrWhiteSpace(Id))
        {
            return RedirectToPage("/Index");
        }

        // The frame has already taken the seat on this render (PersonSeats); this looks it up for the composer.
        Seat = seats.Held(project.Name.Value);

        await ReadAsync(project, Id).ConfigureAwait(false);
        await ReadItemTitleAsync(project).ConfigureAwait(false);

        // **An item not yet started opens with its words in the box** (SPEC.md §5.7), as the terminal does, for the person
        // to change and send. Only while the broker says the item has not started, the read was clean, and the box holds
        // nothing the person typed: words a refused send kept are theirs and stay. Only when the page is opened, never
        // after a send, so a box the person emptied is not filled again behind them.
        if (HttpMethods.IsGet(Request.Method) && Says is null && Problem is null && Destroyed is null && _itemNotStarted
            && Item is { Removed: false })
        {
            Says = ItemTitle;

            // **The item's own agent is ticked, and no other**, whatever a link asks, as in the terminal. A link an agent
            // wrote in a message is live on this page, and `With=` naming another agent would hand that agent the item's
            // words on one press of Send. Ticking nobody instead would let the page's own default choose.
            With = ItemAgent is { } agent && !PersonSeat.Is(agent) ? [agent.Value] : [];
        }
        else if (HttpMethods.IsGet(Request.Method) && With.Count == 0 && !Request.Query.ContainsKey(nameof(With)) && Says is null
            && Problem is null && Destroyed is null && Item is null && Messages.Count > 0)
        {
            // **A conversation with one agent in it ticks that agent**, so an answer back does not start by finding who to
            // pick: a spin-off, or any conversation with one other party, is a conversation with them. Only when it is
            // unambiguous (two or more agents tick nobody) and only as a start the person can untick; nothing is addressed
            // until Send, and a link's own `with` or what the person ticked before is left as it was.
            var others = Participants.Where(who => !PersonSeat.Is(who)).ToList();

            if (others.Count == 1)
            {
                With = [others[0].Value];
            }
        }

        return Page();
    }

    /// <summary>The broker's record that this conversation is a roadmap item's, or <see langword="null"/>.</summary>
    /// <remarks>
    /// From the reservation the export carries, never from the conversation's name or a message (SPEC.md §5.7), so an
    /// agent cannot make a conversation look like an item's. A removed item's conversation keeps it, marked removed.
    /// </remarks>
    public RoadmapItemRef? Item { get; private set; }

    /// <summary>The words of the roadmap item this conversation is the work on, or <see langword="null"/>.</summary>
    /// <remarks>So a person who is inside <c>rm1-3</c> is told what rm1-3 is.</remarks>
    public string? ItemTitle { get; private set; }

    /// <summary>The title of the roadmap that item is in, or <see langword="null"/>.</summary>
    public string? RoadmapTitle { get; private set; }

    /// <summary>Where the roadmap this conversation's item belongs to is, opened on that item; null for an ordinary one.</summary>
    /// <remarks>Null for a removed item's conversation too, which belongs to no item (SPEC.md §5.7), as in the terminal.</remarks>
    public string? RoadmapPath => Item is { Removed: false } item
        ? string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"/Roadmaps/Roadmap?project={Uri.EscapeDataString(Project ?? string.Empty)}&id={item.RoadmapId}&item={item.ItemNumber}#item-{item.ItemNumber}")
        : null;

    /// <summary>Reads the words of the item this conversation's reservation names.</summary>
    /// <param name="project">The project.</param>
    /// <returns>When it has been looked for. A broker that cannot answer leaves the words out and costs nothing else.</returns>
    /// <remarks>Read after <see cref="ReadAsync"/>, whose export says whether the conversation is an item's at all.</remarks>
    private async Task ReadItemTitleAsync(ProjectSettings project)
    {
        if (Item is not { } item)
        {
            return;
        }

        RoadmapTitle = item.Title;

        var broker = new BrokerClient(directory.ClientFor(project));

        var found = await BrokerDirectory.ReadAsync(async () =>
            await broker.RoadmapAsync(item.RoadmapId, HttpContext.RequestAborted).ConfigureAwait(false)).ConfigureAwait(false);

        var reserved = found.Value?.Items.FirstOrDefault(i => i.Number == item.ItemNumber);

        ItemTitle = reserved?.Text;
        ItemAgent = reserved?.IntendedAgent;
        _itemNotStarted = reserved is { Facts: { ConversationExists: false } };
    }

    // **Started is the broker's fact about the item, never this page's messages**, as in the terminal: retention removes
    // a finished conversation's messages and keeps its exchanges, so counting messages would offer done work as a new
    // start, one press of Send from being asked again. A roadmap read that failed says nothing, so nothing is filled.
    private bool _itemNotStarted;

    /// <summary>The agent the roadmap item this conversation is the work on is for, or <see langword="null"/>.</summary>
    public AgentName? ItemAgent { get; private set; }

    /// <summary>Reads the conversation and its participants' standing, for the page or for a follow.</summary>
    /// <param name="project">The project it belongs to.</param>
    /// <param name="id">The conversation.</param>
    /// <returns>When it has been read.</returns>
    private async Task ReadAsync(ProjectSettings project, string id)
    {
        var read = await BrokerDirectory.ReadAsync(async () =>
            await new BrokerClient(directory.ClientFor(project))
                .ExportAsync(id, HttpContext.RequestAborted).ConfigureAwait(false))
            .ConfigureAwait(false);

        Messages = read.Value?.Messages ?? [];
        Destroyed = read.Value?.Destroyed;
        Item = read.Value?.Item;
        Links = read.Value?.Links ?? ConversationLinks.None;
        Moves = read.Value?.Moves ?? [];
        SettledAcross = read.Value?.SettledElsewhere ?? [];
        WroteAcross = read.Value?.WroteElsewhere ?? [];
        Reads = read.Value?.Reads ?? [];
        Participants = Visibility.Participants(Messages);
        Exchanges = Snapshots(read.Value?.Exchanges ?? []);
        // Drawn from what was just read: Close reads the conversation once to check and again to show what it did.
        _whole = null;
        _threads = null;
        _turns = null;
        _entries = null;
        _workedOn = null;
        _endings = null;
        _sharedRoles = null;
        Problem = read.Problem;

        // A second read, contained separately: the transcript is the page, and a registry that
        // did not answer must cost the roster's status column rather than the conversation.
        if (read.Value is not null)
        {
            var roll = await BrokerDirectory.ReadAsync(async () =>
                await new BrokerClient(directory.ClientFor(project))
                    .RegistryAsync(HttpContext.RequestAborted).ConfigureAwait(false))
                .ConfigureAwait(false);

            var known = new Dictionary<string, AgentRecord>(StringComparer.Ordinal);

            foreach (var agent in roll.Value ?? [])
            {
                known[agent.Name.Value] = agent;
            }

            Roll = known;
            AgentsProblem = roll.Problem;

            // Contained like the registry: files that could not be read cost their place in the transcript, never the
            // conversation.
            var placed = await BrokerDirectory.ReadAsync(
                () => Placements.EveryAsync(new BrokerClient(directory.ClientFor(project)), id, HttpContext.RequestAborted))
                .ConfigureAwait(false);

            Files = read.Value.Destroyed is null ? placed.Value ?? [] : [];

            // Read here, the follow's path too, so a preview that was not read on one draw appears on the next.
            Tiles = await TextGlimpses.ForPageAsync(HttpContext, directory, project, id, Files, Url).ConfigureAwait(false);

            NotInIt = Parley.Client.Rendering.RoomRoster.NotInIt(roll.Value, Participants, PersonSeat.On(project.Name));

            // **What each participant is doing, from the same derivation as the terminal's room**:
            // working only while a turn runs, stopped with what it was refused, waiting on somebody. Read here, which is
            // the follow's path too, so it refreshes with the transcript rather than staying as it was at page load.
            var waiting = await BrokerDirectory.ReadAsync(async () =>
                await new BrokerClient(directory.ClientFor(project))
                    .WaitingAsync(HttpContext.RequestAborted).ConfigureAwait(false))
                .ConfigureAwait(false);

            // A turn another project asked for is reported there alone, so the others are asked before the page shows an
            // agent doing nothing (exchange #225).
            var edges = waiting.Value ?? [];
            var me = PersonSeat.On(project.Name);
            var everywhere = roll.Value is { } rolled && NotWorkingHere.Possible(read.Value, edges, me, rolled)
                ? await TurnsElsewhere.ReadAsync(directory, project, rolled, HttpContext.RequestAborted).ConfigureAwait(false)
                : null;
            var rows = everywhere?.Rows ?? (roll.Value is { } own
                ? await TurnsElsewhere.AddAsync(directory, project, own, HttpContext.RequestAborted).ConfigureAwait(false)
                : null);

            // A stop is kept in every project the agent is in, so this project's rows say it.
            StoppedHere = Destroyed is not null ? [] :
            [
                .. AgentEverywhere.Of((rows ?? []).Where(row => Participants.Contains(row.Name)).Select(row => new AgentIn(project.Name.Value, row)))
                    .Where(agent => agent.AtRest),
            ];
            ParticipantActivity = Activities.Of(read.Value, edges, rows);
            NotWorkingNow = everywhere is null
                ? []
                : [.. NotWorkingHere.Of(read.Value, edges, me, project.Name.Value, everywhere, DateTimeOffset.UtcNow).Select(who =>
                {
                    if (who.Reason == RestReason.Memory)
                    {
                        starts.Waits(who.Key);

                        return new RestingHere(who, ShortName(who.Agent), null, null);
                    }

                    // One that may be working says neither that its start is under way nor that it did not work.
                    var (starting, failed, ended) = who.Reason == RestReason.Unsure ? (null, null, null) : starts.Of(who.Key, who.LastTurn);

                    return new RestingHere(who, ShortName(who.Agent), starting, failed, ended);
                })];
            Work = WorkHere.Of(id, read.Value, edges, ParticipantActivity, [.. NotWorkingNow.Select(rest => rest.Who)], rows);
            Stopped = StoppedWork.Of(read.Value, Work, rows);
            Finished = StoppedWork.IsFinished(read.Value, Work, rows) ? StoppedWork.Finished : null;
            Tags = StateTags.Of(
                [.. AtWork.Select(entry => entry.Agent)],
                edges.Any(edge => edge.WaitedOn == me && IsOpen(edge.ExchangeId)),
                read.Value.Exchanges.Any(exchange => exchange.State == ExchangeState.Open),
                Participants);

            bool IsOpen(long exchange) => Exchanges.TryGetValue(exchange, out var held) && held.State == ExchangeState.Open;
            WaitingOnYou = Parley.Client.Seating.WaitingOnYou.From(
                read.Value, waiting.Value ?? [], PersonSeat.On(project.Name));
            Waiting = WaitingHere.Of(read.Value, WaitingOnYou, project.Name.Value, id, PersonSeat.On(project.Name));
        }
        AsOf = DateTimeOffset.Now;
    }
}
