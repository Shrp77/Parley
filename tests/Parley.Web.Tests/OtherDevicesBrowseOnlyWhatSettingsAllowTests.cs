using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Parley.Configuration;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>
/// That a device other than this machine browses only the folders Settings allows it, judged by the console, and may only
/// narrow that limit.
/// </summary>
/// <remarks>
/// <b>The owner, exchange #119:</b> the person reaches the console from a tablet through Tailscale, and whoever else can reach
/// that name sees what the folder dialog lists. A forwarder's header is what marks a request as from another device here; a
/// browser on this machine sends none.
/// </remarks>
[Integration]
public sealed partial class OtherDevicesBrowseOnlyWhatSettingsAllowTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("parley-browse-root").FullName;

    private readonly string _disk = Directory.CreateTempSubdirectory("parley-browse-disk").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("""name="__RequestVerificationToken"[^>]*value="([^"]+)""")]
    private static partial Regex Token();

    private string Allowed => Path.Combine(_disk, "allowed");

    private string Outside => Path.Combine(_disk, "outside");

    public OtherDevicesBrowseOnlyWhatSettingsAllowTests()
    {
        Directory.CreateDirectory(Path.Combine(Allowed, "repo-a"));
        Directory.CreateDirectory(Path.Combine(Outside, "secret"));
    }

    public void Dispose()
    {
        foreach (var folder in new[] { _root, _disk })
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private void Save(FolderReach reach, params string[] folders) =>
        Assert.Null(ParleySettings.WriteFolderBrowsing(_root, new FolderBrowsing(reach, folders)));

    private static HttpClient Client(RoadmapConsole console, bool otherDevice)
    {
        var client = console.CreateClient();

        if (otherDevice)
        {
            client.DefaultRequestHeaders.Add("X-Forwarded-For", "100.64.0.7");
        }

        return client;
    }

    private async Task<JsonElement> FoldersAsync(bool otherDevice, string path)
    {
        using var console = new RoadmapConsole { Root = _root };
        using var client = Client(console, otherDevice);

        var body = await client.GetStringAsync(new Uri("/?handler=Folders&path=" + Uri.EscapeDataString(path), UriKind.Relative), Ct);

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static List<string> Listed(JsonElement answer) =>
        [.. answer.GetProperty("folders").EnumerateArray().Select(folder => folder.GetProperty("full").GetString()!)];

    [Fact]
    public async Task Another_device_starts_from_the_allowed_folders_and_not_the_drives()
    {
        Save(FolderReach.Inside, Allowed);

        var top = await FoldersAsync(otherDevice: true, string.Empty);

        Assert.True(top.GetProperty("limited").GetBoolean());
        Assert.Equal([Allowed], Listed(top));
        Assert.Equal([Allowed], top.GetProperty("places").EnumerateArray().Select(place => place.GetProperty("path").GetString()));
    }

    [Fact]
    public async Task Another_device_is_refused_a_folder_outside_and_sees_nothing_of_it()
    {
        Save(FolderReach.Inside, Allowed);

        var answer = await FoldersAsync(otherDevice: true, Outside);

        Assert.Empty(Listed(answer));
        Assert.Equal(FolderLimit.Outside, answer.GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_name_that_climbs_out_of_an_allowed_folder_is_outside()
    {
        Save(FolderReach.Inside, Allowed);

        var answer = await FoldersAsync(otherDevice: true, Path.Combine(Allowed, "..", "outside"));

        Assert.Empty(Listed(answer));
        Assert.Equal(FolderLimit.Outside, answer.GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_folder_whose_name_starts_like_an_allowed_one_is_outside()
    {
        Directory.CreateDirectory(Allowed + "-not");
        Save(FolderReach.Inside, Allowed);

        var answer = await FoldersAsync(otherDevice: true, Allowed + "-not");

        Assert.Equal(FolderLimit.Outside, answer.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Inside_an_allowed_folder_it_lists_and_goes_up_no_further_than_the_list_of_them()
    {
        Save(FolderReach.Inside, Allowed);

        var top = await FoldersAsync(otherDevice: true, Allowed);

        Assert.Equal([Path.Combine(Allowed, "repo-a")], Listed(top));
        Assert.Equal(string.Empty, top.GetProperty("parent").GetString());

        var trail = top.GetProperty("crumbs").EnumerateArray().ToList();
        Assert.Equal(Allowed, trail[^1].GetProperty("full").GetString());
        Assert.False(trail[^1].GetProperty("locked").GetBoolean());
        Assert.All(trail[..^1], step =>
        {
            Assert.True(step.GetProperty("locked").GetBoolean());
            Assert.Equal(string.Empty, step.GetProperty("full").GetString());
        });

        var inner = await FoldersAsync(otherDevice: true, Path.Combine(Allowed, "repo-a"));
        Assert.Equal(Allowed, inner.GetProperty("parent").GetString());
    }

    [Fact]
    public async Task With_browsing_turned_off_another_device_is_listed_nothing()
    {
        Save(FolderReach.Nowhere);

        var top = await FoldersAsync(otherDevice: true, string.Empty);
        var inside = await FoldersAsync(otherDevice: true, Allowed);

        Assert.Empty(Listed(top));
        Assert.Equal(FolderLimit.TurnedOff, top.GetProperty("error").GetString());
        Assert.Empty(Listed(inside));
        Assert.Equal(FolderLimit.TurnedOff, inside.GetProperty("error").GetString());
    }

    [Fact]
    public async Task With_browsing_turned_off_the_page_offers_no_Browse_and_no_folder_search()
    {
        Save(FolderReach.Nowhere);

        using var console = new RoadmapConsole { Root = _root };
        using var other = Client(console, otherDevice: true);
        using var here = Client(console, otherDevice: false);

        var page = await other.GetStringAsync(new Uri("/?tab=agents&project=" + RoadmapConsole.Project, UriKind.Relative), Ct);
        var local = await here.GetStringAsync(new Uri("/?tab=agents&project=" + RoadmapConsole.Project, UriKind.Relative), Ct);

        Assert.Contains("data-browsing=\"off\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Every repository in a folder", page, StringComparison.Ordinal);
        Assert.DoesNotContain("data-browsing=\"off\"", local, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Anywhere_lets_another_device_browse_as_this_machine_does()
    {
        Save(FolderReach.Anywhere);

        var answer = await FoldersAsync(otherDevice: true, Outside);

        Assert.False(answer.GetProperty("limited").GetBoolean());
        Assert.Equal([Path.Combine(Outside, "secret")], Listed(answer));
    }

    [Fact]
    public async Task This_machine_is_never_limited()
    {
        Save(FolderReach.Nowhere);

        var answer = await FoldersAsync(otherDevice: false, Outside);

        Assert.False(answer.GetProperty("limited").GetBoolean());
        Assert.Equal([Path.Combine(Outside, "secret")], Listed(answer));
    }

    [Theory]
    [InlineData("Forwarded", "for=100.64.0.7")]
    [InlineData("X-Forwarded-Host", "matrix.example.ts.net")]
    [InlineData("Tailscale-User-Login", "someone@example.com")]
    public async Task Any_forwarders_header_marks_another_device(string header, string value)
    {
        Save(FolderReach.Nowhere);

        using var console = new RoadmapConsole { Root = _root };
        using var client = console.CreateClient();
        client.DefaultRequestHeaders.Add(header, value);

        var body = await client.GetStringAsync(new Uri("/?handler=Folders&path=" + Uri.EscapeDataString(Outside), UriKind.Relative), Ct);

        Assert.Equal(FolderLimit.TurnedOff, JsonDocument.Parse(body).RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Searching_a_folder_outside_for_repositories_is_refused_to_another_device()
    {
        Directory.CreateDirectory(Path.Combine(Outside, "secret", ".git"));
        Save(FolderReach.Inside, Allowed);

        using var console = new RoadmapConsole { Root = _root };
        using var client = Client(console, otherDevice: true);

        var page = await client.GetStringAsync(
            new Uri($"/Projects/Enrol?project={RoadmapConsole.Project}&folder={Uri.EscapeDataString(Outside)}", UriKind.Relative), Ct);

        Assert.Contains(WebUtility.HtmlEncode(FolderLimit.Outside), page, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_repository_typed_outside_is_refused_to_another_device()
    {
        Directory.CreateDirectory(Path.Combine(Outside, "secret", ".git"));
        Save(FolderReach.Inside, Allowed);

        using var console = new RoadmapConsole { Root = _root };
        using var client = Client(console, otherDevice: true);

        var page = await client.GetStringAsync(
            new Uri($"/Projects/Enrol?project={RoadmapConsole.Project}&workspace={Uri.EscapeDataString(Path.Combine(Outside, "secret"))}&role=secret", UriKind.Relative), Ct);

        Assert.Contains(WebUtility.HtmlEncode(FolderLimit.Outside), page, StringComparison.Ordinal);
    }

    private static KeyValuePair<string, string> F(string name, string value) => new(name, value);

    private static async Task<string> PostSettingsAsync(HttpClient client, params KeyValuePair<string, string>[] fields)
    {
        var page = await client.GetStringAsync(new Uri("/Settings", UriKind.Relative), Ct);
        using var form = new FormUrlEncodedContent(
            [new("__RequestVerificationToken", Token().Match(page).Groups[1].Value), .. fields]);

        using var response = await client.PostAsync(new Uri("/Settings?handler=Browsing", UriKind.Relative), form, Ct);

        return await response.Content.ReadAsStringAsync(Ct);
    }

    [Fact]
    public async Task Another_device_cannot_widen_the_limit()
    {
        Save(FolderReach.Inside, Allowed);

        using var console = new RoadmapConsole { Root = _root };
        using var client = Client(console, otherDevice: true);

        var anywhere = await PostSettingsAsync(client, F("Allow", "anywhere"));
        var another = await PostSettingsAsync(client, F("Allow", "inside"), F("Folders", Allowed), F("Folders", Outside));
        var added = await PostSettingsAsync(client, F("Allow", "inside"), F("Folders", Allowed), F("NewFolder", Outside));

        Assert.Contains("narrow this, not widen it", anywhere, StringComparison.Ordinal);
        Assert.Contains("narrow this, not widen it", another, StringComparison.Ordinal);
        Assert.Contains("added only on this machine", added, StringComparison.Ordinal);
        Assert.Equal(new FolderBrowsing(FolderReach.Inside, [Allowed]).Reach, ParleySettings.ReadFolderBrowsing(_root).Reach);
        Assert.Equal([Allowed], ParleySettings.ReadFolderBrowsing(_root).Folders!);
    }

    [Fact]
    public async Task Another_device_may_narrow_the_limit()
    {
        Save(FolderReach.Inside, Allowed, Outside);

        using var console = new RoadmapConsole { Root = _root };
        using var client = Client(console, otherDevice: true);

        var dropped = await PostSettingsAsync(client, F("Allow", "inside"), F("Folders", Allowed), F("Folders", Outside), F("Drop", Outside));

        Assert.Contains("Saved.", dropped, StringComparison.Ordinal);
        Assert.Equal([Allowed], ParleySettings.ReadFolderBrowsing(_root).Folders!);

        var off = await PostSettingsAsync(client, F("Allow", "nowhere"), F("Folders", Allowed));

        Assert.Contains("Saved.", off, StringComparison.Ordinal);
        Assert.Equal(FolderReach.Nowhere, ParleySettings.ReadFolderBrowsing(_root).Reach);

        var back = await PostSettingsAsync(client, F("Allow", "inside"), F("Folders", Allowed));

        Assert.Contains("narrow this, not widen it", back, StringComparison.Ordinal);
        Assert.Equal(FolderReach.Nowhere, ParleySettings.ReadFolderBrowsing(_root).Reach);
    }

    [Fact]
    public async Task This_machine_may_widen_it_and_add_a_folder()
    {
        Save(FolderReach.Nowhere);

        using var console = new RoadmapConsole { Root = _root };
        using var client = Client(console, otherDevice: false);

        var added = await PostSettingsAsync(client, F("Allow", "inside"), F("NewFolder", Outside));

        Assert.Contains("Saved.", added, StringComparison.Ordinal);
        Assert.Equal(FolderReach.Inside, ParleySettings.ReadFolderBrowsing(_root).Reach);
        Assert.Equal([Outside], ParleySettings.ReadFolderBrowsing(_root).Folders!);
    }

    [Fact]
    public async Task The_page_says_where_the_person_is()
    {
        using var console = new RoadmapConsole { Root = _root };
        using var other = Client(console, otherDevice: true);
        using var here = Client(console, otherDevice: false);

        Assert.Contains("You're on another device", await other.GetStringAsync(new Uri("/Settings", UriKind.Relative), Ct), StringComparison.Ordinal);
        Assert.Contains("itself.</strong> Browsing here is never limited", await here.GetStringAsync(new Uri("/Settings", UriKind.Relative), Ct), StringComparison.Ordinal);
    }
}
