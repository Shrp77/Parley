using Parley.Configuration;
using Parley.Core;
using Parley.Setup;
using System.Text.Json.Nodes;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// Two repositories, one role.
/// </summary>
/// <remarks>
/// <para>
/// <c>EnrollmentPlan.Validate</c> refuses two rows of one manifest sharing an agent name, and says why
/// in the strongest terms this codebase uses: identity is the one thing Parley makes unforgeable, it
/// does that by taking the name from the launch environment, and two servers claiming one name means
/// either may collect the other's mail with neither side able to tell.
/// </para>
/// <para>
/// That rule is scoped to one manifest. The terminal enrols one repository at a time, and a machine
/// holds several projects — so the same collision assembled across two
/// calls is the ordinary way to reach it, and no manifest ever contains both rows.
/// </para>
/// </remarks>
[Integration]
public sealed class ProbeThirtyTwoTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "parley-probe32-" + Path.GetRandomFileName());

    public ProbeThirtyTwoTests()
    {
        Workspace("first");
        Workspace("second");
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

    private string CataloguePath => Path.Combine(_root, "node.json");

    private string Workspace(string name)
    {
        var path = Path.Combine(_root, name);

        Directory.CreateDirectory(path);
        Directory.CreateDirectory(Path.Combine(path, ".git"));

        return path;
    }

    private Task<Enrolment.Outcome> EnrolAsync(string workspace, string agent, bool unattended = true) =>
        Enrolment.AddAsync(
            new EnrollmentEntry(workspace, agent, "Carts and totals.", unattended)
            {
                Enroll = true,
            },
            "alpha",
            CataloguePath,
            Path.Combine(workspace, "CLAUDE.md"),
            TestContext.Current.CancellationToken);

    private async Task<JsonObject> AgentsAsync() =>
        (JsonObject)JsonNode.Parse(
            await File.ReadAllTextAsync(CataloguePath, TestContext.Current.CancellationToken))!["agents"]!;

    /// <summary>Which agent a checkout says it is.</summary>
    /// <param name="workspace">The checkout.</param>
    /// <returns>Its identity.</returns>
    private static AgentIdentity IdentityOf(string workspace)
    {
        Assert.True(LaunchConfiguration.TryRead(workspace, out var declared, out var problem), problem);

        return declared.Identity;
    }

    [Fact]
    public async Task A_second_repository_taking_a_role_the_first_holds_is_refused_out_loud()
    {
        // The collision the manifest rule exists to refuse, assembled one call at a time. It was once written and noted;
        // since 034 a machine holds one agent under a name, so the second enrolment is refused before it writes, and
        // the refusal names where the first is.
        await EnrolAsync(Workspace("first"), "orders");

        var refused = await Assert.ThrowsAsync<InvalidDataException>(() => EnrolAsync(Workspace("second"), "orders"));

        Assert.Contains(Workspace("first"), refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_first_repository_keeps_its_entry_and_the_name_and_the_second_gets_neither()
    {
        // **This asserted two entries, neither startable, and 034 changed which answer is right.** Keyed by identity,
        // the second enrolment once wrote a second entry under the same name and a node announced neither. Now the
        // registry refuses the second name, so the first is undisturbed and still answers to it.
        await EnrolAsync(Workspace("first"), "orders");
        _ = await Assert.ThrowsAsync<InvalidDataException>(() => EnrolAsync(Workspace("second"), "orders"));

        var agents = await AgentsAsync();

        Assert.Single(agents);

        Assert.Equal(
            Workspace("first"),
            agents[IdentityOf(Workspace("first")).ToString()]!["workspace"]!.GetValue<string>());

        var catalogue = NodeCatalogue.ReadFrom(CataloguePath);
        var (names, contested, _) = catalogue.Announceable("alpha");

        Assert.Contains("orders", names, StringComparer.Ordinal);
        Assert.Empty(contested);
    }

    [Fact]
    public async Task Re_enrolling_the_same_repository_under_the_same_role_says_nothing_alarming()
    {
        // The control, and the case that must not be caught by whatever catches the one above:
        // enrolling a repository twice is the ordinary repair, and the catalogue line it finds is
        // its own.
        var workspace = Workspace("first");

        await EnrolAsync(workspace, "orders");

        var outcome = await EnrolAsync(workspace, "orders");

        Assert.DoesNotContain(
            outcome.Notes,
            note => note.Contains(Workspace("second"), StringComparison.Ordinal));

        Assert.Equal(
            workspace,
            (await AgentsAsync())[IdentityOf(workspace).ToString()]!["workspace"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_workspace_this_quotes_out_of_the_catalogue_is_flattened()
    {
        // **2.8 enumerated the sentences built from a file and missed this one.** It needs an
        // existing catalogue entry holding a hostile workspace, which that probe did not construct —
        // so the enumeration was of the call sites it could see rather than of the messages. Both
        // branches quote it now and both are driven here.
        // Built rather than written as a literal, so the escaping is the serialiser's problem: what
        // has to reach the catalogue is a workspace whose *value* carries these, not a file holding
        // raw control bytes, which is not JSON at all.
        var hostile = "/srv/" + (char)0x1B + "[2J" + (char)0x202E + "orders";

        // **The note that quotes it is the one about a checkout that has moved.** A note about a
        // second repository taking a name the first held cannot carry a hostile path: the claim is
        // established by reading the other workspace's own launch
        // configuration, so a path nothing can open claims nothing and is quoted nowhere. A checkout
        // catalogued at a path it is not at is the same shape — a value out of a file, in a sentence a
        // person reads — and is constructible, so the probe is pointed there rather than retired.
        foreach (var unattended in (bool[])[true, false])
        {
            var second = Workspace("second");
            var identity = AgentIdentity.Mint();

            await File.WriteAllTextAsync(
                Path.Combine(second, LaunchConfiguration.FileName),
                $$"""
                {
                  "mcpServers": {
                    "parley-alpha": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders" } }
                  },
                  "{{LaunchConfiguration.IdentityMember}}": "{{identity}}"
                }
                """,
                TestContext.Current.CancellationToken);

            await File.WriteAllTextAsync(
                CataloguePath,
                new JsonObject
                {
                    ["agents"] = new JsonObject
                    {
                        [identity.ToString()] = new JsonObject
                        {
                            ["name"] = "orders",
                            ["command"] = "claude",
                            ["workspace"] = hostile,
                            ["projects"] = new JsonObject { ["alpha"] = new JsonObject() },
                        },
                    },
                }.ToJsonString(),
                TestContext.Current.CancellationToken);

            var outcome = await EnrolAsync(second, "orders", unattended);

            Assert.Contains(
                outcome.Notes,
                note => note.Contains("node.json", StringComparison.Ordinal));

            foreach (var character in string.Join(" | ", outcome.Notes))
            {
                Assert.False(
                    char.IsControl(character),
                    $"a note carried U+{(int)character:X4}");
            }

            Assert.DoesNotContain(
                "‮", string.Join(" | ", outcome.Notes), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task An_attended_second_claim_is_still_a_second_claim()
    {
        // An attended enrolment, which a node never starts, is in the registry all the same, and the registry is where
        // the name lives since 034: a rule that only held for unattended agents would miss the half that needs no node.
        await EnrolAsync(Workspace("first"), "orders");

        var refused = await Assert.ThrowsAsync<InvalidDataException>(
            () => EnrolAsync(Workspace("second"), "orders", unattended: false));

        Assert.Contains(Workspace("first"), refused.Message, StringComparison.Ordinal);
    }
}
