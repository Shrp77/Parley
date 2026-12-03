using System.Text;

namespace Parley.Core;

/// <summary>A message quoted under its author's name, as the person quotes one into a message of theirs.</summary>
/// <remarks>
/// In <see cref="Parley.Core"/> because the surfaces quote when the person spins a conversation off or merges a roadmap
/// check by hand, and the broker quotes when it sends a check's merge itself (SPEC.md §5.7): one format, so a merge reads
/// the same whoever sent it.
/// </remarks>
public static class MessageQuote
{
    /// <summary>Quotes a message, saying who said it and where.</summary>
    /// <param name="message">The message.</param>
    /// <param name="conversation">The conversation it is in.</param>
    /// <returns>The quote, ending in a blank line.</returns>
    public static string Of(Message message, string conversation)
    {
        ArgumentNullException.ThrowIfNull(message);

        // A notice the broker wrote on a person's instruction is never the sender's words (SPEC.md §13), whoever's name is on it.
        var quote = new StringBuilder().AppendLine(string.Equals(message.ResponderModel, Responder.Broker, StringComparison.Ordinal)
            ? $"Parley noted in {conversation}:"
            : $"{message.From.Value} said in {conversation}:");

        foreach (var line in PayloadShape.Spoken(message.PayloadJson).ReplaceLineEndings("\n").Split('\n'))
        {
            quote.Append("> ").AppendLine(line);
        }

        return quote.AppendLine().ToString();
    }
}
