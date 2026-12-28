namespace Parley.Web.Pages.Projects;

/// <summary>How a project's Conversations list is being looked at: the agent picked, the switches and the order.</summary>
/// <remarks>
/// One type for every way out of the list and back to it, so an act on a page of its own (ending several, destroying one)
/// returns the person to the list they left rather than to a fresh one. Bound from an address or a form by these names.
/// </remarks>
public sealed class ConversationsPlace
{
    /// <summary>The agent the list is narrowed to.</summary>
    public string? Participant { get; set; }

    /// <summary>Whether conversations between agents only are in the list.</summary>
    public bool ShowAgentOnly { get; set; }

    /// <summary>Whether archived conversations are in the list.</summary>
    public bool ShowArchived { get; set; }

    /// <summary>Whether only the conversations an agent is at work on are in the list.</summary>
    public bool OnlyWorkedOn { get; set; }

    /// <summary>How the list is ordered.</summary>
    public string? Sort { get; set; }

    /// <summary>The list, looked at this way.</summary>
    /// <param name="project">The project.</param>
    /// <param name="pageToken">The page to resume at, or null for the first.</param>
    /// <returns>An address on this console.</returns>
    public string List(string? project, string? pageToken = null) => At("/Projects/Agents", project, "pageToken", pageToken);

    /// <summary>The page that destroys one conversation, which comes back to this.</summary>
    /// <param name="project">The project.</param>
    /// <param name="id">The conversation.</param>
    /// <returns>An address on this console.</returns>
    public string Destroy(string? project, string id) => At("/Conversations/Destroy", project, "id", id);

    private string At(string path, string? project, string also, string? value)
    {
        var parts = new List<KeyValuePair<string, string?>> { new("project", project) };

        void Add(string key, string? said)
        {
            if (!string.IsNullOrEmpty(said))
            {
                parts.Add(new(key, said));
            }
        }

        Add(also, value);
        Add("participant", Participant);
        Add("showAgentOnly", ShowAgentOnly ? "true" : null);
        Add("showArchived", ShowArchived ? "true" : null);
        Add("onlyWorkedOn", OnlyWorkedOn ? "true" : null);
        Add("sort", Sort);

        return path + QueryString.Create(parts);
    }
}
