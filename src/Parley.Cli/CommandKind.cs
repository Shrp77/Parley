using System.Text.RegularExpressions;

namespace Parley.Cli;

/// <summary>The kind of a heavy command, such as <c>dotnet test</c>.</summary>
internal static partial class CommandKind
{
    /// <summary>A kind as the hook writes one, or nothing.</summary>
    /// <param name="said">What was said.</param>
    /// <returns>The same, or null when it is empty or could be anything but a few plain words: it is kept on disk and shown to the person.</returns>
    public static string? Known(string? said) => said is { Length: > 0 and <= 80 } && Shape().IsMatch(said) ? said : null;

    [GeneratedRegex("^[a-z][a-z0-9-]*( [a-z][a-z0-9-]*)?( \\+ [a-z][a-z0-9-]*( [a-z][a-z0-9-]*)?)*\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Shape();
}
