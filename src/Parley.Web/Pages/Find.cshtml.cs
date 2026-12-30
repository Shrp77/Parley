using Parley.Client;
using Parley.Client.Finding;
using Parley.Core;

namespace Parley.Web.Pages;

/// <summary><i>Find in all projects</i> as a page: every result, and how far back each project was read (feature 084).</summary>
/// <remarks>
/// A GET that changes nothing, with everything asked for in its address, so it works without scripts and can be kept. Only
/// operator reads are used (<see cref="FindReading"/>), so no mail is marked as read by looking for something.
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
public sealed class FindModel(BrokerDirectory directory) : FindAddress(directory)
{
    /// <summary>How long a page whose script can finish it waits for the slowest project before it is drawn.</summary>
    private static readonly TimeSpan Soon = TimeSpan.FromMilliseconds(700);

    /// <summary>What was found, or null when nothing was looked for.</summary>
    public FindResult? Result { get; private set; }

    /// <summary>Looks for what the address says.</summary>
    /// <returns>The page.</returns>
    public async Task OnGetAsync()
    {
        Read();

        if (Query.Empty)
        {
            return;
        }

        // With scripts the page need not wait for a project that is slow: it is drawn with the others, and its script fetches
        // the rest. Without them it waits as long as a project is given.
        using var enough = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
        var late = BrowserClock.Known(HttpContext) ? Task.Delay(Soon, enough.Token) : Task.Delay(Timeout.Infinite, enough.Token);
        var answers = Ask(brief: false, enough.Token, atOnce: true).GetAsyncEnumerator(enough.Token);

        while (true)
        {
            var next = answers.MoveNextAsync().AsTask();

            if (Result is not null && await Task.WhenAny(next, late).ConfigureAwait(false) == late)
            {
                await enough.CancelAsync().ConfigureAwait(false);

                try
                {
                    await next.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Given up here; the page's script asks for the whole again.
                }

                break;
            }

            if (!await next.ConfigureAwait(false))
            {
                break;
            }

            Result = answers.Current;
        }

        await answers.DisposeAsync().ConfigureAwait(false);
        await enough.CancelAsync().ConfigureAwait(false);
    }

    /// <summary>The page's address for a search.</summary>
    /// <param name="query">What is looked for.</param>
    /// <param name="older">Where to go on, or null to begin.</param>
    /// <returns>The address.</returns>
    public static string Address(FindQuery query, string? older = null)
    {
        ArgumentNullException.ThrowIfNull(query);

        return $"/Find?q={Uri.EscapeDataString(query.Text)}"
            + (query.Within is { } within ? $"&in={Uri.EscapeDataString(within)}" : string.Empty)
            + (query.AsWords ? $"&as={AsWords}" : string.Empty)
            + (older is null ? string.Empty : $"&older={Uri.EscapeDataString(older)}");
    }

    /// <summary>The address that looks for a number in the messages, where the number itself was looked for.</summary>
    /// <param name="query">What was looked for: one number.</param>
    /// <returns>The address.</returns>
    public static string InMessages(FindQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"/Find?q={query.Numbers[0].Exchange}")
            + (query.Within is { } within ? $"&in={Uri.EscapeDataString(within)}" : string.Empty)
            + $"&as={AsWords}";
    }

    /// <summary>The address that looks for the same numbers in every project.</summary>
    /// <param name="query">What was looked for.</param>
    /// <returns>The address.</returns>
    public static string InAll(FindQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        var numbers = query.Numbers.Select(number => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"#{number.Exchange}")).Distinct();

        return $"/Find?q={Uri.EscapeDataString(string.Join(' ', numbers))}";
    }

    /// <summary>The address that goes on with the messages that were not read.</summary>
    /// <param name="result">What was found.</param>
    /// <returns>The address.</returns>
    public static string Further(FindResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return Address(result.Query, string.Join(',', result.Unread.Select(one =>
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{one.Project}:{one.Page.NextBefore}"))));
    }

    /// <summary>Where a line leads: the conversation, at the message.</summary>
    /// <param name="hit">The line.</param>
    /// <returns>The address.</returns>
    public static string To(FindHit hit)
    {
        ArgumentNullException.ThrowIfNull(hit);

        return Conversation(hit.Project, hit.Line.ConversationId)
            + (hit.Line.MessageId > 0 ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"#m{hit.Line.MessageId}") : string.Empty);
    }

    /// <summary>A conversation's page.</summary>
    /// <param name="project">Its project.</param>
    /// <param name="conversation">Its name.</param>
    /// <returns>The address.</returns>
    public static string Conversation(string project, string conversation) =>
        $"/Conversations/Detail?project={Uri.EscapeDataString(project)}&id={Uri.EscapeDataString(conversation)}";

    /// <summary>An agent's page.</summary>
    /// <param name="project">Its project.</param>
    /// <param name="agent">The agent.</param>
    /// <returns>The address.</returns>
    public static string Agent(string project, AgentName agent) =>
        $"/Projects/Agent?project={Uri.EscapeDataString(project)}&agent={Uri.EscapeDataString(agent.Value)}";
}
