using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Client;
using Parley.Core;
using Parley.Web.Pages.Shared;

namespace Parley.Web.Pages.Conversations;

/// <summary>
/// Starting one conversation with the agents ticked on All Agents (the owner, exchange #91): pick a project they share and a
/// name, then the conversation page opens with them ticked.
/// </summary>
/// <remarks>
/// <para>
/// <b>Nothing is sent from here, and nothing is posted.</b> The page only finds which projects every ticked agent is in and
/// leads to the conversation page with the agents ticked, as every New conversation does; the person writes and sends
/// there, and may untick anybody first.
/// </para>
/// <para>
/// <b>A conversation lives in one project</b>, so only a project every ticked agent is in is offered. Who is in a project is
/// read from its broker, never taken from the address.
/// </para>
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
public sealed class StartModel(BrokerDirectory directory) : PageModel
{
    /// <summary>The longest one project's broker is waited for, so one that is down delays the page by no more than this.</summary>
    private static readonly TimeSpan BrokerPatience = TimeSpan.FromSeconds(6);

    /// <summary>The names ticked.</summary>
    [BindProperty(SupportsGet = true)]
    public IList<string> Agent { get; set; } = [];

    /// <summary>The agents ticked that are well-formed names, in the order ticked.</summary>
    public IReadOnlyList<AgentName> Names { get; private set; } = [];

    /// <summary>The projects each agent is in, by its name.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> In { get; private set; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>The projects every ticked agent is in, in the machine's order.</summary>
    public IReadOnlyList<string> Shared { get; private set; } = [];

    /// <summary>The projects whose agents could not be read, so what they hold is not known.</summary>
    public IReadOnlyList<string> Unread { get; private set; } = [];

    /// <summary>Why nothing can be offered, when nothing can.</summary>
    public string? Problem { get; private set; }

    /// <summary>What to say when not every agent ticked was taken, or null when all were.</summary>
    public string? Taken { get; private set; }

    /// <summary>Reads who is in each project and offers the ones the agents share.</summary>
    /// <returns>The page.</returns>
    public async Task<IActionResult> OnGetAsync()
    {
        var token = HttpContext.RequestAborted;

        var ticked = TickedAgents.Read(Agent);

        Taken = ticked.Taken;

        // Only agents: a name that is not one, the person's seat and Parley are never in a conversation this starts.
        Names =
        [
            .. ticked.Names
                .Select(name => AgentName.TryCreate(name, out var agent) ? agent : (AgentName?)null)
                .OfType<AgentName>()
                .Where(agent => !PersonSeat.Is(agent) && !Facilitation.Is(agent))
        ];

        if (Names.Count == 0)
        {
            Problem = TickedAgents.NoneTicked;

            return Page();
        }

        var projects = directory.Read().Projects;

        var reads = await Task.WhenAll(projects.Select(async project =>
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(BrokerPatience);

            try
            {
                var read = await BrokerDirectory.ReadAsync(async () =>
                    await new BrokerClient(directory.ClientFor(project)).RegistryAsync(limit.Token).ConfigureAwait(false))
                    .ConfigureAwait(false);

                return (Project: project.Name.Value, Agents: read.Value);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                return (Project: project.Name.Value, Agents: (IReadOnlyList<AgentRecord>?)null);
            }
        })).ConfigureAwait(false);

        Unread = [.. reads.Where(read => read.Agents is null).Select(read => read.Project)];

        // In a project means listed there and not retired: a retired agent cannot be asked.
        var active = reads
            .Where(read => read.Agents is not null)
            .Select(read => (read.Project, Names: read.Agents!
                .Where(agent => agent.Status == AgentStatus.Active)
                .Select(agent => agent.Name.Value)
                .ToHashSet(StringComparer.Ordinal)))
            .ToList();

        In = Names.ToDictionary(
            name => name.Value,
            name => (IReadOnlyList<string>)[.. active.Where(read => read.Names.Contains(name.Value)).Select(read => read.Project)],
            StringComparer.Ordinal);

        Shared = [.. active.Where(read => Names.All(name => read.Names.Contains(name.Value))).Select(read => read.Project)];

        return Page();
    }
}
