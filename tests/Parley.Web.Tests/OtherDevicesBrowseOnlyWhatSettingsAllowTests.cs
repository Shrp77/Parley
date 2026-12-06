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
        Assert.Contains("Folders can be added only on", added, StringComparison.Ordinal);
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

    /// <summary>A link at <paramref name="link"/> to <paramref name="target"/>: a junction on Windows, which needs no
    /// privilege, and a symbolic link elsewhere.</summary>
    private static void Link(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);

            return;
        }

        using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        })!;
        mklink.WaitForExit();
        Assert.Equal(0, mklink.ExitCode);
    }

    [Fact]
    public async Task A_repository_reached_through_a_link_to_outside_is_never_offered_to_another_device()
    {
        // Review, lens 1 run 1 on 30c92fc5: the folder search judged the folder searched and followed a link inside it to a
        // repository outside, which could then be ticked and enrolled.
        Directory.CreateDirectory(Path.Combine(Outside, "secret", ".git"));
        Directory.CreateDirectory(Path.Combine(Allowed, "repo-a", ".git"));
        Link(Path.Combine(Allowed, "linked"), Path.Combine(Outside, "secret"));
        Save(FolderReach.Inside, Allowed);

        using var console = new RoadmapConsole { Root = _root };
        using var client = Client(console, otherDevice: true);

        var page = await client.GetStringAsync(
            new Uri($"/Projects/Enrol?project={RoadmapConsole.Project}&folder={Uri.EscapeDataString(Allowed)}", UriKind.Relative), Ct);
        var listed = await FoldersAsync(otherDevice: true, Allowed);

        Assert.Contains("repo-a", page, StringComparison.Ordinal);
        Assert.DoesNotContain("linked", page, StringComparison.Ordinal);
        Assert.DoesNotContain(Path.Combine(Allowed, "linked"), Listed(listed));
    }

    [Fact]
    public async Task With_browsing_turned_off_a_typed_repository_is_still_held_to_the_folders()
    {
        // Review, lens 3 run 1 on 30c92fc5: Not at all, which another device may choose as the narrowest, let it enrol a
        // typed repository anywhere, which Only inside refuses.
        Directory.CreateDirectory(Path.Combine(Outside, "secret", ".git"));
        Directory.CreateDirectory(Path.Combine(Allowed, "repo-a", ".git"));
        Save(FolderReach.Nowhere, Allowed);

        using var console = new RoadmapConsole { Root = _root };
        using var client = Client(console, otherDevice: true);

        var outside = await client.GetStringAsync(
            new Uri($"/Projects/Enrol?project={RoadmapConsole.Project}&workspace={Uri.EscapeDataString(Path.Combine(Outside, "secret"))}&role=secret", UriKind.Relative), Ct);
        var inside = await client.GetStringAsync(
            new Uri($"/Projects/Enrol?project={RoadmapConsole.Project}&workspace={Uri.EscapeDataString(Path.Combine(Allowed, "repo-a"))}&role=repo-a", UriKind.Relative), Ct);

        Assert.Contains(WebUtility.HtmlEncode(FolderLimit.Outside), outside, StringComparison.Ordinal);
        Assert.DoesNotContain(WebUtility.HtmlEncode(FolderLimit.Outside), inside, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(FolderReach.Nowhere)]
    [InlineData(FolderReach.Anywhere)]
    public async Task Another_device_cannot_plant_a_folder_under_any_reach(FolderReach saved)
    {
        // Review, lens 1 run 1 on 30c92fc5: the posted list was checked only when both reaches were Only inside, so a folder
        // planted under Not at all or Anywhere was kept once the person picked Only inside.
        Save(saved, Allowed);

        using var console = new RoadmapConsole { Root = _root };
        using var client = Client(console, otherDevice: true);

        var planted = await PostSettingsAsync(client, F("Allow", "nowhere"), F("Folders", Allowed), F("Folders", Outside));

        Assert.Contains("narrow this, not widen it", planted, StringComparison.Ordinal);
        Assert.Equal([Allowed], ParleySettings.ReadFolderBrowsing(_root).Folders!);
    }

    [Fact]
    public async Task Ticking_a_repository_reached_through_a_link_to_outside_enrols_nothing()
    {
        // Review, lens 3 run 2 on 6a3a9695: only the listing was held, so the filter on the ticked POST could go unnoticed.
        Directory.CreateDirectory(Path.Combine(Outside, "secret", ".git"));
        Directory.CreateDirectory(Path.Combine(Allowed, "repo-a", ".git"));
        var linked = Path.Combine(Allowed, "linked");
        Link(linked, Path.Combine(Outside, "secret"));
        Save(FolderReach.Inside, Allowed);

        using var console = new RoadmapConsole { Root = _root };
        using var client = Client(console, otherDevice: true);

        var page = await client.GetStringAsync(
            new Uri($"/Projects/Enrol?project={RoadmapConsole.Project}&folder={Uri.EscapeDataString(Allowed)}", UriKind.Relative), Ct);
        using var form = new FormUrlEncodedContent(
        [
            F("__RequestVerificationToken", Token().Match(page).Groups[1].Value),
            F("Project", RoadmapConsole.Project),
            F("Folder", Allowed),
            F("Chosen", linked),
        ]);
        using var response = await client.PostAsync(new Uri("/Projects/Enrol?handler=Apply", UriKind.Relative), form, Ct);
        var answer = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Nothing was ticked, so nothing was enrolled.", answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_device_cannot_enrol_the_default_folder_itself_and_so_move_it_up()
    {
        // Review, lens 2 run 3 on 2543d788: with no folder saved, the limit is the folder holding the agents. That folder
        // was itself inside the limit, so when it is a repository another device could enrol it, and the folder above it
        // became the limit, and so on up.
        Directory.CreateDirectory(Path.Combine(Allowed, ".git"));
        Directory.CreateDirectory(Path.Combine(Allowed, "repo-a", ".git"));
        Directory.CreateDirectory(Path.Combine(Allowed, "repo-b", ".git"));

        File.WriteAllText(
            Path.Combine(_root, NodeCatalogue.DefaultFileName),
            new System.Text.Json.Nodes.JsonObject
            {
                ["agents"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["5b0e6c2a-8d41-4f3e-9a17-2c6d8e4f1a90"] = new System.Text.Json.Nodes.JsonObject
                    {
                        ["name"] = "orders",
                        ["command"] = "claude",
                        ["workspace"] = Path.Combine(Allowed, "repo-a"),
                        ["projects"] = new System.Text.Json.Nodes.JsonObject(),
                    },
                    ["7c1f9e3b-2a64-4d8b-b05e-3f7a1c9d2e48"] = new System.Text.Json.Nodes.JsonObject
                    {
                        ["name"] = "billing",
                        ["command"] = "claude",
                        ["workspace"] = Path.Combine(Allowed, "repo-b"),
                        ["projects"] = new System.Text.Json.Nodes.JsonObject(),
                    },
                },
            }.ToJsonString());

        using var console = new RoadmapConsole { Root = _root };
        using var phone = Client(console, otherDevice: true);
        using var desk = Client(console, otherDevice: false);

        var top = $"/Projects/Enrol?project={RoadmapConsole.Project}&workspace={Uri.EscapeDataString(Allowed)}&role=allowed";
        var fromPhone = await phone.GetStringAsync(new Uri(top, UriKind.Relative), Ct);
        var fromDesk = await desk.GetStringAsync(new Uri(top, UriKind.Relative), Ct);
        var inside = await phone.GetStringAsync(
            new Uri($"/Projects/Enrol?project={RoadmapConsole.Project}&workspace={Uri.EscapeDataString(Path.Combine(Allowed, "repo-a"))}&role=repo-a", UriKind.Relative), Ct);

        Assert.Contains(WebUtility.HtmlEncode(FolderLimit.AtTheDefault), fromPhone, StringComparison.Ordinal);
        Assert.DoesNotContain(WebUtility.HtmlEncode(FolderLimit.AtTheDefault), fromDesk, StringComparison.Ordinal);
        Assert.DoesNotContain(WebUtility.HtmlEncode(FolderLimit.AtTheDefault), inside, StringComparison.Ordinal);
        Assert.DoesNotContain(WebUtility.HtmlEncode(FolderLimit.Outside), inside, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_default_folder_is_where_the_agents_really_are_whatever_link_named_them()
    {
        // Review, lens 2 run 2 on 6a3a9695: the folder holding the agents was worked out from their paths as written, so one
        // repository registered through a link (Windows' `My Documents` is one) and another written plainly shared only the
        // folder above both, and everything in it became browsable from another device.
        Directory.CreateDirectory(Path.Combine(Allowed, "repo-b"));
        var alias = Path.Combine(_disk, "alias");
        Link(alias, Allowed);

        File.WriteAllText(
            Path.Combine(_root, NodeCatalogue.DefaultFileName),
            new System.Text.Json.Nodes.JsonObject
            {
                ["agents"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["5b0e6c2a-8d41-4f3e-9a17-2c6d8e4f1a90"] = new System.Text.Json.Nodes.JsonObject
                    {
                        ["name"] = "orders",
                        ["command"] = "claude",
                        ["workspace"] = Path.Combine(Allowed, "repo-a"),
                        ["projects"] = new System.Text.Json.Nodes.JsonObject(),
                    },
                    ["7c1f9e3b-2a64-4d8b-b05e-3f7a1c9d2e48"] = new System.Text.Json.Nodes.JsonObject
                    {
                        ["name"] = "billing",
                        ["command"] = "claude",
                        ["workspace"] = Path.Combine(alias, "repo-b"),
                        ["projects"] = new System.Text.Json.Nodes.JsonObject(),
                    },
                },
            }.ToJsonString());

        var outside = await FoldersAsync(otherDevice: true, Outside);
        var start = await FoldersAsync(otherDevice: true, string.Empty);

        Assert.Equal(FolderLimit.Outside, outside.GetProperty("error").GetString());
        // Where it really leads: on macOS the temp folder is itself reached through a link.
        Assert.EndsWith(Path.DirectorySeparatorChar + "allowed", Assert.Single(Listed(start)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Up_from_an_allowed_folder_inside_another_goes_to_the_one_holding_it()
    {
        var inner = Path.Combine(Allowed, "repo-a");
        Save(FolderReach.Inside, Allowed, inner);

        var answer = await FoldersAsync(otherDevice: true, inner);

        Assert.Equal(Allowed, answer.GetProperty("parent").GetString());
    }
}
