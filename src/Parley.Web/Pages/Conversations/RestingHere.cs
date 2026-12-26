using Parley.Client.Views;

namespace Parley.Web.Pages.Conversations;

/// <summary>An agent not working on what it read here, with the last start the person asked for.</summary>
/// <param name="Who">The agent, and what can be done.</param>
/// <param name="Name">What this page calls the agent.</param>
/// <param name="Starting">When a start still under way was asked, or null.</param>
/// <param name="Failed">When a start that did not work was asked, or null.</param>
/// <param name="Ended">A start that began and ended with the work unfinished, or null.</param>
public sealed record RestingHere(NotWorkingHere Who, string Name, DateTimeOffset? Starting, DateTimeOffset? Failed, StartEnded? Ended = null)
{
    /// <summary>The notice's first line.</summary>
    public string Head => Who.Head(Starting, Name, Ended);

    /// <summary>What the notice says under it.</summary>
    public string Why => Who.Why(DateTimeOffset.UtcNow, Starting, Failed, ended: Ended);

    /// <summary>The path of the notice's icon, which repeats its words.</summary>
    public string Icon => Starting is null && Who.Reason == RestReason.Refused ? "lock"
        : Who.Reason == RestReason.Setup ? "warning"
        : Who.Reason == RestReason.Memory ? "wait"
        : Starting is null && Who.Start is null && Who.Reason != RestReason.Runner ? "off"
        : "stop";
}
