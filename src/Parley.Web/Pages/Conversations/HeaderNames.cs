using Microsoft.AspNetCore.Html;

namespace Parley.Web.Pages.Conversations;

/// <summary>The names in a message's header, each drawn as one unit (specs/071-exchange-chip).</summary>
/// <remarks>
/// <para>
/// A full address is shown where its role alone could read as somebody else, so it is never cut short; it wraps instead.
/// Each name is its own <c>span.nm</c>, which the stylesheet draws whole on a line: a name that does not fit the room left
/// on a line, beside the info button or after another name, moves down to the next line rather than being broken inside a
/// word. Only a name wider than the whole card wraps inside itself, and then first after its <c>@</c>, where a
/// <c>&lt;wbr&gt;</c> lets it break between the role and the machine; the text a reader copies is unchanged.
/// </para>
/// <para>
/// A lead such as "to" goes inside the first name's unit: outside it, a line could break before the unit and leave "to"
/// alone. Its space is an ordinary one, so the unit breaks after "to" only when it is wider than the card, before it
/// breaks inside the name. The <c>&lt;wbr&gt;</c> and the spans split the names into several texts, so the page's Find
/// searches the sender and the whole "to" list each as one. Every name is HTML-encoded, so it stays text (FR-009).
/// </para>
/// </remarks>
public static class HeaderNames
{
    /// <summary>The lead of the "to" line: "to" and a space.</summary>
    public const string To = "to ";

    /// <summary>The names, encoded, each in its own <c>span.nm</c> with a break opportunity after each <c>@</c>, separated
    /// by a comma and a space.</summary>
    /// <param name="names">One name or several, in order.</param>
    /// <param name="lead">Text drawn, encoded, at the start of the first name's unit, or null for none.</param>
    /// <returns>The markup to write.</returns>
    public static IHtmlContent Each(IEnumerable<string> names, string? lead = null)
    {
        ArgumentNullException.ThrowIfNull(names);

        var html = new HtmlContentBuilder();
        var first = true;

        foreach (var name in names)
        {
            if (!first)
            {
                html.Append(", ");
            }

            html.AppendHtml("<span class=\"nm\">");

            if (first && lead is not null)
            {
                html.Append(lead);
            }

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

            html.AppendHtml("</span>");
            first = false;
        }

        return html;
    }
}
