namespace Parley.Core;

/// <summary>The sentences the broker's <c>closed</c> Result opens with (SPEC.md §5.3, §10.2).</summary>
/// <remarks>
/// In Core because the store writes them and a surface reads one back: a to-do the person closed with <c>close_request</c>
/// is drawn as closed, and one closed with its conversation as closed with the conversation (SPEC.md §5.3). Only a message
/// whose responder is <see cref="Responder.Broker"/>, which only the broker can write (§9.3), is ever compared with these,
/// so no participant's words can pass for one.
/// </remarks>
public static class ClosedWords
{
    /// <summary>What the broker says when the person closes one Request without an answer (<c>close_request</c>).</summary>
    public const string Request = "The person closed this request without an answer.";

    /// <summary>What comes before the reason the person gave for a close, when they gave one.</summary>
    public const string Reason = " Their reason: ";
}
