using System.Text.Json;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>
/// That the folder dialog is sent every name and path it draws neutralised, and the path itself only to ask for again.
/// </summary>
/// <remarks>
/// <b>Found by review, gate round 2 on #129.</b> The list drew a folder's name neutralised, but the trail, the chosen path,
/// the tooltips and the list's label drew the path as it was, so a folder an agent named with a right-to-left override
/// reordered the path the person was about to enrol.
/// </remarks>
[Integration]
public sealed class FolderDialogDrawsPathsNeutralisedTests : IDisposable
{
    private static readonly string Override = ((char)0x202E).ToString();

    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-folders-" + Guid.NewGuid().ToString("N"));

    public FolderDialogDrawsPathsNeutralisedTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static async Task<JsonDocument> FoldersAsync(string path)
    {
        using var console = new TranscriptConsole();
        using var client = console.CreateClient();

        var body = await client.GetStringAsync(
            new Uri("/?handler=Folders&path=" + Uri.EscapeDataString(path), UriKind.Relative),
            TestContext.Current.CancellationToken);

        return JsonDocument.Parse(body);
    }

    [Fact]
    public async Task A_folder_named_with_an_override_is_drawn_without_it_and_asked_for_as_it_is()
    {
        var odd = Path.Combine(_root, "gpj" + Override + "exe");
        Directory.CreateDirectory(Path.Combine(odd, "inner"));

        using var inside = await FoldersAsync(odd);
        var answer = inside.RootElement;

        Assert.Equal(odd, answer.GetProperty("path").GetString());
        Assert.DoesNotContain(Override, answer.GetProperty("shown").GetString(), StringComparison.Ordinal);

        var trail = answer.GetProperty("crumbs").EnumerateArray().ToList();
        Assert.Equal(odd, trail[^1].GetProperty("full").GetString());
        Assert.All(trail, step => Assert.DoesNotContain(Override, step.GetProperty("name").GetString(), StringComparison.Ordinal));
        Assert.Equal("gpj exe", trail[^1].GetProperty("name").GetString());
        Assert.Equal(Path.GetPathRoot(odd), trail[0].GetProperty("full").GetString());

        using var above = await FoldersAsync(_root);
        var folder = Assert.Single(above.RootElement.GetProperty("folders").EnumerateArray());

        Assert.Equal(odd, folder.GetProperty("full").GetString());
        Assert.DoesNotContain(Override, folder.GetProperty("shownFull").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Override, folder.GetProperty("name").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_path_that_fails_is_drawn_neutralised_too()
    {
        var missing = Path.Combine(_root, "no" + Override + "where");

        using var answer = await FoldersAsync(missing);

        Assert.Equal(missing, answer.RootElement.GetProperty("path").GetString());
        Assert.DoesNotContain(Override, answer.RootElement.GetProperty("shown").GetString(), StringComparison.Ordinal);
        Assert.Equal("There is no such folder.", answer.RootElement.GetProperty("error").GetString());
    }

    [Theory]
    [InlineData("src")]
    [InlineData("C:src")]
    [InlineData(@"\src")]
    // Rooted on Windows but resolved against the console's own drive or folder there; relative everywhere else.
    public async Task A_path_that_is_not_whole_is_refused_rather_than_read_against_the_consoles_own_folder(string typed)
    {
        using var answer = await FoldersAsync(typed);

        Assert.StartsWith("Type the whole path", answer.RootElement.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Empty(answer.RootElement.GetProperty("folders").EnumerateArray());
    }
}
