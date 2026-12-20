using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Parley.Client;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>Moving an agent's repository from the web console, and an agent whose folder is missing (feature 067).</summary>
[Integration]
public sealed partial class MovingOnTheWebTests
{
    private const string Steps = "/Projects/Move?project=shop&agent=billing@devbox&steps=true";
    private const string Page = "/Projects/Agent?project=shop&agent=billing@devbox";
    private const string Safe = "It is safe to move";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Utc(DateTimeOffset at) => at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static Wire.RegistryRow Billing(Wire.MoveStep step = Wire.MoveStep.Unspecified, string folder = "C:/src/billing") => new()
    {
        Name = "billing@devbox", Adapter = "mcp", Tier = Wire.AgentTier.Full, Status = Wire.AgentStatus.Active, Workspace = folder,
        Presence = Wire.AgentPresence.Startable, TurnsReported = true, LastTurnEndedUtc = Utc(DateTimeOffset.UtcNow.AddHours(-2)),
        FrozenUtc = step == Wire.MoveStep.Unspecified ? string.Empty : Utc(DateTimeOffset.UtcNow),
        Move = step == Wire.MoveStep.Unspecified ? null : new Wire.AgentMove { StartedUtc = Utc(DateTimeOffset.UtcNow), From = "C:/src/billing", Step = step },
    };

    private static void Both(TwoProjects console, Wire.RegistryRow shop, Wire.RegistryRow warehouse)
    {
        console.Shop.Registry.Clear();
        console.Warehouse.Registry.Clear();
        console.Shop.Registry.Add(shop);
        console.Warehouse.Registry.Add(warehouse);
    }

    private static async Task<string> GetAsync(HttpClient client, string page) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(new Uri(page, UriKind.Relative), Ct));

    private static async Task<HttpResponseMessage> PressAsync(HttpClient client, string page, string act)
    {
        var token = Token().Match(await client.GetStringAsync(new Uri(page, UriKind.Relative), Ct)).Groups[1].Value;

        return await client.PostAsync(
            new Uri(page, UriKind.Relative), new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("do", act)]), Ct);
    }

    [Fact]
    public async Task The_agents_page_offers_it_and_starting_it_starts_it_in_every_project()
    {
        using var console = new TwoProjects();
        Both(console, Billing(), Billing());
        using var client = console.CreateClient();

        Assert.Contains("/Projects/Move?project=shop&agent=billing%40devbox", await GetAsync(client, Page), StringComparison.Ordinal);

        var before = await GetAsync(client, "/Projects/Move?project=shop&agent=billing@devbox");

        Assert.Contains("Parley does not move the folder: you do.", before, StringComparison.Ordinal);
        Assert.Contains("Nothing starts it in shop or warehouse", before, StringComparison.Ordinal);
        Assert.Empty(console.Shop.RepositoryMoves);

        using var answer = await PressAsync(client, "/Projects/Move?project=shop&agent=billing@devbox", "start");
        var steps = WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync(Ct));

        Assert.Equal([("start", "billing@devbox")], console.Shop.RepositoryMoves);
        Assert.Equal([("start", "billing@devbox")], console.Warehouse.RepositoryMoves);
        Assert.Contains("steps=true", answer.RequestMessage!.RequestUri!.Query, StringComparison.Ordinal);
        Assert.Contains("Don’t move the folder yet", steps, StringComparison.Ordinal);
        Assert.DoesNotContain(Safe, steps, StringComparison.Ordinal);
        Assert.DoesNotContain("data-runner-command>", steps, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_the_agent_has_left_on_its_machine_is_not_asked_and_does_not_keep_the_folder_from_being_safe()
    {
        using var console = new TwoProjects();
        var left = Billing();
        left.NotStartedHere = true;
        Both(console, Billing(), left);
        using var client = console.CreateClient();

        Assert.DoesNotContain("warehouse", Regex.Match(
            await GetAsync(client, "/Projects/Move?project=shop&agent=billing@devbox"), "Nothing starts it in[^.]*").Value, StringComparison.Ordinal);

        using var answer = await PressAsync(client, "/Projects/Move?project=shop&agent=billing@devbox", "start");
        Assert.True(answer.IsSuccessStatusCode);
        Assert.Single(console.Shop.RepositoryMoves);
        Assert.Empty(console.Warehouse.RepositoryMoves);

        Both(console, Billing(Wire.MoveStep.Safe), left);
        await console.ReadAgainAsync(Ct);
        Assert.Contains(Safe, await GetAsync(client, Steps), StringComparison.Ordinal);

        // Where it has gone from, there is nothing to move, and the page says what to do instead.
        Both(console, Billing(), left);
        await console.ReadAgainAsync(Ct);
        Assert.DoesNotContain("/Projects/Move?", await GetAsync(client, "/Projects/Agent?project=warehouse&agent=billing@devbox"), StringComparison.Ordinal);
        Assert.Contains("retire it here", await GetAsync(client, "/Projects/Move?project=warehouse&agent=billing@devbox"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_project_that_refuses_is_named_and_the_folder_is_not_said_to_be_safe()
    {
        using var console = new TwoProjects();
        Both(console, Billing(), Billing());
        console.Warehouse.FailsOn = "StartMove";
        console.Warehouse.RefusesWith = "'devbox' is not connected.";
        using var client = console.CreateClient();

        using var answer = await PressAsync(client, "/Projects/Move?project=shop&agent=billing@devbox", "start");
        var said = WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync(Ct));

        Assert.Contains("The move has started, but not everywhere. warehouse: 'devbox' is not connected.", said, StringComparison.Ordinal);
        Assert.DoesNotContain(Safe, said, StringComparison.Ordinal);

        // Stopped in the one it did start in, which is not enough, and the way to start the other is there.
        Both(console, Billing(Wire.MoveStep.Safe), Billing());
        await console.ReadAgainAsync(Ct);
        said = await GetAsync(client, Steps);

        Assert.Contains("The move has not started in warehouse.", said, StringComparison.Ordinal);
        Assert.Contains("value=\"start-there\" class=\"tonal\">Start it there too", said, StringComparison.Ordinal);
        Assert.DoesNotContain(Safe, said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Once_safe_every_page_says_so_and_the_steps_give_the_command()
    {
        using var console = new TwoProjects();
        Both(console, Billing(Wire.MoveStep.Safe), Billing(Wire.MoveStep.Safe));
        using var client = console.CreateClient();

        var steps = await GetAsync(client, Steps);

        Assert.Contains("It is safe to move the folder now", steps, StringComparison.Ordinal);
        Assert.Contains("data-runner-command>", steps, StringComparison.Ordinal);
        Assert.Contains("name=\"parley-reload\" content=\"5\"", steps, StringComparison.Ordinal);

        // Its own page says it once, and every other page says it in a banner that leads there.
        Assert.DoesNotContain("data-move-banner", steps, StringComparison.Ordinal);
        Assert.Contains("data-move-banner=\"moving@billing@devbox\"", await GetAsync(client, "/Projects/Settings?project=warehouse"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_whose_file_cannot_be_read_keeps_the_folder_from_being_safe_and_is_said_before_and_after_the_start()
    {
        // Review, lens 2 run 4 on fa026562: its broker goes on serving and can start the agent, and nothing said that it was left out.
        using var console = new TwoProjects { WarehouseUnlisted = "projects/warehouse/project.json is not valid JSON." };
        Both(console, Billing(), Billing());
        using var client = console.CreateClient();

        Assert.Contains(
            "A project can’t be read just now, so the move can’t start there.",
            await GetAsync(client, "/Projects/Move?project=shop&agent=billing@devbox"), StringComparison.Ordinal);

        using var answer = await PressAsync(client, "/Projects/Move?project=shop&agent=billing@devbox", "start");

        Assert.Contains(
            "The move has started, but not everywhere. A project: projects/warehouse/project.json is not valid JSON.",
            WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);

        Both(console, Billing(Wire.MoveStep.Safe), Billing());
        await console.ReadAgainAsync(Ct);
        var steps = await GetAsync(client, Steps);

        Assert.Contains("Don’t move the folder yet", steps, StringComparison.Ordinal);
        Assert.Contains("A project can’t be read just now.", steps, StringComparison.Ordinal);
        Assert.DoesNotContain(Safe, steps, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_agent_put_right_is_no_longer_said_to_be_missing_its_folder_while_another_project_cannot_be_read(bool warehouseUnlisted)
    {
        // Review, lenses 1 and 3 run 5 on 026b427e: every banner stayed for as long as any other project's file could not be read.
        using var console = new TwoProjects { WarehouseUnlisted = warehouseUnlisted ? "projects/warehouse/project.json is not valid JSON." : null };
        var gone = Billing();
        gone.SetupProblem = new Wire.SetupProblem { Kind = Wire.SetupProblemKind.FolderMissing, Path = "C:/src/billing" };
        console.Shop.Registry.Add(gone);
        using var client = console.CreateClient();

        Assert.Contains("is not where it was", await GetAsync(client, Page), StringComparison.Ordinal);

        var right = Billing(folder: "D:/work/billing");
        right.SetupRight = true;
        console.Shop.Registry.Clear();
        console.Shop.Registry.Add(right);
        await console.ReadAgainAsync(Ct);

        Assert.DoesNotContain("is not where it was", await GetAsync(client, Page), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelling_the_move_of_an_agent_frozen_before_it_says_that_it_is_still_frozen()
    {
        using var console = new TwoProjects();
        var frozen = Billing(Wire.MoveStep.Safe);
        frozen.Move.StaysFrozen = true;
        Both(console, Billing(Wire.MoveStep.Safe), frozen);
        using var client = console.CreateClient();

        using var answer = await PressAsync(client, Steps, "cancel");

        Assert.Contains(
            "The move is cancelled. You froze billing in warehouse before the move, and it is still frozen there.",
            WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task While_it_waits_for_a_turn_only_the_agents_own_page_and_row_say_so_and_nothing_offers_unfreeze()
    {
        using var console = new TwoProjects();
        Both(console, Billing(Wire.MoveStep.Stopping), Billing(Wire.MoveStep.Stopping));
        using var client = console.CreateClient();

        Assert.DoesNotContain("data-move-banner", await GetAsync(client, "/Projects/Settings?project=shop"), StringComparison.Ordinal);

        foreach (var page in new[] { Page, "/?tab=agents&handler=AgentTable" })
        {
            var said = await GetAsync(client, page);

            Assert.Matches("don’t move its folder yet[:,] waiting for it to stop", said);
            Assert.Contains("See the steps", said, StringComparison.Ordinal);
            Assert.DoesNotContain("action=unfreeze", said, StringComparison.Ordinal);
            Assert.DoesNotContain("action=start", said, StringComparison.Ordinal);
            Assert.DoesNotContain("❄", said, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Once_the_command_has_been_run_the_steps_lead_to_the_agents_page_which_says_it_is_done()
    {
        using var console = new TwoProjects();
        Both(console, Billing(Wire.MoveStep.Safe), Billing(Wire.MoveStep.Safe));
        using var client = console.CreateClient();
        _ = await GetAsync(client, Steps);

        Both(console, Billing(folder: "D:/work/billing"), Billing(folder: "D:/work/billing"));
        await console.ReadAgainAsync(Ct);

        using var answer = await client.GetAsync(new Uri(Steps, UriKind.Relative), Ct);

        Assert.Equal("/Projects/Agent", answer.RequestMessage!.RequestUri!.AbsolutePath);
        Assert.Contains(
            "<strong>The move is done.</strong> billing works from D:/work/billing now, in shop and warehouse.",
            WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync(Ct)),
            StringComparison.Ordinal);

        // Sent on by the page's own timer, nobody came to the console.
        using var byTimer = await client.GetAsync(new Uri(Steps + "&reloaded=1", UriKind.Relative), Ct);
        Assert.Contains("reloaded=1", byTimer.RequestMessage!.RequestUri!.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelling_reaches_every_project_and_is_never_said_to_be_a_move_that_is_done()
    {
        using var console = new TwoProjects();
        Both(console, Billing(Wire.MoveStep.Safe), Billing(Wire.MoveStep.Safe));
        using var client = console.CreateClient();

        using var answer = await PressAsync(client, Steps, "cancel");

        Assert.Contains(
            "The move is cancelled. billing can start again.",
            WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync(Ct)),
            StringComparison.Ordinal);
        Assert.Equal([("cancel", "billing@devbox")], console.Shop.RepositoryMoves);
        Assert.Equal([("cancel", "billing@devbox")], console.Warehouse.RepositoryMoves);
        Assert.DoesNotContain("The move is done", await GetAsync(client, Page), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelling_from_a_project_that_cannot_be_read_cancels_it_in_the_others_and_names_that_one()
    {
        // Review, lenses 1 and 3 run 14 on 4ec4b92e: asked in a project that is down, the cancel reached none.
        using var console = new TwoProjects();
        Both(console, Billing(Wire.MoveStep.Safe), Billing(Wire.MoveStep.Safe));
        using var client = console.CreateClient();
        _ = await GetAsync(client, Steps);
        var token = Token().Match(await client.GetStringAsync(new Uri(Steps, UriKind.Relative), Ct)).Groups[1].Value;

        // Down since the page was read, so only the press itself can find it so.
        console.Shop.FailsOn = "DescribeRegistry";

        using var answer = await client.PostAsync(
            new Uri(Steps, UriKind.Relative), new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("do", "cancel")]), Ct);
        var said = WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync(Ct));

        Assert.Equal([("cancel", "billing@devbox")], console.Warehouse.RepositoryMoves);
        Assert.Contains("cancelled, but not everywhere", said, StringComparison.Ordinal);
        Assert.Contains("shop:", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_move_cancelled_while_another_project_is_down_can_be_started_again_from_the_same_page()
    {
        // Review, lens 1 run 17 on c2f79bf2: its Start was taken for "there too" of a move that had ended, and did nothing without a word.
        using var console = new TwoProjects();
        Both(console, Billing(Wire.MoveStep.Safe), Billing());
        console.Warehouse.FailsOn = "DescribeRegistry";
        using var client = console.CreateClient();
        var token = Token().Match(await client.GetStringAsync(new Uri(Steps, UriKind.Relative), Ct)).Groups[1].Value;
        Both(console, Billing(), Billing());

        using var answer = await client.PostAsync(
            new Uri(Steps, UriKind.Relative), new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("do", "start")]), Ct);

        Assert.Equal([("start", "billing@devbox")], console.Shop.RepositoryMoves);
    }

    [Fact]
    public async Task Starting_it_there_too_once_the_move_has_ended_starts_nothing()
    {
        // Review, lens 3 run 16 on 823a7b41: it started a new move of an agent that had just been moved.
        using var console = new TwoProjects();
        Both(console, Billing(Wire.MoveStep.Safe), Billing());
        using var client = console.CreateClient();
        var token = Token().Match(await client.GetStringAsync(new Uri(Steps, UriKind.Relative), Ct)).Groups[1].Value;
        Both(console, Billing(folder: "D:/work/billing"), Billing(folder: "D:/work/billing"));

        using var answer = await client.PostAsync(
            new Uri(Steps, UriKind.Relative), new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("do", Pages.Projects.MoveModel.StartThere)]), Ct);

        Assert.Equal("/Projects/Agent", answer.RequestMessage!.RequestUri!.AbsolutePath);
        Assert.Empty(console.Shop.RepositoryMoves);
        Assert.Empty(console.Warehouse.RepositoryMoves);
    }

    [Fact]
    public async Task A_missing_folder_asks_where_it_is_and_offers_to_retire_the_agent_in_each_project()
    {
        using var console = new TwoProjects();
        var missing = Billing();
        missing.SetupProblem = new Wire.SetupProblem
        {
            Kind = Wire.SetupProblemKind.FolderMissing, Path = "C:/src/<b>billing</b>", SinceUtc = Utc(DateTimeOffset.UtcNow.AddDays(-2)),
        };
        Both(console, missing, missing.Clone());
        using var client = console.CreateClient();

        var raw = await client.GetStringAsync(new Uri(Page, UriKind.Relative), Ct);
        var page = WebUtility.HtmlDecode(raw);

        Assert.Contains("billing’s folder on devbox is not where it was", page, StringComparison.Ordinal);
        Assert.Contains("Where is billing’s folder now?", page, StringComparison.Ordinal);
        Assert.Contains("I moved it", page, StringComparison.Ordinal);
        Assert.Contains("/Projects/Act?project=shop&action=retire&subject=billing%40devbox", page, StringComparison.Ordinal);
        Assert.Contains("/Projects/Act?project=warehouse&action=retire&subject=billing%40devbox", page, StringComparison.Ordinal);
        Assert.Contains("Not there. First found missing at", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>billing</b>", raw, StringComparison.Ordinal);

        // It can't be moved by Parley's steps when it has moved already.
        Assert.DoesNotContain("/Projects/Move?", page, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("unfreezeall", "shop", "Nothing to unfreeze: no other agent in 'shop' is frozen.")]
    [InlineData("unfreeze", "billing@devbox", "shop: not done.")]
    [InlineData("freeze", "billing@devbox", "shop: not done.")]
    public async Task Nothing_here_freezes_or_unfreezes_an_agent_being_moved(string act, string subject, string said)
    {
        // Review, lens 3 run 1 on 7271a279: Unfreeze all took it for any frozen agent, which ended its move without a word.
        using var console = new TwoProjects();
        Both(console, Billing(Wire.MoveStep.Safe), Billing(Wire.MoveStep.Safe));
        using var client = console.CreateClient();
        var page = $"/Projects/Act?project=shop&action={act}&subject={subject}";

        Assert.Contains("being moved", await GetAsync(client, page), StringComparison.Ordinal);

        // An old page, or an address typed in: the steps' form lends its token, as this page has none when it offers nothing.
        var token = Token().Match(await client.GetStringAsync(new Uri(Steps, UriKind.Relative), Ct)).Groups[1].Value;
        using var answer = await client.PostAsync(
            new Uri(page, UriKind.Relative), new FormUrlEncodedContent([new("__RequestVerificationToken", token)]), Ct);
        var after = WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync(Ct));

        Assert.Contains(said, after, StringComparison.Ordinal);
        Assert.Contains("until the move ends or you cancel it", after, StringComparison.Ordinal);
        Assert.Empty(console.Shop.RepositoryMoves);
        Assert.Empty(console.Warehouse.RepositoryMoves);
    }

    [Fact]
    public async Task A_project_the_move_has_not_reached_offers_no_start_and_a_pressed_one_asks_nothing()
    {
        // Review, lens 3 run 2 on 5a24f95d: its own broker knows of no move, so it would start the agent in the folder.
        using var console = new TwoProjects();
        Both(console, Billing(Wire.MoveStep.Safe), Billing());
        using var client = console.CreateClient();
        var page = await GetAsync(client, "/Projects/Agent?project=warehouse&agent=billing@devbox");

        Assert.Contains("See the steps", page, StringComparison.Ordinal);
        Assert.DoesNotContain("action=start", page, StringComparison.Ordinal);
        Assert.DoesNotContain("action=freeze", page, StringComparison.Ordinal);
        Assert.DoesNotContain("title=\"Stop it, hear when", page, StringComparison.Ordinal);

        var token = Token().Match(await client.GetStringAsync(new Uri(Steps, UriKind.Relative), Ct)).Groups[1].Value;

        foreach (var act in new[] { "start", "restart" })
        {
            var address = $"/Projects/Act?project=warehouse&action={act}&subject=billing@devbox";

            Assert.Contains("being moved", await GetAsync(client, address), StringComparison.Ordinal);

            using var answer = await client.PostAsync(
                new Uri(address, UriKind.Relative), new FormUrlEncodedContent([new("__RequestVerificationToken", token)]), Ct);

            Assert.Contains("Nothing was asked.", WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
        }

        using var nudged = await client.PostAsync(
            new Uri("/Inbox?handler=Nudge", UriKind.Relative),
            new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("for", "warehouse"), new("agent", "billing@devbox")]),
            Ct);

        Assert.Contains("Nothing was asked.", WebUtility.HtmlDecode(await nudged.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    private sealed class TwoProjects : WebApplicationFactory<Program>
    {
        public ScriptedExport Shop { get; } = new();

        public ScriptedExport Warehouse { get; } = new();

        /// <summary>Gets why warehouse is left out of the list of projects, or null when it is listed.</summary>
        public string? WarehouseUnlisted { get; init; }

        /// <summary>Reads every project now, as the next page would once the last read is a few seconds old.</summary>
        public Task ReadAgainAsync(CancellationToken cancellationToken) =>
            Services.GetRequiredService<RunnerBanners>().NowAsync(wait: true, cancellationToken, again: true);

        protected override void ConfigureWebHost(IWebHostBuilder builder) =>
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<BrokerDirectory>();
                ProjectSettings[] both =
                [
                    new(ProjectName.Create("shop"), "shop.db", "http://127.0.0.1:5405", null),
                    new(ProjectName.Create("warehouse"), "warehouse.db", "http://127.0.0.1:5406", null),
                ];
                services.AddSingleton(_ => new BrokerDirectory(
                    () => new ProjectsRead(WarehouseUnlisted is null ? both : both[..1], WarehouseUnlisted),
                    address => GrpcChannel.ForAddress(address, new GrpcChannelOptions
                    {
                        HttpHandler = address.Contains("5405", StringComparison.Ordinal) ? Shop : Warehouse, DisposeHttpClient = false,
                    })));
            });
    }
}
