using Parley.Setup;

namespace Parley.Cli;

/// <summary>The thing that runs this machine's broker: the entry `parley autostart install` registered.</summary>
/// <remarks>
/// A seam, so that what <see cref="BrokerCommand"/> decides can be tested without stopping the broker of whoever runs the tests.
/// </remarks>
internal interface IBrokerEntry
{
    /// <summary>The entry as a person would look for it, such as a scheduled task called 'parley-broker'.</summary>
    string Description { get; }

    /// <summary>Whether this machine has the entry.</summary>
    /// <returns>True when it does.</returns>
    bool Exists();

    /// <summary>Whether the supervisor is running the entry now.</summary>
    /// <param name="cancellationToken">Cancels the question.</param>
    /// <returns>True when it is.</returns>
    Task<bool> RunningAsync(CancellationToken cancellationToken);

    /// <summary>Asks the supervisor to run the entry now.</summary>
    /// <param name="cancellationToken">Cancels the act.</param>
    /// <returns>Why it could not, or null when it was asked.</returns>
    Task<string?> StartAsync(CancellationToken cancellationToken);

    /// <summary>Asks the supervisor to stop the entry.</summary>
    /// <param name="cancellationToken">Cancels the act.</param>
    /// <returns>Why it could not, or null when it was asked.</returns>
    Task<string?> StopAsync(CancellationToken cancellationToken);
}

/// <summary>The entry on this machine, through the supervisor this platform has.</summary>
/// <param name="plan">The broker's entry, as <see cref="AutostartPlan.Describe"/> names it here.</param>
internal sealed class InstalledBrokerEntry(AutostartPlan plan) : IBrokerEntry
{
    /// <inheritdoc/>
    public string Description => AutostartCommand.Describe(plan.Supervisor);

    private string Unit => plan.Label + ".service";

    /// <inheritdoc/>
    public bool Exists() => plan.Supervisor switch
    {
        Supervisor.ScheduledTask when OperatingSystem.IsWindows() => ScheduledTasks.Exists(plan.Label),
        _ => File.Exists(plan.UnitPath),
    };

    /// <inheritdoc/>
    public async Task<bool> RunningAsync(CancellationToken cancellationToken)
    {
        switch (plan.Supervisor)
        {
            case Supervisor.ScheduledTask when OperatingSystem.IsWindows():
                return ScheduledTasks.Running(plan.Label);

            case Supervisor.SystemdUser:
                // `is-active` also answers "activating" and "deactivating", each of which still has a process.
                var asked = await AutostartCommand.RunAsync("systemctl", ["--user", "is-active", Unit], cancellationToken)
                    .ConfigureAwait(false);

                return asked.Output.Trim() is "active" or "activating" or "deactivating" or "reloading";

            case Supervisor.LaunchAgent:
                // Loaded and not at rest. One being booted out is neither running nor gone, and loading it again is refused
                // until it is, so it counts as running still.
                var (exitCode, said) = await PrintedAsync(cancellationToken).ConfigureAwait(false);

                return exitCode == 0
                    && !said.Contains("state = not running", StringComparison.Ordinal)
                    && !said.Contains("state = waiting", StringComparison.Ordinal);

            default:
                return false;
        }
    }

    /// <inheritdoc/>
    public async Task<string?> StartAsync(CancellationToken cancellationToken)
    {
        if (plan.Supervisor == Supervisor.LaunchAgent)
        {
            var domain = await DomainAsync(cancellationToken).ConfigureAwait(false);

            // Loaded already when it was never booted out, as after its process ended by itself: then it is started, since
            // loading it twice is refused.
            return (await PrintedAsync(cancellationToken).ConfigureAwait(false)).ExitCode == 0
                ? await SaidAsync("launchctl", ["kickstart", $"{domain}/{plan.Label}"], cancellationToken).ConfigureAwait(false)
                : await SaidAsync("launchctl", ["bootstrap", domain, plan.UnitPath!], cancellationToken).ConfigureAwait(false);
        }

        return plan.Supervisor == Supervisor.SystemdUser
            ? await SaidAsync("systemctl", ["--user", "start", Unit], cancellationToken).ConfigureAwait(false)
            : Asked(() => ScheduledTasksStart(plan.Label));
    }

    /// <inheritdoc/>
    public async Task<string?> StopAsync(CancellationToken cancellationToken) => plan.Supervisor switch
    {
        // Booted out rather than signalled: launchd starts a kept-alive agent again the moment it exits.
        Supervisor.LaunchAgent => await SaidAsync(
            "launchctl",
            ["bootout", $"{await DomainAsync(cancellationToken).ConfigureAwait(false)}/{plan.Label}"],
            cancellationToken).ConfigureAwait(false),
        Supervisor.SystemdUser =>
            await SaidAsync("systemctl", ["--user", "stop", Unit], cancellationToken).ConfigureAwait(false),
        _ => Asked(() => ScheduledTasksStop(plan.Label)),
    };

    private static void ScheduledTasksStart(string label)
    {
        if (OperatingSystem.IsWindows())
        {
            ScheduledTasks.Start(label);
        }
    }

    private static void ScheduledTasksStop(string label)
    {
        if (OperatingSystem.IsWindows())
        {
            ScheduledTasks.Stop(label);
        }
    }

    // The scheduler is reached late-bound, so what it refuses arrives as whatever exception COM makes of it.
    private static string? Asked(Action act)
    {
        try
        {
            act();

            return null;
        }
        catch (Exception refused) when (refused is not OutOfMemoryException)
        {
            return refused.Message;
        }
    }

    private static async Task<string?> SaidAsync(string tool, string[] arguments, CancellationToken cancellationToken)
    {
        var (exitCode, output) = await AutostartCommand.RunAsync(tool, arguments, cancellationToken).ConfigureAwait(false);

        return exitCode == 0 ? null : output.Trim() is { Length: > 0 } said ? said : $"{tool} exited with {exitCode}";
    }

    private static async Task<string> DomainAsync(CancellationToken cancellationToken) =>
        $"gui/{await AutostartCommand.UidAsync(cancellationToken).ConfigureAwait(false)}";

    private async Task<(int ExitCode, string Output)> PrintedAsync(CancellationToken cancellationToken) =>
        await AutostartCommand.RunAsync(
            "launchctl",
            ["print", $"{await DomainAsync(cancellationToken).ConfigureAwait(false)}/{plan.Label}"],
            cancellationToken).ConfigureAwait(false);
}
