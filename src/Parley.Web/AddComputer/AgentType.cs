namespace Parley.Web.AddComputer;

/// <summary>A program that does the work in a repository, as the page for adding a computer offers it (feature 083).</summary>
/// <param name="Key">What it is called in the address, which is also its command.</param>
/// <param name="Name">Its name.</param>
/// <param name="About">One line about it.</param>
/// <param name="Limit">What the person should know before they choose it, or null.</param>
/// <param name="Get">Where it is had from.</param>
/// <param name="AtLeast">The lowest version that will do, or null for any.</param>
/// <param name="Account">Whose use its work counts towards.</param>
public sealed record AgentType(string Key, string Name, string About, string? Limit, string Get, string? AtLeast, string Account)
{
    /// <summary>What Parley uses when nothing is said.</summary>
    public static AgentType Claude { get; } = new(
        "claude", "Claude Code", "Anthropic’s agent. Parley is used with this one the most.", null, "https://code.claude.com/docs/en/setup", null, "Claude");

    /// <summary>The one that needs a step of its own.</summary>
    public static AgentType Antigravity { get; } = new(
        "agy",
        "Antigravity",
        "Google’s agent, the version for the terminal.",
        "New in Parley. It has had only a short check, on Windows. Try it on one repository first. It takes one more step.",
        "https://antigravity.google/docs/cli/install.md",
        "1.6.2",
        "Antigravity");

    /// <summary>Every type, in the order they are offered.</summary>
    public static IReadOnlyList<AgentType> All { get; } = [Claude, Antigravity];
}
