namespace Parley.Web;

/// <summary>A placed Markdown file's words as <c>_MessageBody</c> draws them, with how to find the images it may show.</summary>
/// <param name="Text">The file's text, decoded and neutralised.</param>
/// <param name="Placed">Finds a placed image in the file's own conversation by a bare name, or gives <see langword="null"/>.</param>
/// <param name="Drawn">The file as its page already drew it, so it is drawn once and shows what the page counted; null to draw it here.</param>
/// <remarks>
/// A model of its own rather than a value handed down beside a message, so nothing a page draws inside the file's view can
/// inherit the finder: only this model draws images, and a message (<c>Payload</c>) never carries one.
/// </remarks>
public sealed record FileBody(string Text, Func<string, PlacedImage?> Placed, FileDrawing? Drawn = null);
