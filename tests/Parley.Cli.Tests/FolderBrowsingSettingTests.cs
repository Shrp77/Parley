using Parley.Configuration;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>How far other devices may browse folders, kept in <c>&lt;root&gt;/settings.json</c> (exchange 119).</summary>
/// <remarks>
/// <b>The owner, exchange 119:</b> a phone or tablet reaching the web console sees only the folders the person allows. A
/// setting nobody can read must not open more than the person chose, so anything present and broken reads as no browsing.
/// </remarks>
[Integration]
public sealed class FolderBrowsingSettingTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("parley-browsing").FullName;

    private string File => Path.Combine(_root, ParleySettings.FileName);

    private static string Folder(string name) =>
        OperatingSystem.IsWindows() ? @"C:\" + name : "/" + name;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void With_nothing_said_it_is_inside_the_folder_holding_the_agents()
    {
        Assert.Equal(FolderBrowsing.Default, ParleySettings.ReadFolderBrowsing(_root));

        System.IO.File.WriteAllText(File, """{ "webUi": { "hosts": [] } }""");

        Assert.Equal(FolderBrowsing.Default, ParleySettings.ReadFolderBrowsing(_root));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{ "webUi": 3 }""")]
    [InlineData("""{ "webUi": { "folderBrowsing": "anywhere" } }""")]
    [InlineData("""{ "webUi": { "folderBrowsing": { "allow": "everywhere" } } }""")]
    [InlineData("""{ "webUi": { "folderBrowsing": { "allow": 2 } } }""")]
    [InlineData("""{ "webUi": { "folderBrowsing": { "allow": "anywhere", "folders": "C:\\src" } } }""")]
    [InlineData("""{ "webUi": { "folderBrowsing": { "allow": "inside", "folders": ["src"] } } }""")]
    [InlineData("""{ "webUi": { "folderBrowsing": { "allow": "inside", "folders": [7] } } }""")]
    [InlineData("""{ "webUi": { "folderBrowsing": { "allow": "anywhere" } }, "webUi": 1 }""")]
    public void A_setting_present_and_unreadable_browses_nothing(string text)
    {
        System.IO.File.WriteAllText(File, text);

        var read = ParleySettings.ReadFolderBrowsing(_root);

        Assert.Equal(FolderReach.Nowhere, read.Reach);
        Assert.Empty(read.Folders!);
    }

    [Fact]
    public void More_folders_than_the_bound_browse_nothing()
    {
        var many = string.Join(", ", Enumerable.Range(0, ParleySettings.MostBrowsingFolders + 1)
            .Select(i => "\"" + Folder("f" + i).Replace("\\", "\\\\", StringComparison.Ordinal) + "\""));

        System.IO.File.WriteAllText(File, $$"""{ "webUi": { "folderBrowsing": { "allow": "inside", "folders": [{{many}}] } } }""");

        Assert.Equal(FolderReach.Nowhere, ParleySettings.ReadFolderBrowsing(_root).Reach);
    }

    [Fact]
    public void A_limit_written_reads_back_as_written_and_keeps_everything_else()
    {
        System.IO.File.WriteAllText(File, """{ "inbox": { "closedDays": 30 }, "webUi": { "hosts": ["tablet.example.ts.net"], "folderBrowsing": { "note": "kept" } } }""");

        Assert.Null(ParleySettings.WriteFolderBrowsing(_root, new FolderBrowsing(FolderReach.Inside, [Folder("src"), Folder("src") + Path.DirectorySeparatorChar, Folder("work")])));

        var read = ParleySettings.ReadFolderBrowsing(_root);
        var text = System.IO.File.ReadAllText(File);

        Assert.Equal(FolderReach.Inside, read.Reach);
        Assert.Equal([Folder("src"), Folder("work")], read.Folders!);
        Assert.Equal(30, ParleySettings.ReadClosedDays(_root));
        Assert.Equal(["tablet.example.ts.net"], ParleySettings.ReadWebUiHosts(_root, out _));
        Assert.Contains("\"note\": \"kept\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_folder_that_is_not_a_whole_path_is_refused_and_nothing_is_written()
    {
        var refused = ParleySettings.WriteFolderBrowsing(_root, new FolderBrowsing(FolderReach.Inside, ["src"]));

        Assert.NotNull(refused);
        Assert.False(System.IO.File.Exists(File));
    }

    [Theory]
    [InlineData(FolderReach.Anywhere)]
    [InlineData(FolderReach.Nowhere)]
    public void Each_reach_reads_back(FolderReach reach)
    {
        Assert.Null(ParleySettings.WriteFolderBrowsing(_root, new FolderBrowsing(reach, [])));

        Assert.Equal(reach, ParleySettings.ReadFolderBrowsing(_root).Reach);
    }
}
