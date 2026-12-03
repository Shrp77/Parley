using Parley.Client;
using Parley.Core;
using Parley.Setup;
using Terminal.Gui.App;

namespace Parley.Terminal;

/// <summary>
/// Withdrawing an agent from a project: retiring it, which comes back, or purging it, which does
/// not.
/// </summary>
/// <remarks>
/// <para>
/// <b>The one file on this surface that may call the operator's destructive operations</b>, and
/// <c>SurfaceTests</c> holds them here. That is what makes "behind a description" a property of the
/// code rather than a habit: a second path to <c>PurgeAsync</c> fails the build.
/// </para>
/// <para>
/// The rule they are admitted under is the one destroying a project was admitted under, and it is
/// the owner's: what the surface rule asks for is a description first and a deliberate act, and a
/// typed name is a deliberate act. So the order is fixed — describe, choose with keeping first,
/// accept the consequence when there is one, type the name, then the operation, then this machine's
/// inclusion of it in the project.
/// </para>
/// <para>
/// <b>The inclusion is taken out after the broker has answered, never before</b>, and no file in the
/// repository is touched (<see cref="AgentWithdrawal"/>). A refused or failed operation leaves this
/// machine's Agents registry exactly as it was, so somebody who sees "not registered" has changed nothing.
/// </para>
/// <para>
/// <c>ForceConclude</c> and <c>Prune</c> each live in one file of their own, carrying their door. Admitting
/// another destructive operation is a decision to argue first, not a call to add.
/// </para>
/// </remarks>
internal static class Withdrawing
{
    /// <summary>What the first dialog is called.</summary>
    internal const string Title = "Remove this agent";

    /// <summary>Keeping it, which is what Enter does.</summary>
    internal const string Keep = "Keep it";

    /// <summary>Retiring it, which can be undone.</summary>
    /// <remarks>
    /// Both labels say "this project only" because a person reads "remove" as "remove from Parley". Each project is its
    /// own store, so the same repository in another project is another agent, and neither act reaches it.
    /// </remarks>
    internal const string Retire = "Retire it (this project only; its record stays; can be undone)";

    /// <summary>Purging it, which cannot.</summary>
    internal const string Purge = "Purge it (this project only; deletes its record and its peers' halves; permanent)";

    /// <summary>What is offered, in the order it is offered.</summary>
    internal static readonly IReadOnlyList<string> Choices = [Keep, Retire, Purge];

    /// <summary>What the dialog reinstating an agent is called.</summary>
    internal const string ReinstateTitle = "Reinstate this agent";

    /// <summary>What is said when nothing was done.</summary>
    internal const string Kept = AgentWithdrawal.Kept;

    /// <summary>What is said when the name typed back was not the agent's.</summary>
    internal const string WrongName = AgentWithdrawal.WrongName;

    /// <summary>What is said when a seat is reached by some route that should not have offered it.</summary>
    internal const string NotAnAgent = AgentWithdrawal.NotAnAgent;

    /// <summary>What is said after reinstating.</summary>
    internal const string Reinstated = AgentWithdrawal.Reinstated;

    /// <summary>What purging does, in SPEC.md §14's words for whose parts go, and that the files go with it.</summary>
    internal const string Purging = AgentWithdrawal.Purging;

    /// <summary>What retiring does.</summary>
    internal const string Retiring = AgentWithdrawal.Retiring;

    /// <summary>The agent, as the first dialog describes it.</summary>
    /// <param name="agent">What the registry says, or null when only the catalogue knows it.</param>
    /// <param name="row">The row as the region drew it.</param>
    /// <param name="owed">Every exchange this agent is waited on in.</param>
    /// <returns>What it is, and what it owes right now.</returns>
    /// <remarks>
    /// Both reads exist already: the registry for role, workspace, adapter, status and presence,
    /// and the waiting graph for what it owes. The debt is the part a person cannot get anywhere
    /// else on this screen, and it is what makes the difference between the two choices concrete.
    /// </remarks>
    internal static string Describe(
        AgentRecord? agent, AgentRow row, IReadOnlyList<WaitingEdge> owed)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(owed);

        // The row's values are already neutralised where they enter it; the adapter is read here
        // and is the agent's own string, so it is neutralised here. The ownership line has no bound and can be the
        // agent's own words, so it is shortened: drawn whole, a long one would push the rest off a dialog that cannot scroll.
        var said = $"{row.Name}{Environment.NewLine}"
            + $"  state      {row.State}{Environment.NewLine}"
            + $"  workspace  {row.Workspace}{Environment.NewLine}"
            + $"  owns       {AgentWords.Shortened(row.Owns)}{Environment.NewLine}"
            + $"  adapter    {Safe.Text(agent?.Adapter ?? "not registered")}{Environment.NewLine}";

        return said + "  owes       " + Safe.Text(AgentWithdrawal.Owing(owed));
    }

    /// <summary>What is said when a row has no name the broker could act on.</summary>
    internal const string NoAgentName =
        "That row names no agent the broker holds, so there is nothing to withdraw or bring back. Nothing changed.";

    /// <summary>Whether a row is one this dialog can act on: an agent, never a seat, under a name the broker holds.</summary>
    /// <param name="row">The row.</param>
    /// <returns>True when it is.</returns>
    /// <remarks>
    /// A row listed from this machine's Agents registry alone carries a role with no machine, or an identity where an
    /// entry here cannot be used; neither is a name, and acting on one threw on the work queue (review, round 20, PR #122).
    /// </remarks>
    internal static bool Actionable(AgentRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        return !row.Seat && AgentName.TryCreate(row.Name, out _);
    }

    /// <summary>Why a typed name would not be accepted, or null when it would.</summary>
    /// <param name="row">The agent being withdrawn.</param>
    /// <param name="typed">What is in the field.</param>
    /// <returns>The reason, or null.</returns>
    /// <remarks>
    /// Ordinal and exact, for the reason destroying a project is: trimming would accept a name with
    /// a space on the end, which is a different string from the one somebody was asked to
    /// reproduce, and case-insensitivity would accept an agent that does not exist.
    /// </remarks>
    internal static string? TypedNameProblem(AgentRow row, string typed)
    {
        ArgumentNullException.ThrowIfNull(row);

        return AgentWithdrawal.TypedNameProblem(row.Name, typed);
    }

    /// <summary>
    /// Runs the whole withdrawal, dialog by dialog.
    /// </summary>
    /// <param name="app">The application the dialogs open in.</param>
    /// <param name="client">The operator's client for this project.</param>
    /// <param name="row">The agent as the region drew it.</param>
    /// <param name="agent">What the registry says about it, or null.</param>
    /// <param name="owed">Every exchange it is waited on in.</param>
    /// <param name="project">The project being withdrawn from, or null when none is named.</param>
    /// <param name="registry">This machine's Agents registry, or null when it could not be found.</param>
    /// <param name="queue">Runs the operation, so the caller can wait for it.</param>
    /// <param name="done">Told what to say when it is over.</param>
    /// <param name="coordinates">Whether it is the project's coordinator, which retiring or purging clears (SPEC.md §5.7).</param>
    /// <returns>When the first dialog is open.</returns>
    internal static Task OpenAsync(
        IApplication app,
        BrokerClient client,
        AgentRow row,
        AgentRecord? agent,
        IReadOnlyList<WaitingEdge> owed,
        string? project,
        string? registry,
        Action<Func<CancellationToken, Task>> queue,
        Func<string, Task> done,
        bool coordinates = false)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(owed);
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(done);

        if (row.Seat)
        {
            // Reached by some route that should not have offered it. Refused rather than trusted
            // to be unreachable: research R7 keeps every seat off this action, whoever holds it.
            _ = done(NotAnAgent);

            return Task.CompletedTask;
        }

        if (!Actionable(row))
        {
            _ = done(NoAgentName);

            return Task.CompletedTask;
        }

        // What each choice does first, then the agent: the dialog cannot scroll and cuts its tail.
        var choosing = Prompting.Choose(
            Title,
            Retiring
            + Environment.NewLine + Purging
            + Environment.NewLine + AgentWithdrawal.TheFiles + " " + AgentWithdrawal.ThisProjectOnly(project)
            + (coordinates ? Environment.NewLine + AgentWithdrawal.Coordinating(row.Name) : string.Empty)
            + Environment.NewLine + Environment.NewLine + Describe(agent, row, owed),
            Choices);

        var token = Prompting.Open(app, choosing);

        choosing.Done += (_, chosen) =>
        {
            Prompting.Close(app, token);

            switch (chosen)
            {
                case Retire:
                    Name(app, row, Retire, done, () =>
                        queue(t => RetireAsync(client, row, project, registry, t, done)));
                    break;

                case Purge when owed.Count > 0:
                    Consequence(app, client, row, owed, project, registry, queue, done);
                    break;

                case Purge:
                    Name(app, row, Purge, done, () =>
                        queue(t => PurgeAsync(client, row, project, registry, t, done)));
                    break;

                default:
                    _ = done(Kept);
                    break;
            }
        };

        return Task.CompletedTask;
    }

    /// <summary>Opens the dialog that reinstates a retired agent.</summary>
    /// <param name="app">The application the dialogs open in.</param>
    /// <param name="client">The operator's client for this project.</param>
    /// <param name="row">The agent as the region drew it.</param>
    /// <param name="queue">Runs the operation, so the caller can wait for it.</param>
    /// <param name="done">Told what to say when it is over.</param>
    /// <returns>When the dialog is open.</returns>
    internal static Task OfferReinstate(
        IApplication app,
        BrokerClient client,
        AgentRow row,
        Action<Func<CancellationToken, Task>> queue,
        Func<string, Task> done)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(done);

        if (!Actionable(row))
        {
            _ = done(row.Seat ? NotAnAgent : NoAgentName);

            return Task.CompletedTask;
        }

        Name(app, row, ReinstateTitle, done, () => queue(async t =>
            await done(await AgentWithdrawal.ReinstateAsync(client, AgentName.Create(row.Name), t).ConfigureAwait(false))
                .ConfigureAwait(false)));

        return Task.CompletedTask;
    }

    /// <summary>Names the asker and what they will see, and takes an explicit acceptance.</summary>
    /// <remarks>
    /// The second confirmation, and the reason it exists: retirement's outcome is the kinder
    /// one — those exchanges stay open, flagged as held by a retired agent, for a person to close or
    /// to reinstate it — so somebody
    /// choosing the permanent one should be choosing between them knowingly rather than agreeing to
    /// a sentence about themselves.
    /// </remarks>
    private static void Consequence(
        IApplication app,
        BrokerClient client,
        AgentRow row,
        IReadOnlyList<WaitingEdge> owed,
        string? project,
        string? registry,
        Action<Func<CancellationToken, Task>> queue,
        Func<string, Task> done)
    {
        var accepting = Prompting.Choose(
            Purge,
            AgentWithdrawal.OwedConsequence(row.Name, owed)
            + Environment.NewLine + Environment.NewLine + Purging
            + Environment.NewLine + Retiring,
            [Keep, AgentWithdrawal.AcceptOwed]);

        var token = Prompting.Open(app, accepting);

        accepting.Done += (_, chosen) =>
        {
            Prompting.Close(app, token);

            if (chosen is null || chosen == Keep)
            {
                _ = done(Kept);

                return;
            }

            Name(app, row, Purge, done, () => queue(t => PurgeAsync(client, row, project, registry, t, done)));
        };

    }

    /// <summary>Asks for the agent's name, and goes ahead only if that is what arrives.</summary>
    private static void Name(
        IApplication app, AgentRow row, string title, Func<string, Task> done, Action go)
    {
        var asking = Prompting.Text(
            title,
            AgentWithdrawal.TypeTheName, // "Type the agent's name to go ahead:"
            string.Empty,
            typed => TypedNameProblem(row, typed));

        var token = Prompting.Open(app, asking);

        asking.Done += (_, typed) =>
        {
            Prompting.Close(app, token);

            if (typed is null || TypedNameProblem(row, typed) is not null)
            {
                // Anything but the name keeps it, and says so. An empty field, a near miss and
                // Escape are all "no", and the difference between them is not one a person should
                // have to know.
                _ = done(Kept);

                return;
            }

            go();
        };
    }

    /// <summary>Retires, then takes it out of this project on this machine, as the web console does: both call the one implementation.</summary>
    private static async Task RetireAsync(
        BrokerClient client,
        AgentRow row,
        string? project,
        string? registry,
        CancellationToken cancellationToken,
        Func<string, Task> done) =>
        await done(await AgentWithdrawal
                .RetireAsync(client, AgentName.Create(row.Name), project, registry, cancellationToken)
                .ConfigureAwait(false))
            .ConfigureAwait(false);

    /// <summary>Purges, then takes it out of this project on this machine, as the web console does: both call the one implementation.</summary>
    private static async Task PurgeAsync(
        BrokerClient client,
        AgentRow row,
        string? project,
        string? registry,
        CancellationToken cancellationToken,
        Func<string, Task> done) =>
        await done(await AgentWithdrawal
                .PurgeAsync(client, AgentName.Create(row.Name), project, registry, cancellationToken)
                .ConfigureAwait(false))
            .ConfigureAwait(false);
}
