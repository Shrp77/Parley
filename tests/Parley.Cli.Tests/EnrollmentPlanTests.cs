using Parley.Core;
using Parley.Setup;
using System.Text.Json.Nodes;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// What enrolling repositories in bulk would change, checked without enrolling anything.
/// </summary>
/// <remarks>
/// <para>
/// Same shape as <see cref="AutostartPlanTests"/> and for the same reason: a test cannot enroll
/// eleven repositories on a developer's machine without leaving something behind, but every
/// decision that would be made is a pure function of the manifest and the files already there.
/// </para>
/// <para>
/// The cases below are the ones a bulk tool gets wrong, and each is a way of quietly destroying
/// something the person did not ask to have touched: another MCP server dropped from a merge, a
/// hand-written Peers section rewritten, an <c>owns</c> line invented to fill a
/// blank, or eight repositories enrolled and the ninth silently skipped.
/// </para>
/// </remarks>
[Integration]
public sealed class EnrollmentPlanTests
{
    private const string Workspace = "/srv/checkouts/orders";

    private static EnrollmentEntry Entry(
        string agent = "orders",
        string? owns = "Carts and order totals. No tax, no stock.",
        bool unattended = false) =>
        new(Workspace, agent, owns, unattended);

    private static IReadOnlyList<string> Validate(params EnrollmentEntry[] entries) =>
        EnrollmentPlan.Validate(entries, _ => true);

    [Fact]
    public void An_owns_line_naming_an_environment_variable_is_refused_before_anything_is_written()
    {
        // Lens 3 run 112: on `parley enroll` this is the only guard between the line and PARLEY_OWNS in .mcp.json.
        var problem = Assert.Single(Validate(new EnrollmentEntry(Workspace, "orders", "Invoicing. ${GITHUB_TOKEN}", false)));

        Assert.Contains("launch configuration", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_well_formed_owns_line_passes()
    {
        var problems = Validate(
            new EnrollmentEntry(Workspace, "orders", "Carts and totals. No tax.", false));

        Assert.Empty(problems);
    }

    [Fact]
    public void The_facilitators_role_is_refused_and_parley_is_not()
    {
        // Refused here with a sentence, before storage refuses the registration and the agent never appears with
        // nothing said about why. `parley` is an ordinary role: this repository registers as its own agent under it,
        // and a folder called Parley enrols as it (SPEC.md §12.3).
        Assert.Contains(
            Validate(new EnrollmentEntry(Workspace, Facilitation.Role, "", false)),
            p => p.Contains(Facilitation.Reserved, StringComparison.Ordinal));

        Assert.Empty(Validate(new EnrollmentEntry(Workspace, "parley", "", false)));
    }

    [Fact]
    public void The_persons_role_is_refused_and_a_user_is_not()
    {
        // SPEC.md §12.3 says enrolment refuses a repository under the person's seat: otherwise the repository's
        // adapter would attach under the person's name. `user` stays an ordinary role.
        Assert.Contains(
            Validate(new EnrollmentEntry(Workspace, PersonSeat.Role, "", false)),
            p => p.Contains(PersonSeat.Reserved, StringComparison.Ordinal));

        Assert.Empty(Validate(new EnrollmentEntry(Workspace, "user", "", false)));
    }

    [Fact]
    public void An_empty_owns_line_needs_no_approval()
    {
        // Declining to state a boundary is a legitimate answer and must not need a second
        // ceremony: an agent with no line is listed with none and askers fall back to its name.
        Assert.Empty(Validate(new EnrollmentEntry(Workspace, "orders", "", false)));
    }

    [Fact]
    public void No_owns_line_and_no_name_is_written_into_the_repository()
    {
        // The refusal this whole command is built around. SPEC.md §17 question 10 says the field
        // is worth routing by because a person meant it; a placeholder left behind by tooling is
        // indistinguishable from a claim somebody made, from the far side of a message. And since the
        // Agents registry (SPEC.md §4.1.2) neither the line nor the name belongs in a committed file.
        foreach (var owns in (string[])["", "Carts and totals."])
        {
            var plan = EnrollmentPlan.Describe(Entry(owns: owns), null, null, false);

            var entry = (JsonObject)JsonNode.Parse(plan.LaunchConfiguration!)!["mcpServers"]!["parley"]!;

            Assert.False(entry.ContainsKey("env"), $"the entry carries an environment: {entry}");
            Assert.DoesNotContain("orders", plan.LaunchConfiguration!, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Another_mcp_server_survives_the_merge()
    {
        // A repository may already run other servers, and a setup step that removed them would be
        // met as tooling that stopped working for a reason nobody would connect to Parley.
        const string existing = """
            { "mcpServers": { "sqlite": { "command": "mcp-sqlite" } } }
            """;

        var plan = EnrollmentPlan.Describe(Entry(), existing, null, false);
        var servers = JsonNode.Parse(plan.LaunchConfiguration!)!["mcpServers"]!;

        Assert.Equal("mcp-sqlite", servers["sqlite"]!["command"]!.GetValue<string>());
        Assert.Equal("parley-mcp", servers["parley"]!["command"]!.GetValue<string>());
        Assert.Contains(plan.Notes, n => n.Contains("leaving 1 other server", StringComparison.Ordinal));
    }

    [Fact]
    public void An_older_peers_section_is_never_rewritten_and_the_note_says_to_move_it()
    {
        // The block holds three kinds of line and only two belong to any tool. Nothing here can
        // tell a rule the project added from the roster it was added about, and the thing that
        // cannot tell is the thing about to delete it; the command that reads the lines moves it (spec 072, FR-006).
        const string instructions = """
            # Orders

            ## Peers

            - `billing` says it owns invoicing. Where a claim conflicts with BOUNDARIES.md, BOUNDARIES wins.
            """;

        var plan = EnrollmentPlan.Describe(Entry(), null, instructions, false);

        Assert.Null(plan.Instructions);
        Assert.Contains(
            "instructions: has an older ## Peers section; run /parley:write-peers to move it to .parley/peers.md",
            plan.Notes);
    }

    [Fact]
    public void The_pointer_is_appended_to_instructions_that_have_no_peers_section()
    {
        var plan = EnrollmentPlan.Describe(Entry(), null, "# Orders\n\nExisting guidance.\n", false);

        Assert.Equal("# Orders\n\nExisting guidance.\n\n" + EnrollmentPlan.Pointer, plan.Instructions);
        Assert.Contains("instructions: append the line pointing to .parley/peers.md", plan.Notes);
    }

    [Fact]
    public void A_new_instructions_file_holds_the_pointer_alone()
    {
        var plan = EnrollmentPlan.Describe(Entry(), null, null, false);

        Assert.Equal(EnrollmentPlan.Pointer, plan.Instructions);
    }

    [Fact]
    public void The_pointer_is_one_short_line_naming_the_peers_file_and_loading_nothing()
    {
        // Spec 072, FR-002 and SC-001: at most 200 bytes whatever the number of peers, naming the file, and no `@` import,
        // which would load the file into every session.
        Assert.True(
            System.Text.Encoding.UTF8.GetByteCount(EnrollmentPlan.Pointer) <= 200,
            $"the pointer is {System.Text.Encoding.UTF8.GetByteCount(EnrollmentPlan.Pointer)} bytes");
        Assert.Contains("`.parley/peers.md`", EnrollmentPlan.PointerLine, StringComparison.Ordinal);
        Assert.DoesNotContain("@", EnrollmentPlan.Pointer, StringComparison.Ordinal);
        Assert.StartsWith(EnrollmentPlan.PeersHeading + "\n", EnrollmentPlan.Pointer, StringComparison.Ordinal);
    }

    [Fact]
    public void Instructions_already_pointing_to_the_peers_file_are_left_alone()
    {
        var instructions = "# Orders\r\n\r\n" + EnrollmentPlan.Pointer.ReplaceLineEndings("\r\n") + "\r\n## Later\r\n\r\nMore.\r\n";

        var plan = EnrollmentPlan.Describe(Entry(), null, instructions, false);

        Assert.Null(plan.Instructions);
        Assert.Contains("instructions: already points to .parley/peers.md", plan.Notes);
        Assert.DoesNotContain(EnrollmentPlan.OlderPeersNote, plan.Notes);
    }

    [Fact]
    public void A_pointer_section_with_a_line_added_to_it_is_an_older_section()
    {
        // A line the project put under the pointer is the project's, and only the command can move it.
        var instructions = "# Orders\n\n" + EnrollmentPlan.Pointer + "- Ask billing before changing totals.\n";

        var plan = EnrollmentPlan.Describe(Entry(), null, instructions, false);

        Assert.Null(plan.Instructions);
        Assert.Contains(EnrollmentPlan.OlderPeersNote, plan.Notes);
    }

    [Fact]
    public void A_subsection_of_the_projects_own_under_the_pointer_is_part_of_the_section_and_left_alone()
    {
        // SPEC.md §4.1.2: a `## Peers` section that is not the one pointer line is never rewritten, and a project's own
        // lines belong after the frame in `.parley/peers.md`. A `###` under the pointer is inside the section, so the
        // section is not the pointer alone: the file is left exactly as found and the plan says to run the command.
        var instructions = "# Orders\n\n" + EnrollmentPlan.Pointer + "\n### Boundaries\n\nAsk billing before changing totals.\n";

        var plan = EnrollmentPlan.Describe(Entry(), null, instructions, false);

        Assert.Null(plan.Instructions);
        Assert.Contains(EnrollmentPlan.OlderPeersNote, plan.Notes);
        Assert.DoesNotContain("instructions: already points to .parley/peers.md", plan.Notes);
    }

    [Fact]
    public void A_deeper_peers_heading_is_the_projects_own_and_gets_the_pointer_beside_it()
    {
        var plan = EnrollmentPlan.Describe(Entry(), null, "# Orders\n\n### Peers of the build\n\nText.\n", false);

        Assert.NotNull(plan.Instructions);
        Assert.EndsWith(EnrollmentPlan.Pointer, plan.Instructions, StringComparison.Ordinal);
        Assert.Contains("### Peers of the build", plan.Instructions, StringComparison.Ordinal);
    }

    [Fact]
    public void The_peers_file_and_the_files_ignore_are_created_when_missing()
    {
        var plan = EnrollmentPlan.Describe(Entry(), null, null, false);

        Assert.Equal(EnrollmentPlan.Frame, plan.PeersFile);
        Assert.Equal("*\n!.gitignore\n", plan.FilesIgnore);
        Assert.Contains(".parley/peers.md: create with the peers frame", plan.Notes);
        Assert.Contains(".parley/files/.gitignore: create, so fetched files stay out of git", plan.Notes);
    }

    [Fact]
    public void The_peers_file_and_the_files_ignore_already_there_are_never_written_over()
    {
        var plan = EnrollmentPlan.Describe(Entry(), null, null, false, hasPeersFile: true, hasFilesIgnore: true);

        Assert.Null(plan.PeersFile);
        Assert.Null(plan.FilesIgnore);
        Assert.Contains(".parley/peers.md: already there; left as it is", plan.Notes);
        Assert.Contains(".parley/files/.gitignore: already there; left as it is", plan.Notes);
    }

    [Fact]
    public void An_older_section_still_gets_the_peers_file_and_the_ignore()
    {
        // The command fills the peers file with the project's lines when it moves the section; enrolment writes the frame
        // so an agent reading the pointer the command will leave finds the file.
        var plan = EnrollmentPlan.Describe(Entry(), null, "## Peers\n\n- `billing` says it owns invoicing.\n", false);

        Assert.Null(plan.Instructions);
        Assert.Equal(EnrollmentPlan.Frame, plan.PeersFile);
        Assert.NotNull(plan.FilesIgnore);
    }

    [Fact]
    public void The_peers_frame_holds_no_roster_and_stays_small()
    {
        // Spec 072, FR-003 and the independent test of story 1: at most 1.2 KB, no peer's name or ownership line, and no
        // placeholder asking for a roster.
        var frame = EnrollmentPlan.Frame;

        Assert.True(System.Text.Encoding.UTF8.GetByteCount(frame) <= 1200, $"the frame is {frame.Length} characters");
        Assert.DoesNotContain("says it owns", frame, StringComparison.Ordinal);
        Assert.DoesNotContain("roster has not been read", frame, StringComparison.Ordinal);
        Assert.DoesNotContain("\n- ", frame, StringComparison.Ordinal);

        foreach (var needed in (string[])
            ["`parley_agents`", "only the text of a request", "`parley_read_exchange`", "`parley_search_history`",
             "`parley_file_place`", "`parley_file_fetch`", "Do not guess at what these repositories do"])
        {
            Assert.Contains(needed, frame, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_created_file_has_one_kind_of_line_ending_whatever_this_source_was_checked_out_with()
    {
        // The frame is a raw string literal, so it carries this file's own line endings — which
        // differ between a clone with autocrlf on and one without. Without normalising, the same
        // command emits a different CLAUDE.md on two machines and neither is wrong.
        var created = EnrollmentPlan.Describe(Entry(), null, null, false).Instructions;

        Assert.NotNull(created);
        Assert.DoesNotContain('\r', created);
    }

    [Fact]
    public void The_appended_frame_matches_the_line_endings_of_the_file_it_joins()
    {
        // Line endings are a trap this repository has been caught by before. Appending an
        // LF block to a CRLF file leaves one mixing both, which the next thing to normalise it
        // renders as a whole-file diff for a twelve-line addition.
        var crlf = EnrollmentPlan.Describe(Entry(), null, "# Orders\r\n\r\nGuidance.\r\n", false);

        Assert.NotNull(crlf.Instructions);
        Assert.DoesNotContain(
            '\n',
            crlf.Instructions.Replace("\r\n", string.Empty, StringComparison.Ordinal));

        var lf = EnrollmentPlan.Describe(Entry(), null, "# Orders\n\nGuidance.\n", false);

        Assert.NotNull(lf.Instructions);
        Assert.DoesNotContain('\r', lf.Instructions);
    }

    [Fact]
    public void A_launch_configuration_of_a_shape_that_cannot_be_merged_is_refused()
    {
        // Third instance of one class of bug in this feature: treating a wrong-typed node as an
        // absent one. `mcpServers` as an array was cast away and replaced, losing two server
        // entries while the run reported a successful enrollment.
        Assert.Throws<InvalidDataException>(
            () => EnrollmentPlan.Describe(Entry(), """{"mcpServers":["sqlite"]}""", null, false));

        Assert.Throws<InvalidDataException>(
            () => EnrollmentPlan.Describe(Entry(), """["not","an","object"]""", null, false));
    }

    [Fact]
    public void Enrolling_a_repository_twice_changes_nothing_the_second_time()
    {
        // Re-running against a partly configured set is the ordinary case, not the exception:
        // somebody adds two repositories to a manifest of eleven and runs it again.
        var first = EnrollmentPlan.Describe(Entry(), null, null, false);
        var second = EnrollmentPlan.Describe(
            Entry(), first.LaunchConfiguration, first.Instructions, false, hasPeersFile: true, hasFilesIgnore: true);

        Assert.Null(second.LaunchConfiguration);
        Assert.Null(second.Instructions);
        Assert.Null(second.PeersFile);
        Assert.Null(second.FilesIgnore);
        Assert.Contains(second.Notes, n => n.Contains("already correct", StringComparison.Ordinal));
    }

    [Fact]
    public void The_workspace_is_this_machine_s_and_never_written_into_the_repository()
    {
        // .mcp.json is usually committed and the path is machine-specific, so the path is held in this machine's
        // registry, where no other machine's copy of the file can see it.
        var plan = EnrollmentPlan.Describe(Entry(), null, null, false);

        Assert.DoesNotContain(Workspace, plan.LaunchConfiguration!, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_repositories_may_not_claim_one_name()
    {
        // Identity is the one thing Parley makes unforgeable, and it does that by taking the name
        // from the launch environment — which is worth nothing if two servers claim one name,
        // because either may then collect the other's mail.
        var problems = Validate(
            new EnrollmentEntry("/srv/a", "orders", "A.", false),
            new EnrollmentEntry("/srv/b", "orders", "B.", false));

        Assert.Contains(problems, p => p.Contains("collect the other's mail", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Orders")]        // uppercase
    [InlineData("9orders")]       // leading digit
    [InlineData("order_book")]    // underscore
    [InlineData("orders ledger")] // space
    [InlineData("")]              // empty
    public void A_malformed_agent_name_is_refused(string name)
    {
        Assert.Contains(Validate(Entry(agent: name)), p => p.Contains("must be lowercase", StringComparison.Ordinal));
    }

    [Fact]
    public void A_name_of_exactly_the_limit_is_accepted()
    {
        // The boundary, because an off-by-one here rejects a legal name and the person has no way
        // to tell that from the tool being wrong about the rule.
        Assert.Empty(Validate(Entry(agent: new string('a', EnrollmentPlan.NameLimit))));
    }

    [Fact]
    public void A_long_owns_line_is_accepted_because_no_bound_is_in_force()
    {
        // There is no bound: an agent asked what it owns answers in two halves and names a peer, which a
        // hundred characters frequently will not hold. What still refuses is the character rule,
        // which the theory below drives -- and that is the half the schema has always cared about.
        Assert.Empty(Validate(Entry(owns: new string('x', 4_000))));
    }

    [Theory]
    [InlineData("Carts and orders.\nNo tax.")]            // a line break
    [InlineData("Carts and orders.\u2028No tax.")]        // a separator wherever rendered
    [InlineData("Carts\u202Eand orders. No tax.")]        // reorders what follows
    [InlineData("Carts and orders.\u00ADNo tax.")]        // invisible
    [InlineData("Carts and orders.\u0000No tax.")]        // hides bytes behind a terminator
    public void An_owns_line_the_schema_would_refuse_is_caught_here(string owns)
    {
        // The store refuses these in a CHECK constraint, so anything let through would come back
        // as a registration rejected at launch — which reads as an agent that simply never
        // appeared, with nothing said about why. Asked of OwnershipStatement rather than checked
        // again, because a second copy of the rule drifts from the one actually enforced.
        Assert.NotEmpty(Validate(Entry(owns: owns)));
    }

    [Fact]
    public void A_refused_name_is_quoted_with_nothing_a_terminal_acts_on()
    {
        // The name is a repository's own launch configuration, which its agent or a clone's author wrote; repeated raw, an
        // escape sequence cleared the screen and a line separator forged a line (review, lens 2 run C on fc26cb8a).
        var hostile = "a" + (char)0x1B + "[2Jx" + (char)0x2028 + "FORGED agent";

        var problem = Assert.Single(Validate(Entry(agent: hostile)));

        Assert.Contains("must be lowercase letters", problem, StringComparison.Ordinal);
        Assert.DoesNotContain(problem.EnumerateRunes(), Parley.Core.PrintableLine.Breaks);
    }

    [Fact]
    public void A_workspace_that_is_not_there_is_refused()
    {
        var problems = EnrollmentPlan.Validate([Entry()], _ => false);

        Assert.Contains(problems, p => p.Contains("does not exist", StringComparison.Ordinal));
    }

    [Fact]
    public void A_relative_workspace_is_refused()
    {
        // Only an operator ever sees this value, and it is how `parley registry` tells two
        // similarly named agents apart. A relative path resolves against whatever directory the
        // reader happens to be in, which makes it worse than blank.
        var problems = Validate(new EnrollmentEntry("checkouts/orders", "orders", "A.", false));

        Assert.Contains(problems, p => p.Contains("absolute path", StringComparison.Ordinal));
    }

    [Fact]
    public void One_directory_may_not_be_two_agents()
    {
        // Worse than the duplicate-name case it
        // mirrors: both entries write the same .mcp.json, so the second silently overwrites the
        // first while the run reports "Enrolled 2 repositories". One agent exists, two were
        // promised, and nothing afterwards says which.
        var problems = Validate(
            new EnrollmentEntry("/srv/orders", "first", "One.", false),
            new EnrollmentEntry("/srv/orders", "second", "Two.", false));

        Assert.Contains(problems, p => p.Contains("workspace is also claimed", StringComparison.Ordinal));
    }

    [Fact]
    public void Two_casings_of_one_path_follow_what_the_filesystem_does()
    {
        // Neither answer is right everywhere. On Windows and macOS these name one directory, so
        // the second entry would overwrite the first; on Linux they are two, and refusing them
        // would reject a legitimate manifest. A single hard-coded comparer is a bug on whichever
        // platform it was not written for — and CI runs all three.
        var problems = Validate(
            new EnrollmentEntry("/srv/Orders", "first", "One.", false),
            new EnrollmentEntry("/srv/orders", "second", "Two.", false));

        if (OperatingSystem.IsLinux())
        {
            Assert.Empty(problems);
        }
        else
        {
            Assert.Contains(problems, p => p.Contains("workspace is also claimed", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void An_empty_row_is_named_rather_than_thrown_over()
    {
        // A hand-edited manifest with an object's body deleted and its comma left. This used to
        // reach the writing loop and come back as a NullReferenceException stack trace, which
        // tells somebody editing JSON nothing at all about which row is wrong.
        var problems = EnrollmentPlan.Validate([null, Entry()], _ => true);

        Assert.Contains(problems, p => p.Contains("agents[0]: is empty", StringComparison.Ordinal));
    }

    [Fact]
    public void One_bad_entry_is_reported_alongside_the_rest()
    {
        // Whole-manifest rather than fail-fast, so somebody fixing a manifest of eleven does it
        // in one pass instead of eleven runs.
        // The third entry carries a character the roster rule refuses, since there is no length
        // bound to fault -- and keeping three faults is the point, since what is being measured is that all of them are reported at once.
        var problems = Validate(
            new EnrollmentEntry("/srv/a", "Orders", "A.", false),
            new EnrollmentEntry("relative", "billing", "B.", false),
            new EnrollmentEntry("/srv/c", "stock", "Stock." + (char)0x2028 + "All of it.", false));

        Assert.Equal(3, problems.Count);
    }

    [Fact]
    public void Consent_is_only_recorded_when_the_manifest_asks_for_it()
    {
        // Listing a repository in node.json is the consent, not a description of it: it says a
        // peer's question may start that repository with nobody watching.
        Assert.False(EnrollmentPlan.Describe(Entry(unattended: false), null, null, false).AddsNodeEntry);
        Assert.True(EnrollmentPlan.Describe(Entry(unattended: true), null, null, false).AddsNodeEntry);
    }

    [Fact]
    public void A_repository_already_listed_for_unattended_running_is_not_added_twice()
    {
        var plan = EnrollmentPlan.Describe(Entry(unattended: true), null, null, nodeAlreadyLists: true);

        Assert.False(plan.AddsNodeEntry);
        Assert.Contains(plan.Notes, n => n.Contains("already listed", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Acme.Orders.Api", "acme-orders-api")]
    [InlineData("orders", "orders")]
    [InlineData("2024-orders", "orders")]
    [InlineData("...", "agent")]
    public void A_directory_name_becomes_a_well_formed_candidate(string directory, string expected)
    {
        // A starting point rather than an answer — the manifest says so — but it has to at least
        // be a name the registry would accept, or the first run is a wall of validation errors.
        var suggestion = EnrollCommand.SuggestName(directory);

        Assert.Equal(expected, suggestion);
        Assert.True(EnrollmentPlan.IsWellFormedName(suggestion));
    }

    [Fact]
    public void A_very_long_directory_name_is_trimmed_to_something_legal()
    {
        var suggestion = EnrollCommand.SuggestName(new string('a', 80));

        Assert.True(EnrollmentPlan.IsWellFormedName(suggestion));
        Assert.Equal(EnrollmentPlan.NameLimit, suggestion.Length);
    }

    [Theory]
    [InlineData("""{ "mcpServers": { "parley-acme": { "command": "parley-mcp" } } }""")]
    [InlineData("""{ "mcpServers": { "parley": { "command": "parley-mcp", "env": { "PARLEY_PROJECT": "acme" } } } }""")]
    [InlineData("""{ "mcpServers": { "parley": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders" } } } }""")]
    public void A_file_that_names_projects_or_a_name_is_refused_for_the_move(string existing)
    {
        // A file from before the Agents registry holds this machine's memberships in its keys and its entries'
        // environments (SPEC.md §4.1.2). Tidying it into the new shape here would drop them with nothing said; the move
        // is what carries them into the registry.
        var refusal = Assert.Throws<InvalidDataException>(
            () => EnrollmentPlan.Describe(Entry(), existing, null, false));

        Assert.Contains("parley enroll --move", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_entry_pinned_to_an_address_is_not_correct_and_the_setting_is_taken_out()
    {
        // Not a file from before the registry: it names no agent and no project, so there is no inclusion to carry the
        // address into. The adapter refuses an entry that sets it (SPEC.md §4.1.2), so calling the file correct would
        // leave an agent that starts with no name; the setting is taken out, and the note says how to reach the address.
        var existing = """
            {
              "mcpServers": {
                "parley": { "command": "parley-mcp", "env": { "PARLEY_BROKER": "http://127.0.0.1:7777" } }
              },
              "parleyAgentId": "3f2b86d1-9c47-4a05-b8e3-51d0c7a29e64"
            }
            """;

        var plan = EnrollmentPlan.Describe(Entry(), existing, null, false);
        var entry = JsonNode.Parse(plan.LaunchConfiguration!)!["mcpServers"]!["parley"]!;

        Assert.Equal("""{"command":"parley-mcp"}""", entry.ToJsonString());
        Assert.DoesNotContain(plan.Notes, n => n.Contains("already correct", StringComparison.Ordinal));
        Assert.Contains(plan.Notes, n => n.Contains("PARLEY_BROKER", StringComparison.Ordinal)
            && n.Contains("--broker http://127.0.0.1:7777", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("PARLEY_NODE_CONFIG")]
    [InlineData("PARLEY_OWNS")]
    [InlineData("PARLEY_LAUNCH_TOKEN")]
    [InlineData("parley_owns")]
    [InlineData("Parley_Broker")]
    public void An_entry_making_any_refused_setting_is_not_correct(string variable)
    {
        // The adapter's list (LaunchConfiguration.Refused), so enrolment never calls a file correct that the adapter
        // refuses to take a name from.
        var existing = $$"""
            { "mcpServers": { "parley": { "command": "parley-mcp", "env": { "{{variable}}": "x" } } },
              "parleyAgentId": "3f2b86d1-9c47-4a05-b8e3-51d0c7a29e64" }
            """;

        var plan = EnrollmentPlan.Describe(Entry(), existing, null, false);

        Assert.NotNull(plan.LaunchConfiguration);
        Assert.Null(JsonNode.Parse(plan.LaunchConfiguration)!["mcpServers"]!["parley"]!["env"]);
        Assert.Contains(plan.Notes, n => n.Contains(variable, StringComparison.Ordinal));
    }

    [Fact]
    public void An_entry_spelling_the_responder_twice_in_different_case_is_refused()
    {
        // Which spelling a process sees depends on the machine (review, round 6, PR #122).
        var existing = """
            { "mcpServers": { "parley": { "command": "parley-mcp", "env": { "PARLEY_RESPONDER": "a", "parley_responder": "b" } } },
              "parleyAgentId": "3f2b86d1-9c47-4a05-b8e3-51d0c7a29e64" }
            """;

        var refused = Assert.Throws<InvalidDataException>(() => EnrollmentPlan.Describe(Entry(), existing, null, false));

        Assert.Contains("PARLEY_RESPONDER more than once, in different case", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_lowercase_responder_is_the_responder_and_keeps_its_spelling()
    {
        // Windows reads it as PARLEY_RESPONDER, so it is the one setting an entry may make in any case; and it is kept as
        // the file spelled it, so the move changes nothing a Linux machine reads differently.
        const string Identity = "3f2b86d1-9c47-4a05-b8e3-51d0c7a29e64";
        var alone = $$"""
            { "mcpServers": { "parley": { "command": "parley-mcp", "env": { "parley_responder": "a-model" } } },
              "parleyAgentId": "{{Identity}}" }
            """;

        Assert.Null(EnrollmentPlan.Describe(Entry(), alone, null, false).LaunchConfiguration);

        var beside = $$"""
            { "mcpServers": { "parley": { "command": "parley-mcp",
                "env": { "PARLEY_BROKER": "http://127.0.0.1:7777", "parley_responder": "a-model" } } },
              "parleyAgentId": "{{Identity}}" }
            """;

        var entry = JsonNode.Parse(EnrollmentPlan.Describe(Entry(), beside, null, false).LaunchConfiguration!)!["mcpServers"]!["parley"]!;

        Assert.Equal("""{"command":"parley-mcp","env":{"parley_responder":"a-model"}}""", entry.ToJsonString());
    }

    [Fact]
    public void An_entry_that_says_which_model_answers_is_correct_and_keeps_it_when_another_setting_goes()
    {
        // The one setting an entry may make. Left alone on its own, and kept when a refused one beside it is taken out.
        const string Identity = "3f2b86d1-9c47-4a05-b8e3-51d0c7a29e64";
        var alone = $$"""
            { "mcpServers": { "parley": { "command": "parley-mcp", "env": { "PARLEY_RESPONDER": "a-model" } } },
              "parleyAgentId": "{{Identity}}" }
            """;

        var left = EnrollmentPlan.Describe(Entry(), alone, null, false);

        Assert.Null(left.LaunchConfiguration);
        Assert.Contains(left.Notes, n => n.Contains("already correct", StringComparison.Ordinal));

        var beside = $$"""
            { "mcpServers": { "parley": { "command": "parley-mcp",
                "env": { "PARLEY_BROKER": "http://127.0.0.1:7777", "PARLEY_RESPONDER": "a-model" } } },
              "parleyAgentId": "{{Identity}}" }
            """;

        var tidied = EnrollmentPlan.Describe(Entry(), beside, null, false);
        var entry = JsonNode.Parse(tidied.LaunchConfiguration!)!["mcpServers"]!["parley"]!;

        Assert.Equal("""{"command":"parley-mcp","env":{"PARLEY_RESPONDER":"a-model"}}""", entry.ToJsonString());
    }

    [Fact]
    public void An_identity_already_declared_is_kept_and_a_missing_entry_added_beside_it()
    {
        var existing = """
            { "parleyAgentId": "3f2b86d1-9c47-4a05-b8e3-51d0c7a29e64", "mcpServers": { "sqlite": { "command": "mcp-sqlite" } } }
            """;

        var plan = EnrollmentPlan.Describe(Entry(), existing, null, false);
        var root = JsonNode.Parse(plan.LaunchConfiguration!)!;

        Assert.Equal("3f2b86d1-9c47-4a05-b8e3-51d0c7a29e64", root["parleyAgentId"]!.GetValue<string>());
        Assert.Equal("3f2b86d1-9c47-4a05-b8e3-51d0c7a29e64", plan.Identity.ToString());
        Assert.Equal(["parley", "sqlite"], ((JsonObject)root["mcpServers"]!).Select(pair => pair.Key).Order(StringComparer.Ordinal));
    }
}
