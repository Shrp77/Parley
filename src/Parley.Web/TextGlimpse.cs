namespace Parley.Web;

/// <summary>What a tile shows of a placed text file before it is opened: a first line and the images it names.</summary>
/// <param name="Preview">The first line, made safe; empty when it has no words or could not be read.</param>
/// <param name="Images">The images its drawing shows, at most <see cref="TextGlimpses.ImagesKept"/>, which a tile counts against its conversation's files.</param>
public sealed record TextGlimpse(string Preview, IReadOnlyList<string> Images);
