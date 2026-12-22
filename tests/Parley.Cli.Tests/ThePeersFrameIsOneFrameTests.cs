using Parley.Configuration;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>That the peers frame enrolment writes and the one <c>/parley:write-peers</c> writes say the same.</summary>
/// <remarks>
/// Both write <c>.parley/peers.md</c>'s frame, so a paragraph in one and not the other is lost or gained every time the
/// command refreshes the file. The to-do paragraph was once in the plugin only (lens 3). Each frame is read as its
/// paragraphs, every line of them: neither holds a roster any longer (spec 072), so no line is meant to differ.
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
            .Where(paragraph => paragraph.Length > 0),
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

    [Fact]
    public void Enrolment_and_the_plugin_write_the_same_pointer_and_the_same_ignore_file()
    {
        // The command writes both by hand from its own blocks, and enrolment from its constants: a pointer that differs is
        // not recognised as the pointer, so the next enrolment calls it an older section and asks for a move.
        var blocks = TextBlocks(WritePeersCommand());

        Assert.True(blocks.Count >= 2, "write-peers.md no longer holds the pointer and the ignore file as text blocks");
        Assert.Equal(EnrollmentPlan.Pointer, blocks[0]);
        Assert.Equal(ParleyFolder.FilesIgnore, blocks[1]);
    }

    [Fact]
    public void This_repositorys_own_peers_file_is_the_frame()
    {
        // This repository is enrolled like any other, so its own file is what enrolment would write; one that drifted
        // would tell this repository's agent something no other repository's agent is told.
        var peers = File.ReadAllText(Path.Combine(Root, ".parley", "peers.md")).ReplaceLineEndings("\n");

        Assert.Equal(EnrollmentPlan.Frame, peers);
    }

    private static string WritePeersCommand() =>
        File.ReadAllText(Path.Combine(Root, "plugins", "parley", "commands", "write-peers.md")).ReplaceLineEndings("\n");

    /// <summary>Every <c>```text</c> block in a document, in order, each ending in one line feed as a file would.</summary>
    private static List<string> TextBlocks(string document)
    {
        const string Fence = "```text\n";
        var blocks = new List<string>();

        for (var open = document.IndexOf(Fence, StringComparison.Ordinal);
             open >= 0;
             open = document.IndexOf(Fence, open + 1, StringComparison.Ordinal))
        {
            var start = open + Fence.Length;
            var close = document.IndexOf("\n```", start, StringComparison.Ordinal);

            if (close < 0)
            {
                break;
            }

            blocks.Add(document[start..(close + 1)]);
        }

        return blocks;
    }
}
