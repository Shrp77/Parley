using System.Text.RegularExpressions;
using Xunit;

namespace Parley.Spec.Tests;

/// <summary>
/// That the folders a fetched file is never written under are one list, in the document, the tool's description and the
/// code that refuses (SPEC.md §10.1).
/// </summary>
/// <remarks>
/// An agent reads only the description, so a folder missing there is one it is refused without having been told, and a
/// folder missing in the code is one it is told is safe.
/// </remarks>
[Integration]
public sealed class FetchDestinationListsAgreeTests
{
    private static string Read(params string[] under)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "SPEC.md")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);

        return File.ReadAllText(Path.Combine([directory.FullName, .. under]));
    }

    private static List<string> FoldersBetween(string text, string start, string end)
    {
        var from = text.IndexOf(start, StringComparison.Ordinal);

        Assert.True(from >= 0, $"nothing starts with \"{start}\"");

        from += start.Length;

        var to = text.IndexOf(end, from, StringComparison.Ordinal);

        Assert.True(to >= 0, $"nothing after \"{start}\" ends with \"{end}\"");

        return [.. Regex.Matches(text[from..to], @"[._][a-z]+").Select(match => match.Value)];
    }

    [Fact]
    public void The_spec_the_description_and_the_code_name_the_same_folders()
    {
        var tools = Read("src", "Parley.Mcp", "ParleyTools.cs");
        var code = FoldersBetween(tools, "string[] ConfigurationFolders =", "];");

        Assert.Contains(".agents", code);
        Assert.Equal(code, FoldersBetween(tools, "(except .parley/files at the root), ", "never as"));
        Assert.Equal(code, FoldersBetween(Read("SPEC.md"), "an agent's client reads its configuration from (", ")"));
    }
}
