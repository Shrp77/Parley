using Parley.Client.Rendering;
using Parley.Core;

namespace Parley.Client.Views;

/// <summary>One agent a banner names, which cannot work.</summary>
/// <param name="Name">Its name, as the first project that serves it calls it.</param>
/// <param name="Owes">How many open exchanges wait on it, across the projects read.</param>
/// <param name="Projects">Every project that serves it, in name order, each with its name there, so a read can tell whether
/// it works again.</param>
public sealed record HeldAgent(string Name, int Owes, IReadOnlyList<ActIn> Projects)
{
    /// <summary>Gets the agent's role, the part of its name a person says.</summary>
    public string Role => Name.Split('@')[0];

    /// <summary>Gets the role its own machine has for it now, which a command typed there needs; its <see cref="Role"/> unless it was renamed there.</summary>
    public string CalledThere
    {
        get => field is { Length: > 0 } ? field : Role;
        init;
    }

    /// <summary>Gets what is wrong with its own checkout, or null where that is not the reason.</summary>
    public SetupProblem? Setup { get; init; }
}

/// <summary>Every agent on one machine that cannot work for one reason, and what a person does about it (SPEC.md §11.6).</summary>
/// <param name="Machine">The machine.</param>
/// <param name="Agents">Who cannot work, in name order.</param>
/// <param name="Since">When a broker first heard of it, the earliest across the agents; null when no broker said.</param>
/// <remarks>
/// <para>
/// <b>One shape for every reason, and the words with the reason</b>: Claude cannot take turns (<see cref="RunnerHold"/>), or
/// the agent's checkout is not set up (<see cref="SetupHold"/>). The web console and the terminal draw this and neither
/// knows which it is.
/// </para>
/// <para>Derived each time it is read, never kept: the broker holds the reasons, and this is only how they are grouped.</para>
/// </remarks>
public abstract record WorkHold(string Machine, IReadOnlyList<HeldAgent> Agents, DateTimeOffset? Since)
{
    /// <summary>Gets how many open exchanges wait on these agents.</summary>
    public int Waiting => Agents.Sum(agent => agent.Owes);

    /// <summary>Gets what makes it one banner: the machine and the reason. The page uses it as the banner's anchor.</summary>
    public abstract string Key { get; }

    /// <summary>Gets the banner's heading.</summary>
    public abstract string Title { get; }

    /// <summary>Gets the label of the banner's one button.</summary>
    public abstract string Act { get; }

    /// <summary>Gets the dialog's heading.</summary>
    public abstract string DialogTitle { get; }

    /// <summary>Gets why, in the dialog's first lines.</summary>
    public abstract string Why { get; }

    /// <summary>Gets the paths named in <see cref="Why"/>, which a surface that can may set apart.</summary>
    public virtual IReadOnlyList<string> Paths => [];

    /// <summary>Gets what keeps it fixed, or null when there is nothing to add.</summary>
    public virtual string? Keep => null;

    /// <summary>Gets what the runner itself said, on one line and neutralised; empty when it said nothing.</summary>
    public virtual string Quoted => string.Empty;

    /// <summary>The banner's line: who cannot work, what waits, that nothing is lost, and what to do.</summary>
    /// <param name="clock">Where a time is said.</param>
    /// <returns>The words.</returns>
    public abstract string Body(PersonClock clock);

    /// <summary>How long it has stood, and what becomes of the work; empty when there is nothing to say.</summary>
    /// <param name="clock">Where a time is said.</param>
    /// <returns>The words.</returns>
    public abstract string Standing(PersonClock clock);

    /// <summary>The steps, in order, and the command to copy for the first, or null.</summary>
    /// <param name="clock">Where a time is said.</param>
    /// <returns>The steps.</returns>
    public abstract (IReadOnlyList<string> Steps, string? Command) Steps(PersonClock clock);

    /// <summary>What to ask in place of steps, where the person has to say what happened first; null for every other reason.</summary>
    /// <param name="clock">Where a time is said.</param>
    /// <returns>The question, or null.</returns>
    public virtual FolderQuestion? Question(PersonClock clock) => null;

    /// <summary>Whether one of its agents is seen to be past it, so a line may say so once the banner has gone.</summary>
    /// <param name="agent">One of <see cref="Agents"/>.</param>
    /// <param name="read">What the read that no longer has the banner found (<see cref="RunnerRead.Working"/>).</param>
    /// <returns>True when it is.</returns>
    public abstract bool PastIt(HeldAgent agent, IReadOnlySet<string> read);

    /// <summary>The same banner for only some of its agents.</summary>
    /// <param name="agents">Those of <see cref="Agents"/> it still names, at least one.</param>
    /// <returns>The banner, saying nothing that is true only of one it no longer names.</returns>
    public virtual WorkHold Only(IReadOnlyList<HeldAgent> agents) => this with { Agents = agents };

    /// <summary>The short line said once the banner has gone.</summary>
    /// <returns>The words.</returns>
    public abstract string Done();
}
