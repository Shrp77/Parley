using Parley.Core;

namespace Parley.Client;

/// <summary>A broker answered with a value the console cannot take: an agent name outside the grammar, a time that does not
/// parse. Thrown only where a broker's reply is mapped, so a reader can say it is that project's problem.</summary>
/// <remarks>
/// <b>Narrow on purpose</b> (lens 1 on PR 120). A catch for every <see cref="ArgumentException"/> around a read also caught
/// Parley's own argument checks and blamed the broker for them, with nothing logged. Only the mapping of a reply throws this,
/// so everything else Parley's own code throws still fails as it did. The message is somebody else's text: it is neutralised
/// and cut short as it is made.
/// </remarks>
internal sealed class BrokerAnswerUnreadable : Exception
{
    /// <summary>The most characters of what the broker sent that are kept.</summary>
    internal const int MostSaid = 500;

    /// <summary>Makes one, the empty way.</summary>
    public BrokerAnswerUnreadable()
    {
    }

    /// <summary>Makes one saying what could not be read, neutralised and cut short.</summary>
    /// <param name="message">What could not be read.</param>
    public BrokerAnswerUnreadable(string message)
        : base(Said(message))
    {
    }

    /// <summary>Makes one saying what could not be read, neutralised and cut short, from the failure it came from.</summary>
    /// <param name="message">What could not be read.</param>
    /// <param name="innerException">The mapping's own failure.</param>
    public BrokerAnswerUnreadable(string message, Exception innerException)
        : base(Said(message), innerException)
    {
    }

    /// <summary>Rethrows a mapping's failure as this.</summary>
    /// <param name="failure">What the mapping threw.</param>
    /// <returns>The exception to throw.</returns>
    internal static BrokerAnswerUnreadable From(Exception failure) => new(failure.Message, failure);

    private static string Said(string message)
    {
        var cut = HistoryText.Cut(message, MostSaid);

        return HistoryText.Neutralised(cut.Length < message.Length ? cut + "…" : cut);
    }
}
