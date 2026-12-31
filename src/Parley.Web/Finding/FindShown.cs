using Parley.Client.Finding;

namespace Parley.Web.Finding;

/// <summary>One result to draw, in the list under the field or on the page (feature 084).</summary>
/// <param name="Result">What was found.</param>
/// <param name="InList">Whether it is the list under the field: options of a list box, with the most useful few.</param>
/// <param name="Older">Where each project was gone on from, as the page's address has it, or null from the newest.</param>
public sealed record FindShown(FindResult Result, bool InList, string? Older = null)
{
    /// <summary>The most conversations, agents and messages the list shows; the page has them all.</summary>
    public const int Conversations = 3, Agents = 2, Messages = 5;

    /// <summary>What ends one drawing of the list in the answer that brings them as projects answer.</summary>
    /// <remarks>A control character, which no text drawn here can hold: names and snippets are neutralised, and the rest is the console's.</remarks>
    public const char Ends = '\u001e';

    /// <summary>How many of some lines are drawn.</summary>
    /// <param name="most">The most the list shows.</param>
    /// <returns>That, or all of them on the page.</returns>
    public int Most(int most) => InList ? most : int.MaxValue;
}

/// <summary>One line of the results.</summary>
/// <param name="Href">Where it leads.</param>
/// <param name="Project">The project.</param>
/// <param name="Exchange">The exchange's number, or null for a conversation or an agent.</param>
/// <param name="Name">The conversation or the agent.</param>
/// <param name="About">Who and when.</param>
/// <param name="Words">A few of its words, or empty.</param>
/// <param name="Matching">The words to mark in them.</param>
/// <param name="Chip">The state, or null for none.</param>
/// <param name="Archived">Whether its conversation is archived.</param>
/// <param name="Marked">Whether it is marked, so that Enter opens it.</param>
/// <param name="IsAgent">Whether it is an agent, which has a sign of its own.</param>
public sealed record FindLineShown(
    string Href,
    string Project,
    long? Exchange,
    string Name,
    string About,
    string Words,
    IReadOnlyList<string> Matching,
    FindChip? Chip,
    bool Archived,
    bool Marked,
    bool IsAgent = false);

/// <summary>A state on a line: its words, its icon and the class that colours it.</summary>
/// <param name="Css">The class.</param>
/// <param name="Word">The words.</param>
/// <param name="Icon">The icon's path on Material's 960 unit grid, or null for the one <i>Waiting on you</i> has everywhere.</param>
public sealed record FindChip(string Css, string Word, string? Icon)
{
    /// <summary>The state of an exchange: that it waits on the person, or how it stands.</summary>
    /// <param name="hit">The exchange.</param>
    /// <returns>The chip.</returns>
    public static FindChip Of(FindHit hit)
    {
        ArgumentNullException.ThrowIfNull(hit);

        if (hit.Line.WaitsOnPerson)
        {
            return new("you", FindWords.WaitingOnYou, null);
        }

        var chip = Pages.Conversations.ExchangeChip.Of(hit.Line.ExchangeId, hit.Standing);

        return new(chip.Css, chip.Word, chip.Icon);
    }

    /// <summary>The state of a conversation.</summary>
    /// <param name="found">The conversation.</param>
    /// <returns>The chip.</returns>
    public static FindChip Of(Core.FoundConversation found)
    {
        ArgumentNullException.ThrowIfNull(found);

        return found.WaitsOnPerson ? new("you", FindWords.WaitingOnYou, null)
            : found.HasOpenExchange ? new("open", "Open", Pages.Conversations.ChipIcons.Open)
            : new("closed", "Closed", TodoIcons.Closed);
    }
}
