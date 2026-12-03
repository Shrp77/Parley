namespace Parley.Mcp;

/// <summary>Something took the connection where a project's broker was expected, and did not answer the attach in time.</summary>
/// <remarks>
/// Apart from <see cref="BrokerUnreachableException"/> because the remedy differs: nothing refused the connection, so starting a
/// broker is not the answer; whatever is listening at the address is not answering as one (review, round 11, PR #122).
/// </remarks>
internal sealed class BrokerSilentException : Exception
{
    /// <summary>Creates the exception for an address that took the connection and said nothing.</summary>
    /// <param name="endpoint">Where the broker was expected.</param>
    /// <param name="within">How long the attach waited.</param>
    public BrokerSilentException(string endpoint, TimeSpan within)
        : base(
            $"something at {endpoint} took the connection and did not answer as a broker within " +
            $"{within.TotalSeconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture)} seconds") =>
        Endpoint = endpoint;

    /// <summary>Gets where the broker was expected.</summary>
    public string Endpoint { get; }
}
