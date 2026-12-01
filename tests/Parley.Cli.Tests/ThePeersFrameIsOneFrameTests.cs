using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>That the Peers frame enrolment writes and the one <c>/parley:write-peers</c> writes say the same.</summary>
/// <remarks>
/// The plugin's command tells an agent to keep the frame as enrolment wrote it, so a paragraph in one and not the other
/// is lost or gained every time the roster is refreshed. The to-do paragraph was once in the plugin only (lens 3). Each
/// frame is read as its paragraphs, leaving out the roster lines, which are the one part meant to differ.
/// </remarks>
[Integration]
public sealed class ThePeersFrameIsOneFrameTests
{
    private static readonly string Root =
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    private static List<string> Paragraphs(string text) =>
    [
        .. text.ReplaceLineEndings("\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(paragraph => paragraph.Trim())
            .Where(paragraph => paragraph.Length > 0 && !paragraph.StartsWith("- ", StringComparison.Ordinal)),
    ];

    [Fact]
    public void Enrolment_and_the_plugin_write_the_same_frame()
    {
        var command = File.ReadAllText(Path.Combine(Root, "plugins", "parley", "commands", "write-peers.md")).ReplaceLineEndings("\n");
        var open = command.IndexOf("```markdown\n", StringComparison.Ordinal);
        var close = command.IndexOf("\n```", open + 1, StringComparison.Ordinal);

        Assert.True(open >= 0 && close > open, "write-peers.md has no markdown block holding the frame");

        var plugin = Paragraphs(command[(open + "```markdown\n".Length)..close]);

        Assert.Equal(plugin, Paragraphs(EnrollmentPlan.Frame));
    }
}
