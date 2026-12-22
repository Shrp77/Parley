using Microsoft.AspNetCore.Html;

namespace Parley.Web.Pages.Conversations;

/// <summary>A name or address drawn so that a narrow line may break after its <c>@</c> (specs/071-exchange-chip).</summary>
/// <remarks>
/// A full address is shown where its role alone could read as somebody else, so it is never cut short; on a narrow card it
/// wraps instead. A <c>&lt;wbr&gt;</c> after each <c>@</c> lets it break between the role and the machine, where a reader
/// expects it, rather than inside a word; the text a reader copies is unchanged. Every part is HTML-encoded, so the name
/// stays text (FR-009).
/// </remarks>
public static class NameBreaks
{
    /// <summary>The name, encoded, with a break opportunity after each <c>@</c>.</summary>
    /// <param name="name">A name, an address, or a line holding addresses.</param>
    /// <returns>The markup to write.</returns>
    public static IHtmlContent At(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        var html = new HtmlContentBuilder();
        var parts = name.Split('@');

        for (var i = 0; i < parts.Length; i++)
        {
            if (i > 0)
            {
                html.Append("@");
                html.AppendHtml("<wbr>");
            }

            html.Append(parts[i]);
        }

        return html;
    }
}
