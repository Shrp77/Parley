namespace Parley.Headless;

/// <summary>What a runner calls the kinds of tool it refused, kept only as plain names.</summary>
/// <remarks>
/// A refusal carries the whole call, and a command line or an argument may hold a credential, so the name is all that is
/// read. A name is another program's text, so it is taken only when it could be nothing but a name.
/// </remarks>
internal static class RefusedTools
{
    /// <summary>The longest name taken.</summary>
    internal const int Longest = 64;

    /// <summary>How many kinds one turn names.</summary>
    internal const int Most = 5;

    /// <summary>Takes a name as the runner wrote it.</summary>
    /// <param name="name">The name, or null when there was none.</param>
    /// <returns>It, or null when it is not a short run of ASCII letters, digits, <c>_</c>, <c>-</c> and <c>.</c>.</returns>
    public static string? Plain(string? name) =>
        name is { Length: > 0 and <= Longest } && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.')
            ? name
            : null;

    /// <summary>The kinds of one turn's refusals.</summary>
    /// <param name="names">One for each refusal, null where it had no plain name.</param>
    /// <returns>Each kind once, in the order they came, at most <see cref="Most"/>.</returns>
    public static IReadOnlyList<string> Kinds(IEnumerable<string?> names) =>
        [.. names.OfType<string>().Distinct(StringComparer.Ordinal).Take(Most)];
}
