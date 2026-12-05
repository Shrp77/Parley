using Parley.Core;

namespace Parley.Web;

/// <summary>A conversation's text file tiles, as one draw of its transcript or Media read them.</summary>
/// <param name="tiles">Each tile, by its file name's key.</param>
public sealed class TextTiles(IReadOnlyDictionary<string, TextTile> tiles)
{
    /// <summary>No tiles: a page with no text files, or a console without <see cref="TextGlimpses"/>.</summary>
    public static TextTiles None { get; } = new(new Dictionary<string, TextTile>());

    /// <summary>One placed file's tile, when it is a text file that has been read.</summary>
    /// <param name="file">The file.</param>
    /// <returns>The tile, or <see langword="null"/>.</returns>
    public TextTile? For(SharedFile file) =>
        file is not null && tiles.TryGetValue(file.Name.Key, out var tile) ? tile : null;
}
