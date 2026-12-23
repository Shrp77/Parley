using Parley.Client.Views;

namespace Parley.Web.Pages.Shared;

/// <summary>The one act that opens a banner's steps, wherever a held agent is drawn (features 049 and 065).</summary>
/// <param name="Key">The banner's key (<see cref="WorkHold.Key"/>).</param>
/// <param name="Label">What it says, such as <c>What to do</c>.</param>
/// <param name="Who">Whose it is, for a screen reader, which meets several of these on one page.</param>
/// <param name="Css">The button's look beside <c>button</c>: <c>tonal</c>, empty for the filled one, or <see cref="Link"/>.</param>
/// <param name="Page">Where it goes on an embedded page, whose frame holds the banners; null where the page is never one.</param>
public sealed record HoldAct(string Key, string Label, string Who, string Css = "", string? Page = null)
{
    /// <summary>The look of a plain link, for one that stands in a sentence.</summary>
    public const string Link = "link";

    /// <summary>Gets the classes it is drawn with, or null for a plain link.</summary>
    public string? Classes => Css == Link ? null : $"button {Css}".TrimEnd();
}

/// <summary>Splits a sentence so the paths in it are drawn as code.</summary>
public static class HoldText
{
    /// <summary>Cuts a sentence at the first place each of some words stands.</summary>
    /// <param name="text">The sentence.</param>
    /// <param name="codes">The words to set apart, in the order they stand in it.</param>
    /// <returns>The parts in order, each with whether it is one of those words. Joined, they are the sentence.</returns>
    public static IReadOnlyList<(string Text, bool Code)> Split(string text, params IReadOnlyList<string> codes)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(codes);

        var parts = new List<(string, bool)>();
        var from = 0;

        foreach (var code in codes.Where(code => code.Length > 0))
        {
            var at = text.IndexOf(code, from, StringComparison.Ordinal);

            if (at < 0)
            {
                continue;
            }

            parts.Add((text[from..at], false));
            parts.Add((code, true));
            from = at + code.Length;
        }

        parts.Add((text[from..], false));

        return parts;
    }
}
