namespace Parley.Web;

/// <summary>A placed image a file's Markdown names, as the console serves it.</summary>
/// <param name="Name">The file's name.</param>
/// <param name="Address">The console's own address for its bytes, which checks them before serving.</param>
/// <param name="Caption">What the full view says of it: who placed it, its size and when.</param>
/// <param name="LargerThanShown">
/// Its size in words when it is larger than an image is shown without being asked for, so it is offered by a link to
/// <paramref name="Address"/> (which then asks for it by name) rather than drawn; otherwise <see langword="null"/>.
/// </param>
public sealed record PlacedImage(string Name, string Address, string Caption, string? LargerThanShown = null);
