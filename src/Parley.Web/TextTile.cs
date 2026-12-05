namespace Parley.Web;

/// <summary>What one text file's tile says beyond its name and size.</summary>
/// <param name="Preview">Its first line, made safe; empty when it has no words.</param>
/// <param name="Images">How many images it names that its conversation holds and shows.</param>
public sealed record TextTile(string Preview, int Images);
