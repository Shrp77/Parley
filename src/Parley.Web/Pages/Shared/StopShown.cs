using Parley.Client.Views;

namespace Parley.Web.Pages.Shared;

/// <summary>What <c>_StopNotice</c> draws: who is stopping, or who is stopped (feature 079).</summary>
/// <param name="Notice">Who, and the words.</param>
/// <param name="Back">The agents list it is on, to come back to; null on every other page, which offers only the way to that list.</param>
/// <param name="Project">The project that list is of, or null for every project's.</param>
public sealed record StopShown(StopNotice Notice, string? Back = null, string? Project = null)
{
    /// <summary>The form on the agents list that Let them carry on belongs to. Outside what the page refreshes, for its token.</summary>
    public const string CarryOnForm = "act-carry";

    /// <summary>Gets whether there is anything to say here: on a page that is not the agents list, only while messages wait for a
    /// stopped agent.</summary>
    public bool Any => Back is null ? Notice.Messages > 0 : Notice.Stopping.Count > 0 || Notice.Stopped.Count > 0;

    /// <summary>Gets whether it says who is stopping, which is all it says while anybody is.</summary>
    public bool Stopping => Back is not null && Notice.Stopping.Count > 0;

    /// <summary>Gets the address of the agents list with every stopped agent ticked. With no filter, so none of them is left out.</summary>
    public string Tick => $"{IndexModel.AgentsOf(Project)}&tick={IndexModel.TickStopped}";
}
