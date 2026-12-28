using System.Globalization;
using Parley.Configuration;
using Parley.Core;

namespace Parley.Setup;

/// <summary>Puts an enrolled agent's setup right by the agent's name, and gets it working again (feature 065).</summary>
/// <param name="registry">This machine's Agents registry, which knows each agent's folder, so nobody types one.</param>
/// <param name="registryPath">Where that registry is.</param>
/// <param name="manifestPath">The machine's root, or null.</param>
/// <param name="userSettings">The person's own client settings file, or null.</param>
/// <param name="clientState">The person's <c>~/.claude.json</c>, or null.</param>
/// <param name="start">Starts the agents named, once their setup is right, and says which were not started.</param>
/// <param name="output">Where to report.</param>
/// <param name="error">Where to report what was not done.</param>
/// <remarks>
/// <b>It needs no broker to repair.</b> An agent whose setup is wrong attaches to none, so nothing a broker knows would help,
/// and the list is this machine's registry rather than the projects' rows.
/// </remarks>
public sealed class RepairCommand(
    NodeCatalogue registry,
    string registryPath,
    string? manifestPath,
    string? userSettings,
    string? clientState,
    Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<string>>> start,
    TextWriter output,
    TextWriter error)
{
    /// <summary>How the command is typed.</summary>
    public const string Grammar = "parley repair [<agent>...]";

    private const int Usage = 64;          // EX_USAGE
    private const int Unavailable = 69;    // EX_UNAVAILABLE

    /// <summary>Does what the command line asked.</summary>
    /// <param name="arguments">The agents named, or none to be shown the list.</param>
    /// <param name="answers">Where the person's choice is read from, or null when nobody is at a keyboard.</param>
    /// <param name="launchedByParley">Whether this runs inside an agent a node started.</param>
    /// <param name="cancellationToken">Stops the work between agents.</param>
    /// <returns>The exit code: 0 done, 64 not understood, 69 when an agent was not repaired or not started.</returns>
    public async Task<int> RunAsync(
        IReadOnlyList<string> arguments, TextReader? answers, bool launchedByParley, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        if (launchedByParley)
        {
            await error.WriteLineAsync(
                "This is an agent Parley started. Only the person can repair an agent's setup, from a window of their own.").ConfigureAwait(false);

            return Unavailable;
        }

        var agents = registry.Identities
            .Where(identity => registry.NameOf(identity) is not null)
            .OrderBy(identity => registry.NameOf(identity), StringComparer.Ordinal)
            .ToList();

        // Left out of the list, and said: otherwise the person is told there is no such agent.
        foreach (var unusable in registry.Announceable(null).Unread)
        {
            await error.WriteLineAsync(
                $"{Quoting.Flat(unusable.Workspace ?? unusable.Identity.ToString())} is left out: this machine's Agents registry cannot "
                + $"use its entry. {Quoting.Flat(unusable.Problem)}").ConfigureAwait(false);
        }

        if (agents.Count == 0)
        {
            await error.WriteLineAsync(
                "No agent is enrolled on this machine. 'parley enroll <folder>' enrols one.").ConfigureAwait(false);

            return Unavailable;
        }

        // A list typed with commas, as PowerShell's own lists are, names the same agents.
        var named = Names(arguments);

        if (named.Count == 0)
        {
            await ListAsync(agents).ConfigureAwait(false);

            if (answers is null)
            {
                await error.WriteLineAsync($"Name the agent to repair: {Grammar}").ConfigureAwait(false);

                return Usage;
            }

            await output.WriteAsync("Which one? Type its number or its name, or press Enter to leave: ").ConfigureAwait(false);

            named = Names([await answers.ReadLineAsync(cancellationToken).ConfigureAwait(false) ?? string.Empty]);

            if (named.Count == 0)
            {
                await output.WriteLineAsync("Nothing was changed.").ConfigureAwait(false);

                return 0;
            }

            // Only here, where the numbers were just shown.
            named = [.. named.Select(each =>
                int.TryParse(each, NumberStyles.None, CultureInfo.InvariantCulture, out var at) && at >= 1 && at <= agents.Count
                    ? registry.NameOf(agents[at - 1])!
                    : each)];
        }

        var chosen = new List<AgentIdentity>();

        // Every name is resolved before anything is written, so a misspelt second name does not leave the first one done.
        foreach (var name in named)
        {
            var found = agents.Where(identity => IsCalled(identity, name)).ToList();

            if (found is not [var only])
            {
                await error.WriteLineAsync(
                    AgentName.TryCreate(name, out var whole)
                        && !string.Equals(whole.Machine, NodeCatalogue.Machine, StringComparison.OrdinalIgnoreCase)
                        ? $"{Quoting.Flat(name)} is on another machine, so nothing was done. Run this there."
                        : $"No agent on this machine is called '{Quoting.Flat(name)}', so nothing was done. `parley repair` lists them.")
                    .ConfigureAwait(false);

                return Unavailable;
            }

            chosen.Add(only);
        }

        var all = true;
        var repaired = new List<string>();

        foreach (var identity in chosen.Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();

            var did = await RepairAsync(identity, cancellationToken).ConfigureAwait(false);

            all &= did is not Outcome.NotRepaired;

            if (did is Outcome.Start)
            {
                repaired.Add(registry.NameOf(identity)!);
            }
        }

        if (repaired.Count > 0)
        {
            foreach (var name in await start(repaired, cancellationToken).ConfigureAwait(false))
            {
                all = false;
                await error.WriteLineAsync(
                    $"{name}: its setup is repaired, but it was not started. Start it with: parley agents start {name}").ConfigureAwait(false);
            }
        }

        return all ? 0 : Unavailable;
    }

    private static List<string> Names(IReadOnlyList<string> typed) =>
    [
        .. typed
            .SelectMany(each => each.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.Ordinal),
    ];

    private bool IsCalled(AgentIdentity identity, string name) =>
        registry.NameOf(identity) is { } role
        && (string.Equals(role, name, StringComparison.Ordinal)
            || (AgentName.TryCreate(name, out var whole)
                && string.Equals(whole.Role, role, StringComparison.Ordinal)
                && string.Equals(whole.Machine, NodeCatalogue.Machine, StringComparison.OrdinalIgnoreCase)));

    private async Task ListAsync(List<AgentIdentity> agents)
    {
        var width = agents.Max(identity => registry.NameOf(identity)!.Length);
        var digits = agents.Count.ToString(CultureInfo.InvariantCulture).Length;

        for (var at = 0; at < agents.Count; at++)
        {
            var check = Move.CheckSetup(agents[at], registry, userSettings, clientState);

            await output.WriteLineAsync(
                $"{(at + 1).ToString(CultureInfo.InvariantCulture).PadLeft(digits)}  "
                + $"{registry.NameOf(agents[at])!.PadRight(width)}  "
                + (check.Wrong is not { } wrong ? "ok" : check.Text is null ? $"needs you: {wrong}" : $"needs repair: {wrong}")).ConfigureAwait(false);
        }

        await output.WriteLineAsync().ConfigureAwait(false);
    }

    /// <summary>Repairs one agent.</summary>
    private async Task<Outcome> RepairAsync(AgentIdentity identity, CancellationToken cancellationToken)
    {
        var name = registry.NameOf(identity)!;
        SetupCheck check;
        IReadOnlyList<string> approvals;

        try
        {
            (check, approvals) = await Move.RepairAsync(
                identity, registry, registryPath, manifestPath, userSettings, clientState, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            await error.WriteLineAsync($"{name}: it was not repaired. {Quoting.Flat(failed.Message)}").ConfigureAwait(false);

            return Outcome.NotRepaired;
        }

        if (check.Wrong is not { } wrong)
        {
            await output.WriteLineAsync($"{name}: its setup is right, so nothing was changed. `parley agents` says what it is doing.")
                .ConfigureAwait(false);

            return Outcome.Nothing;
        }

        if (check.Text is null)
        {
            await error.WriteLineAsync($"{name}: {wrong}. {check.Do}").ConfigureAwait(false);

            return Outcome.NotRepaired;
        }

        var projects = registry.ProjectsOf(identity).Keys.Order(StringComparer.Ordinal).ToList();

        await output.WriteLineAsync(
            $"{name}: repaired. What was wrong: {wrong}. It is in "
            + $"{(projects.Count == 0 ? "no project" : string.Join(", ", projects))}, as before.").ConfigureAwait(false);

        foreach (var line in check.Said.Concat(approvals).Concat(check.Rules.Select(rule => $"you must: {rule}")))
        {
            await output.WriteLineAsync($"  {line}").ConfigureAwait(false);
        }

        await output.WriteLineAsync(
            "  If its repository keeps .mcp.json in git, commit that file. Until then a checkout can bring the old one back.")
            .ConfigureAwait(false);

        // Claude Code's own settings, so they keep nothing from an agent that Antigravity runs.
        if (Move.TurnedDown(approvals) && !AgentRunner.IsAntigravityCommand(registry.CommandFor(identity)))
        {
            await error.WriteLineAsync(
                $"{name}: not started, because Claude Code was told not to use Parley in that folder. Open Claude Code there, allow "
                + $"'parley' under /mcp, then run: parley agents start {name}").ConfigureAwait(false);

            return Outcome.Nothing;
        }

        if (projects.Count == 0)
        {
            await output.WriteLineAsync("  Not started, because no project can give it work until it is in one.").ConfigureAwait(false);

            return Outcome.Nothing;
        }

        return Outcome.Start;
    }

    private enum Outcome
    {
        /// <summary>Put right, and to be started.</summary>
        Start,

        /// <summary>Nothing more is to be done for it.</summary>
        Nothing,

        /// <summary>Left wrong, and said why.</summary>
        NotRepaired,
    }
}
