using Parley.Core;

namespace Parley.Web.Pages.Conversations;

/// <summary>One agent as the Choose recipients dialog draws it (<c>_RecipientRows</c>).</summary>
/// <remarks>
/// The dialog is a view of the recipients tree beside the transcript, never a second list of who a message goes to: its
/// boxes belong to no form and tick the tree's (feature 037's one list), so this carries only what a row shows.
/// </remarks>
/// <param name="Name">Who it is.</param>
/// <param name="InIt">Whether it is a party to this conversation.</param>
/// <param name="You">Whether it is the person's own seat.</param>
/// <param name="Owns">What it says it owns, or null when it has said nothing (never a description put in its mouth).</param>
/// <param name="State">What it is doing, in the words the tree heads its group with, without the mark.</param>
/// <param name="Tone">How its state's dot is coloured: <c>working</c>, <c>stopped</c>, <c>on</c> or <c>off</c>.</param>
public sealed record RecipientRow(AgentName Name, bool InIt, bool You, string? Owns, string State, string Tone);
