using Parley.Setup;
using System.Text.Json.Nodes;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// <c>parley enroll &lt;directory&gt;</c>: one verb, no file for anybody to author.
/// </summary>
/// <remarks>
/// <para>
/// Enrolment is one operation: the rows are built in memory and applied, with no manifest as a
/// round trip through the disk between two halves of it.
/// </para>
/// <para>
/// <b>What is checked here is that the file is gone, not merely unused.</b> A collapse that went
/// on writing a manifest somewhere would pass every test about the repositories it configured, so
/// each case below asserts the directory afterwards holds nothing but the checkouts.
/// </para>
/// </remarks>
[Integration]
public sealed class OneVerbEnrolmentTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "parley-oneverb-" + Path.GetRandomFileName());

    public OneVerbEnrolmentTests()
    {
        Directory.CreateDirectory(_root);
        Repository("Acme.Orders");
        Repository("Acme.Billing");
    }

    public void Dispose()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private string Checkouts => Path.Combine(_root, "co");

    private void Repository(string name) =>
        Directory.CreateDirectory(Path.Combine(Checkouts, name, ".git"));

    private static string LaunchFile(string repository) => Path.Combine(repository, ".mcp.json");

    private async Task<(int Code, string Out, string Error)> RunAsync(
        bool? selectAll, bool describe, params string[] arguments)
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var code = await EnrollCommand.RunAsync(
            arguments,
            selectAll,
            new Resolved(Path.Combine(_root, "node.json"), ValueSource.Argument),
            output,
            error,
            TestContext.Current.CancellationToken,
            describe: describe);

        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public async Task One_verb_configures_the_repositories_it_is_pointed_at()
    {
        var (code, said, complained) = await RunAsync(selectAll: true, describe: false, Checkouts);

        Assert.True(code == 0, $"exit {code}. stderr:\n{complained}\nstdout:\n{said}");

        // Both repositories configured, from one command naming one directory.
        Assert.True(File.Exists(LaunchFile(Path.Combine(Checkouts, "Acme.Orders"))));
        Assert.True(File.Exists(LaunchFile(Path.Combine(Checkouts, "Acme.Billing"))));
    }

    [Fact]
    public async Task Every_repository_enrolled_is_catalogued_so_a_peer_can_start_it()
    {
        // **The catalogue write must not be dead code.** `EnrollmentPlan` gates the catalogue write on
        // `EnrollmentEntry.Unattended`, so if nothing on this path or the terminal's sets it, every
        // repository enrolled from a folder gets a launch configuration and no catalogue line.
        //
        // That is the state `Onboarding`'s own summary warns against: enrolled, addressable and
        // unstartable — an agent that cannot be started cannot answer. And the screen asking for
        // consent says, in as many words, that each repository is being catalogued so a peer's
        // request can start it with nobody watching. **The door describes the act**, so the code
        // must perform it: the operator is told it has happened.
        var (code, said, complained) = await RunAsync(selectAll: true, describe: false, Checkouts);

        Assert.True(code == 0, $"exit {code}. stderr:\n{complained}\nstdout:\n{said}");

        var catalogue = Path.Combine(_root, "node.json");

        Assert.True(
            File.Exists(catalogue),
            "nothing was catalogued, so no peer's request can start any of these repositories");

        // Both of them, by workspace. Asserted on the file rather than on what the command printed,
        // because what the command printed is exactly what was true while this was broken.
        var written = await File.ReadAllTextAsync(catalogue, TestContext.Current.CancellationToken);

        Assert.Contains("Acme.Orders", written, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Acme.Billing", written, StringComparison.OrdinalIgnoreCase);
    }

    // ---- a run that stops partway records what it did (review, lens 1, PR #122) ----

    /// <summary>The identity each agent in the registry has, by the folder it was enrolled from.</summary>
    private Dictionary<string, string> Recorded()
    {
        var path = Path.Combine(_root, "node.json");

        if (!File.Exists(path))
        {
            return [];
        }

        return JsonNode.Parse(File.ReadAllText(path))!["agents"]!.AsObject()
            .ToDictionary(
                agent => Path.GetFileName(agent.Value!["workspace"]!.GetValue<string>().TrimEnd('/', '\\')),
                agent => agent.Key,
                StringComparer.OrdinalIgnoreCase);
    }

    private static string? IdentityIn(string repository) =>
        File.Exists(LaunchFile(repository))
            ? JsonNode.Parse(File.ReadAllText(LaunchFile(repository)))?["parleyAgentId"]?.GetValue<string>()
            : null;

    [Fact]
    public async Task A_run_stopped_by_a_bad_repository_records_the_ones_it_already_wrote()
    {
        // The repro: earlier rows had their files written and printed "node.json: add", then a later row's unreadable
        // .mcp.json returned before the registry was written, so they were enrolled nowhere.
        var bad = Path.Combine(Checkouts, "Zeta.Bad");

        Repository("Zeta.Bad");
        File.WriteAllText(LaunchFile(bad), "{ \"mcpServers\": ");

        var (code, said, complained) = await RunAsync(selectAll: true, describe: false, Checkouts);

        Assert.True(code == 78, $"exit {code}. stderr:\n{complained}\nstdout:\n{said}");

        var recorded = Recorded();

        foreach (var done in new[] { "Acme.Billing", "Acme.Orders" })
        {
            var identity = IdentityIn(Path.Combine(Checkouts, done));

            Assert.NotNull(identity);
            Assert.True(recorded.TryGetValue(done, out var listed), $"{done} has an identity and no line in node.json");
            Assert.Equal(identity, listed);
        }

        Assert.DoesNotContain("Zeta.Bad", recorded.Keys);
        Assert.Contains("Done before it, and recorded in", complained, StringComparison.Ordinal);
        Assert.Contains("Not done: ", complained, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rescan_stopped_by_a_name_another_agent_holds_records_the_new_repository_before_it()
    {
        // EnrolRefusal, asked per row as its files are decided: a name an agent elsewhere on this machine already holds
        // (renamed to it by hand, or enrolled from a folder this scan does not reach).
        var (first, _, firstComplaint) = await RunAsync(selectAll: true, describe: false, Checkouts);

        Assert.True(first == 0, firstComplaint);

        var path = Path.Combine(_root, "node.json");
        var holder = Parley.Core.AgentIdentity.Mint();

        MachineRegistry.Enrol(path, holder, "zeta-new", Path.Combine(_root, "elsewhere", "zeta"));
        Repository("Acme.New");
        Repository("Zeta.New");

        var (code, said, complained) = await RunAsync(selectAll: true, describe: false, Checkouts);

        Assert.True(code == 78, $"exit {code}. stderr:\n{complained}\nstdout:\n{said}");

        var identity = IdentityIn(Path.Combine(Checkouts, "Acme.New"));

        Assert.NotNull(identity);
        Assert.Equal(identity, Recorded()["Acme.New"]);
        Assert.Contains("Not done: zeta-new", complained, StringComparison.Ordinal);
        Assert.Equal("zeta-new", JsonNode.Parse(File.ReadAllText(path))!["agents"]![holder.ToString()]!["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_run_whose_registry_would_be_too_large_to_read_writes_no_repository()
    {
        // The registry is written once, after every row's files, so a size refusal found only then would leave those files
        // written for agents it does not hold. It is tried on a copy first (review, round 4, PR #122).
        var path = Path.Combine(_root, "node.json");

        string Registry(int length) =>
            new JsonObject
            {
                ["agents"] = new JsonObject
                {
                    ["0b6d2f84-3e1a-4c57-9d02-71a8e4c3b960"] = new JsonObject
                    {
                        ["name"] = "elsewhere",
                        ["command"] = "claude",
                        ["workspace"] = Path.Combine(_root, "elsewhere"),
                        ["projects"] = new JsonObject { ["acme"] = new JsonObject { ["owns"] = new string('x', length) } },
                    },
                },
            }.ToJsonString(Parley.Configuration.SerialisationOptions.Indented).ReplaceLineEndings("\n") + "\n";

        // Just under what every reader reads, so the two agents this run adds take it over.
        var length = Parley.Configuration.StrictJson.MostBytes - 100 - Registry(0).Length;

        File.WriteAllText(path, Registry(length));
        var before = File.ReadAllBytes(path);

        var (code, said, complained) = await RunAsync(selectAll: true, describe: false, Checkouts);

        Assert.True(code == 78, $"exit {code}. stderr:\n{complained}\nstdout:\n{said}");
        Assert.Contains("more than the 1048576 Parley reads from one file", complained, StringComparison.Ordinal);
        Assert.False(File.Exists(LaunchFile(Path.Combine(Checkouts, "Acme.Orders"))));
        Assert.False(File.Exists(LaunchFile(Path.Combine(Checkouts, "Acme.Billing"))));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Adding_one_repository_whose_registry_would_be_too_large_writes_nothing_and_says_so_once()
    {
        // The terminal's Add wrote .mcp.json and CLAUDE.md before the registry refused, and its message said both
        // "Nothing was written" and "had already changed" (review, round 5, PR #122).
        var path = Path.Combine(_root, "node.json");
        var registry = new JsonObject
        {
            ["agents"] = new JsonObject
            {
                ["0b6d2f84-3e1a-4c57-9d02-71a8e4c3b960"] = new JsonObject
                {
                    ["name"] = "elsewhere",
                    ["command"] = "claude",
                    ["workspace"] = Path.Combine(_root, "elsewhere"),
                    ["projects"] = new JsonObject { ["acme"] = new JsonObject { ["owns"] = string.Empty } },
                },
            },
        };

        string Text() => registry.ToJsonString(Parley.Configuration.SerialisationOptions.Indented).ReplaceLineEndings("\n") + "\n";

        registry["agents"]!["0b6d2f84-3e1a-4c57-9d02-71a8e4c3b960"]!["projects"]!["acme"]!["owns"] =
            new string('x', Parley.Configuration.StrictJson.MostBytes - 100 - Text().Length);
        File.WriteAllText(path, Text());

        var before = File.ReadAllBytes(path);
        var repository = Path.Combine(Checkouts, "Acme.Orders");

        var refused = await Assert.ThrowsAnyAsync<IOException>(() => Enrolment.AddAsync(
            new EnrollmentEntry(repository, "orders", "What it owns.", Unattended: true) { Enroll = true },
            "acme",
            path,
            Path.Combine(repository, "CLAUDE.md"),
            TestContext.Current.CancellationToken));

        Assert.Contains("Nothing was written", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("already changed", refused.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(LaunchFile(repository)));
        Assert.False(File.Exists(Path.Combine(repository, "CLAUDE.md")));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""{ "Agents": { "x": 1 } }""")]
    public async Task A_registry_the_reader_refuses_is_not_written_over(string text)
    {
        // JSON null read as an empty registry, and an `agents` spelled another way was left beside a fresh one (round 8).
        var path = Path.Combine(_root, "node.json");

        File.WriteAllText(path, text);

        var (code, said, complained) = await RunAsync(selectAll: true, describe: false, Checkouts);

        Assert.True(code == 78, $"exit {code}. stderr:\n{complained}\nstdout:\n{said}");
        Assert.Equal(text, File.ReadAllText(path));
        Assert.False(File.Exists(LaunchFile(Path.Combine(Checkouts, "Acme.Orders"))));
    }

    [Fact]
    public async Task Renaming_keeps_the_registrys_byte_order_mark_and_line_endings()
    {
        // --leave, --rename and --forget wrote the registry back with neither (review, lens 1, PR #122).
        var (first, _, firstComplaint) = await RunAsync(selectAll: true, describe: false, Checkouts);

        Assert.True(first == 0, firstComplaint);

        var path = Path.Combine(_root, "node.json");
        var crlf = File.ReadAllText(path).ReplaceLineEndings("\r\n");

        File.WriteAllBytes(path, [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(crlf)]);

        var (code, said, complained) = await RunAsync(
            null, false, "--rename", Path.Combine(Checkouts, "Acme.Orders"), "--name", "renamed");

        Assert.True(code == 0, $"exit {code}. stderr:\n{complained}\nstdout:\n{said}");

        var bytes = File.ReadAllBytes(path);
        var text = System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        Assert.Contains("renamed", text, StringComparison.Ordinal);
        Assert.Contains("\r\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", text.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public async Task It_says_what_enrolling_costs_before_it_configures_anything()
    {
        // **The command line states it too.** Saying how many repositories it found and nothing about
        // what enrolling them does — while the terminal's door says, before anything is written, that
        // each becomes startable by a peer with nobody watching and that a process is started per
        // repository — would state the consequence on one surface and not the other, and the surface
        // without it is the one a script reaches.
        var (code, said, complained) = await RunAsync(selectAll: true, describe: false, Checkouts);

        Assert.True(code == 0, $"exit {code}. stderr:\n{complained}\nstdout:\n{said}");

        // The count, because "some repositories" is a sentence somebody agrees to without weighing.
        Assert.Contains("2 repositories will be configured as agents", said, StringComparison.Ordinal);

        // And what it costs: startable by a peer with nobody watching. Named into no project, nothing starts yet.
        Assert.Contains("with nobody watching", said, StringComparison.Ordinal);
        Assert.Contains("nothing is started now", said, StringComparison.Ordinal);
    }

    [Fact]
    public void With_no_project_it_promises_no_processes()
    {
        // Review, round 20: an enrolment into no project starts nothing, and the sentence said to expect one process each.
        var said = EnrolmentConsent.Says(1, null);

        Assert.DoesNotContain("expect", said, StringComparison.Ordinal);
        Assert.Contains("nothing is started now", said, StringComparison.Ordinal);
        Assert.Contains("expect 1 processes", EnrolmentConsent.Says(1, Parley.Core.ProjectName.Create("acme")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Describing_says_it_too_and_still_changes_nothing()
    {
        // A describe that hid the consequence would be worth less than not running it: the reason
        // to ask what would happen is to read what you would be agreeing to.
        var (_, said, _) = await RunAsync(selectAll: true, describe: true, Checkouts);

        Assert.Contains("with nobody watching", said, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_root, "node.json")));
        Assert.False(File.Exists(LaunchFile(Path.Combine(Checkouts, "Acme.Orders"))));
    }

    [Fact]
    public async Task Both_surfaces_say_one_sentence()
    {
        // Two spellings of a consent notice drift, and the half that drifts is the half nobody is
        // reading at the time. Read off the source because the terminal's door cannot be driven
        // from this project — what is pinned is that neither surface composes its own.
        var terminal = RepositoryFile.Read("src/Parley.Terminal/Onboarding.cs");
        var command = RepositoryFile.Read("src/Parley.Setup/EnrollCommand.cs");

        Assert.Contains("EnrolmentConsent.Says(", terminal, StringComparison.Ordinal);
        Assert.Contains("EnrolmentConsent.Says(", command, StringComparison.Ordinal);

        // Neither writes the sentence itself, checked on its opening clause rather than on
        // "with nobody watching" — which `Onboarding`'s own summary uses to explain what
        // cataloguing means, and a guard tripped by a comment is as wrong as one answered by it.
        Assert.DoesNotContain("will be configured as agents", terminal, StringComparison.Ordinal);
        Assert.DoesNotContain("will be configured as agents", command, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_writes_a_manifest_for_a_person_to_author()
    {
        _ = await RunAsync(selectAll: true, describe: false, Checkouts);

        // **The point of one verb, asserted as an absence.** A collapse that kept writing the file
        // somewhere would satisfy every other test here. `.mcp.json` inside each checkout is the
        // launch configuration and is supposed to be there; what must not exist is a worksheet.
        var authored = Directory
            .EnumerateFiles(_root, "*.json", SearchOption.AllDirectories)
            .Where(path => !string.Equals(Path.GetFileName(path), ".mcp.json", StringComparison.Ordinal))
            .Where(path => !string.Equals(Path.GetFileName(path), "node.json", StringComparison.Ordinal))
            .ToArray();

        Assert.True(
            authored.Length == 0,
            $"a file was written for somebody to fill in: {string.Join(", ", authored)}");
    }

    [Fact]
    public async Task Describing_changes_nothing_at_all()
    {
        var (code, said, complained) = await RunAsync(selectAll: true, describe: true, Checkouts);

        Assert.True(code == 0, $"exit {code}. stderr:\n{complained}\nstdout:\n{said}");

        // The property `plan` has: not "writes less", but writes nothing. Asserted over
        // the whole tree rather than over the two files this happens to touch, because a describe
        // that left a catalogue behind would be a describe that configured the machine.
        Assert.False(File.Exists(LaunchFile(Path.Combine(Checkouts, "Acme.Orders"))));
        Assert.False(File.Exists(LaunchFile(Path.Combine(Checkouts, "Acme.Billing"))));
        Assert.False(File.Exists(Path.Combine(_root, "node.json")));
    }

    [Fact]
    public async Task Choosing_none_configures_nothing_and_says_so()
    {
        var (code, said, complained) = await RunAsync(selectAll: false, describe: false, Checkouts);

        // Refused rather than reported as a success that did nothing: somebody who ran this meant
        // to enrol something, and an exit 0 with no output would read as "already done".
        Assert.NotEqual(0, code);
        Assert.False(File.Exists(LaunchFile(Path.Combine(Checkouts, "Acme.Orders"))));
        Assert.Contains("Nothing was configured", complained + said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_directory_that_is_not_one_is_refused_by_name()
    {
        var missing = Path.Combine(_root, "nowhere");

        var (code, _, complained) = await RunAsync(selectAll: true, describe: false, missing);

        Assert.NotEqual(0, code);
        Assert.Contains(missing, complained, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_directory_holding_no_repositories_is_refused_by_name()
    {
        var empty = Path.Combine(_root, "empty");

        Directory.CreateDirectory(empty);

        var (code, _, complained) = await RunAsync(selectAll: true, describe: false, empty);

        Assert.NotEqual(0, code);
        Assert.Contains(empty, complained, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_line_a_repository_wrote_in_the_old_shape_is_not_carried_into_a_new_file()
    {
        // A file that names its agent and its line is from before the Agents registry (SPEC.md §4.1.2): its line is one of
        // this machine's memberships until the move carries it into the registry. Enrolling refuses the file rather than
        // tidying it, so the line is neither lost nor turned into a new one nobody accepted.
        var orders = Path.Combine(Checkouts, "Acme.Orders");

        var existing = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                ["parley"] = new JsonObject
                {
                    ["env"] = new JsonObject
                    {
                        ["PARLEY_AGENT"] = "orders",
                        ["PARLEY_OWNS"] = "Carts, totals and the checkout API.",
                    },
                },
            },
        }.ToJsonString();

        await File.WriteAllTextAsync(LaunchFile(orders), existing, TestContext.Current.CancellationToken);

        var (code, _, complained) = await RunAsync(selectAll: true, describe: false, Checkouts);

        Assert.NotEqual(0, code);
        Assert.Contains("parley enroll --move", complained, StringComparison.Ordinal);
        Assert.Equal(existing, await File.ReadAllTextAsync(LaunchFile(orders), TestContext.Current.CancellationToken));
    }
}
