using Microsoft.AspNetCore.Html;

namespace Parley.Web.AddComputer;

/// <summary>The outlines the page for adding a computer draws, on a grid of 24, the ones of the approved drawings.</summary>
internal static class AddIcons
{
    internal static readonly IHtmlContent Plus = Outline("""<path d="M12 5v14M5 12h14"/>""");
    internal static readonly IHtmlContent Tick = Outline("""<path d="m5 12.5 4.5 4.5L19 7.5"/>""", "2.5");
    internal static readonly IHtmlContent Back = Outline("""<path d="M19 12H5m6-6-6 6 6 6"/>""");
    internal static readonly IHtmlContent Desk = Outline("""<rect x="3" y="4" width="18" height="12" rx="1.5"/><path d="M9 20h6M12 16v4"/>""", "1.75");
    internal static readonly IHtmlContent Laptop = Outline("""<rect x="5" y="5" width="14" height="10" rx="1.5"/><path d="M2.5 19h19"/>""", "1.75");
    internal static readonly IHtmlContent Paper = Outline("""<path d="M6 3h8l4 4v14H6zM14 3v4h4"/>""", "1.75");
    internal static readonly IHtmlContent Save = Outline("""<path d="M12 4v11m-4.5-4.5L12 15l4.5-4.5M5 20h14"/>""");
    internal static readonly IHtmlContent Question = Outline("""<circle cx="12" cy="12" r="9"/><path d="M9.5 9.5a2.5 2.5 0 1 1 3.6 2.2c-.8.4-1.1.9-1.1 1.8M12 16.7v.1"/>""");
    internal static readonly IHtmlContent Info = Outline("""<circle cx="12" cy="12" r="9"/><path d="M12 11v5M12 7.5v.1"/>""");
    internal static readonly IHtmlContent Warning = Outline("""<path d="M12 4 2.8 20h18.4zM12 10v4.5M12 17.2v.1"/>""");
    internal static readonly IHtmlContent Right = Outline("""<circle cx="12" cy="12" r="9"/><path d="m8 12 3 3 5-6"/>""");
    internal static readonly IHtmlContent Turning = Outline("""<circle cx="12" cy="12" r="9" stroke="var(--md-sys-color-outline-variant)"/><path d="M12 3a9 9 0 0 1 9 9"/>""", "2.5", "ap-spin");

    private static HtmlString Outline(string inside, string width = "2", string? css = null) => new(
        $"""<svg{(css is null ? string.Empty : $" class=\"{css}\"")} viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="{width}" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false">{inside}</svg>""");
}
