using Parley.Core;
using Parley.Setup;
using System.Text.Json.Nodes;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// The claims this feature's documentation makes, as checks.
/// </summary>
/// <remarks>
/// <para>
/// The <c>remarks</c> in this feature carry the reasoning, which is the
/// house style and the reason the code is readable — and several of them are not reasoning but
/// <i>assertions of fact</i>: a legacy key is never renamed, withdrawing never touches the standing
/// instructions, an entry at our key that carries no variable is still ours if it runs the adapter.
/// </para>
/// <para>
/// A sentence like that is a promise to whoever reads it while deciding whether this is safe to point
/// at a checkout, and a comment can stop being true — naming a removed flag, or arguing for behaviour that is
/// wrong. These claims are checked rather than read.
/// </para>
/// </remarks>
[Integration]
public sealed class DocumentedClaimsTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "parley-claims-" + Path.GetRandomFileName());

    public DocumentedClaimsTests()
    {
        Directory.CreateDirectory(Workspace);
        Directory.CreateDirectory(Path.Combine(Workspace, ".git"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private string Workspace => Path.Combine(_root, "orders");

    private string LaunchFile => Path.Combine(Workspace, ".mcp.json");

    private string Instructions => Path.Combine(Workspace, "CLAUDE.md");

    /// <summary>Reads the instructions file once enrolment has let it go.</summary>
    /// <remarks>
    /// Enrolment holds the file with no sharing while it decides, and closes it before it returns. On Linux that hold is an
    /// advisory lock on the open file, and a child another test is starting at that moment keeps a copy of it until the
    /// child becomes its program, so a read straight after can be refused for a moment (CI smoke on #115). Tried again
    /// briefly rather than failing on another test's timing.
    /// </remarks>
    private async Task<string> ReadInstructionsAsync()
    {
        for (var tries = 0; ; tries++)
        {
            try
            {
                return await File.ReadAllTextAsync(Instructions, TestContext.Current.CancellationToken);
            }
            catch (IOException) when (!OperatingSystem.IsWindows() && tries < 50)
            {
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
        }
    }

    private Task<Enrolment.Outcome> EnrolAsync(string? project) =>
        Enrolment.AddAsync(
            new EnrollmentEntry(Workspace, "orders", "Carts and totals.", Unattended: false)
            {
                Enroll = true,
            },
            project ?? "alpha",
            Path.Combine(_root, "node.json"),
            Instructions,
            TestContext.Current.CancellationToken);

    private async Task<JsonObject> ServersAsync() =>
        (JsonObject)JsonNode.Parse(
            await File.ReadAllTextAsync(LaunchFile, TestContext.Current.CancellationToken))!["mcpServers"]!;

    [Fact]
    public async Task A_file_from_before_the_registry_is_refused_and_left_as_it_was()
    {
        // `EnrollmentPlan.Describe`: "A file from before the registry is refused rather than tidied ... rewriting the
        // file here would drop them, and nothing would say so." An entry naming its agent is such a file.
        var old = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                ["parley"] = new JsonObject
                {
                    ["command"] = EnrollmentPlan.AdapterCommand,
                    ["env"] = new JsonObject { ["PARLEY_AGENT"] = "orders" },
                },
            },
        }.ToJsonString();

        await File.WriteAllTextAsync(LaunchFile, old, TestContext.Current.CancellationToken);

        var refused = await Assert.ThrowsAsync<InvalidDataException>(() => EnrolAsync("alpha"));

        Assert.Contains("parley enroll --move", refused.Message, StringComparison.Ordinal);
        Assert.Equal(old, await File.ReadAllTextAsync(LaunchFile, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Withdrawing_never_touches_the_standing_instructions()
    {
        // `Enrolment`'s class doc: "withdrawing never touches it at all ... and says the repository is as it was". Both
        // halves: the files byte for byte, and the sentence.
        await EnrolAsync("alpha");

        var before = await File.ReadAllTextAsync(Instructions, TestContext.Current.CancellationToken);
        var launch = await File.ReadAllTextAsync(LaunchFile, TestContext.Current.CancellationToken);

        var outcome = await Enrolment.WithdrawAsync(
            Path.Combine(_root, "node.json"), "alpha", AgentName.Create("orders@" + MachineName.Current),
            TestContext.Current.CancellationToken);

        Assert.Equal(before, await ReadInstructionsAsync());
        Assert.Equal(launch, await File.ReadAllTextAsync(LaunchFile, TestContext.Current.CancellationToken));

        Assert.Contains(
            outcome.Notes,
            note => note.Contains("its repository are as they were", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_entry_running_the_adapter_with_no_variables_is_still_ours()
    {
        // `EnrollmentPlan.AdapterCommand`: "an entry at a key this would write at, carrying no parley
        // variable at all, is still ours if it runs the adapter. A person who cleared an environment
        // by hand has not handed their entry to somebody else." The alternative is refusing to
        // touch an entry this program wrote.
        await File.WriteAllTextAsync(
            LaunchFile,
            new JsonObject
            {
                ["mcpServers"] = new JsonObject
                {
                    ["parley"] = new JsonObject { ["command"] = EnrollmentPlan.AdapterCommand },
                },
            }.ToJsonString(),
            TestContext.Current.CancellationToken);

        await EnrolAsync("alpha");

        // Kept as it was, with only the identity added beside it: the entry is already the one this writes.
        Assert.True(JsonNode.DeepEquals(
            new JsonObject { ["command"] = EnrollmentPlan.AdapterCommand },
            (await ServersAsync())["parley"]));
    }

    [Fact]
    public async Task A_peers_section_that_exists_is_left_exactly_as_it_is()
    {
        // `Enrolment`'s class doc again: a section that exists is left alone, because "nothing here
        // can tell a line the project added from a line a tool did". The control for the claim above
        // it — the file is written when there is no section, so "untouched" has to mean the case that
        // has one.
        var mine = "# Orders\n\n## Peers\n\n- billing: invoices. Ask it about tax.\n";

        await File.WriteAllTextAsync(Instructions, mine, TestContext.Current.CancellationToken);

        await EnrolAsync("alpha");

        Assert.Equal(
            mine,
            await ReadInstructionsAsync());
    }
}
