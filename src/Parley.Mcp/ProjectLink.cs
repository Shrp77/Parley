namespace Parley.Mcp;

/// <summary>Where one of this agent's projects is, as this machine's registry and its projects say (SPEC.md §4.1.2).</summary>
/// <param name="Project">The project's name, which never travels on the wire.</param>
/// <param name="Broker">Its broker's address, or null when this machine cannot say where it is.</param>
/// <param name="Owns">The agent's ownership line there, or null when none has been accepted.</param>
/// <param name="Gone">Why there is no address, when <paramref name="Broker"/> is null.</param>
/// <remarks>
/// A value, so that a change to any part of it, the address or the line, reads as a different target and that one link is
/// attached again; an unchanged one compares equal and is left alone.
/// </remarks>
public sealed record LinkTarget(string Project, string? Broker, string? Owns, string? Gone = null);

/// <summary>What became of one project's connection.</summary>
public enum LinkState
{
    /// <summary>Attached, and acts in the project go through it.</summary>
    Attached,

    /// <summary>Nothing answered at the broker's address. Tried again at the next look at the registry.</summary>
    Unreachable,

    /// <summary>The project's broker has retired this agent. Only this project stops (SPEC.md §4.1.2).</summary>
    Retired,

    /// <summary>The project's broker refused the attach for another reason, which it gave.</summary>
    Refused,

    /// <summary>This machine has no address for the project: it was removed, renamed or never named here.</summary>
    Gone,
}

/// <summary>One project's connection as it stands, for whatever reports on them.</summary>
/// <param name="Project">The project.</param>
/// <param name="State">Whether it is attached, and if not, why not.</param>
/// <param name="Reason">What to tell the agent when it is not attached, or null when it is.</param>
/// <param name="Link">The link, when it is attached.</param>
/// <remarks>
/// A snapshot. The link it holds may stop a moment later, so a caller that acts through it meets the stop as that act's
/// failure, which is the same thing it would meet a moment before.
/// </remarks>
public sealed record ProjectLink(string Project, LinkState State, string? Reason, BrokerLink? Link);

/// <summary>Which project an act goes to, or why it goes nowhere.</summary>
/// <param name="Project">The project, or null when none could be chosen.</param>
/// <param name="Link">The link the act goes through, or null when it is refused.</param>
/// <param name="Refusal">The refusal's code, lower-case letters only, or null when it goes ahead.</param>
/// <param name="Why">What to tell the agent when it is refused, or null when it goes ahead.</param>
/// <param name="Projects">Every project this agent is in here, which a refusal names.</param>
/// <remarks>
/// <b>Made only by <see cref="AdapterLinks.Choose"/></b>, so the rule for which link an act goes through is written once.
/// A wrong choice sends to the wrong project, and two copies of the rule could disagree.
/// </remarks>
public sealed record LinkChoice(
    string? Project,
    BrokerLink? Link,
    string? Refusal,
    string? Why,
    IReadOnlyList<string> Projects);

/// <summary>What is waiting for this agent in one project, as that broker's last notice said.</summary>
/// <param name="Project">The project.</param>
/// <param name="Messages">Messages waiting there.</param>
/// <param name="ClosurePolls">Closure polls waiting there.</param>
/// <remarks>Counts and nothing more: no words from any message reach a wake-up notice (SPEC.md §4.1.2).</remarks>
public sealed record WaitingIn(string Project, int Messages, int ClosurePolls);
