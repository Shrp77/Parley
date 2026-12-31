using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Html;

namespace Parley.Web.AddComputer;

/// <summary>One thing that a step of adding a computer shows. The page draws it, and the file of steps writes it as text.</summary>
public abstract record Block;

/// <summary>A paragraph.</summary>
/// <param name="Text">Its words, as <see cref="Marked"/> has them.</param>
public sealed record Says(string Text) : Block;

/// <summary>A heading inside a part.</summary>
/// <param name="Text">Its words.</param>
public sealed record Heading(string Text) : Block;

/// <summary>Lines to paste in a terminal.</summary>
/// <param name="Here">Whether they are for this computer.</param>
/// <param name="Program">The program they are pasted in.</param>
/// <param name="For">What they do, for the name of the Copy button.</param>
/// <param name="Lines">The lines.</param>
public sealed record Typed(bool Here, string Program, string For, IReadOnlyList<string> Lines) : Block;

/// <summary>What the program shows when it worked. Nobody types it, so it has no Copy.</summary>
/// <param name="Title">What it is.</param>
/// <param name="Lines">The lines.</param>
public sealed record Prints(string Title, IReadOnlyList<string> Lines) : Block;

/// <summary>Lines to paste into a file.</summary>
/// <param name="File">The file's name.</param>
/// <param name="For">When they are the ones, for the name of the Copy button.</param>
/// <param name="Lines">The lines.</param>
public sealed record IntoFile(string File, string For, IReadOnlyList<string> Lines) : Block;

/// <summary>How to see that it worked.</summary>
/// <param name="Text">The words after <em>Right when:</em>.</param>
public sealed record RightWhen(string Text) : Block;

/// <summary>Something to know before going on.</summary>
/// <param name="Text">The words.</param>
public sealed record Mind(string Text) : Block;

/// <summary>What the lines for the settings file allow.</summary>
/// <param name="Things">Each thing.</param>
public sealed record Allows(IReadOnlyList<string> Things) : Block;

/// <summary>Whether SSH is on. The page looks again by itself.</summary>
/// <param name="State">What was found.</param>
public sealed record SshIs(SshState State) : Block;

/// <summary>The field for the folder.</summary>
public sealed record AskFolder : Block;

/// <summary>The choice of commands.</summary>
public sealed record AskCommands : Block;

/// <summary>Which type of agent the repository uses.</summary>
public sealed record AskUse : Block;

/// <summary>A part that is folded away.</summary>
/// <param name="Title">Its name.</param>
/// <param name="Inside">What is in it.</param>
public sealed record Folded(string Title, IReadOnlyList<Block> Inside) : Block;

/// <summary>What a person may see, and what to do then.</summary>
/// <param name="Sees">The program's own sentence, or what is seen in words.</param>
/// <param name="Title">What it means.</param>
/// <param name="Text">What to do.</param>
/// <param name="Show">The step to go to, or null.</param>
public sealed record Trouble(string Sees, string Title, string Text, int? Show = null) : Block;

/// <summary>One thing to do.</summary>
/// <param name="Title">What.</param>
/// <param name="Words">Why, and how.</param>
/// <param name="Do">What to type, and how to see that it worked.</param>
public sealed record Part(string Title, IReadOnlyList<string> Words, IReadOnlyList<Block> Do);

/// <summary>Everything that a step says.</summary>
/// <param name="Name">The step's name.</param>
/// <param name="Here">Whether it is typed on this computer.</param>
/// <param name="Parts">What to do, in order.</param>
/// <param name="After">What stands under the parts.</param>
public sealed record StepText(string Name, bool Here, IReadOnlyList<Part> Parts, IReadOnlyList<Block> After);

/// <summary>Text with <c>**bold**</c>, <c>`code`</c> and <c>[words](address)</c> in it.</summary>
/// <remarks>Only for this page's own words. A value from outside can hold none of these signs, because <see cref="AddChoices"/> takes none.</remarks>
public static partial class Marked
{
    /// <summary>The text for a page.</summary>
    /// <param name="text">The text.</param>
    /// <returns>It, with everything encoded but the marks.</returns>
    public static IHtmlContent Html(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var html = new HtmlContentBuilder();
        var at = 0;

        foreach (var mark in Marks().EnumerateMatches(text))
        {
            _ = html.Append(text[at..mark.Index]);
            var said = Marks().Match(text, mark.Index, mark.Length);

            _ = said.Groups["bold"] is { Success: true } bold ? html.AppendHtml("<b>").Append(bold.Value).AppendHtml("</b>")
                : said.Groups["code"] is { Success: true } code ? html.AppendHtml("<code>").Append(code.Value).AppendHtml("</code>")
                : html.AppendHtml("<a href=\"").Append(said.Groups["to"].Value).AppendHtml("\"")
                    .AppendHtml(said.Groups["to"].Value.StartsWith('/') ? ">" : " target=\"_blank\" rel=\"noopener noreferrer\">")
                    .Append(said.Groups["words"].Value).AppendHtml("</a>");
            at = mark.Index + mark.Length;
        }

        return html.Append(text[at..]);
    }

    /// <summary>The text for a file.</summary>
    /// <param name="text">The text.</param>
    /// <returns>It, without the marks. An address of another site follows its words.</returns>
    public static string Plain(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return Marks().Replace(text, mark => mark.Groups["bold"] is { Success: true } bold ? bold.Value
            : mark.Groups["code"] is { Success: true } code ? code.Value
            : mark.Groups["to"].Value.StartsWith('/') ? mark.Groups["words"].Value
            : $"{mark.Groups["words"].Value} ({mark.Groups["to"].Value})");
    }

    [GeneratedRegex(@"\*\*(?<bold>[^*]+)\*\*|`(?<code>[^`]+)`|\[(?<words>[^\]]+)\]\((?<to>(?:https://|/)[^)\s]+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex Marks();
}
