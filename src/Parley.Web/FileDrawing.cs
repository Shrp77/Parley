using Microsoft.AspNetCore.Html;

namespace Parley.Web;

/// <summary>A placed Markdown file as drawn, and the images the drawing showed.</summary>
/// <param name="Html">The markup, safe to write to the page.</param>
/// <param name="Images">The bare names of the images drawn as figures, each once, in the order first drawn; none for a file
/// shown as written.</param>
/// <remarks>One value, so a page that counts or zips the images cannot take them from anywhere but the drawing.</remarks>
public sealed record FileDrawing(IHtmlContent Html, IReadOnlyList<string> Images);
