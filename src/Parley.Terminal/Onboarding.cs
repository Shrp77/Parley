using Parley.Core;
using Parley.Setup;
using Terminal.Gui.App;

namespace Parley.Terminal;

/// <summary>
/// Enrolling a folder of repositories, from inside the surface.
/// </summary>
/// <remarks>
/// <para>
/// <b>It calls <see cref="EnrollCommand"/> rather than reimplementing enrolment</b>, so what is
/// written is what the command writes. What this surface supplies is the choosing.
/// </para>
/// <para>
/// <b>One step</b>: a folder picker, a list to tick, and a confirmation. What each repository owns is
/// asked of the agent, not typed here.
/// </para>
/// <para>
/// <b>Enrolling is the consent, and the door says so before anything is written.</b> A catalogued
/// repository can be started by a peer's request with nobody watching, which spends the owner's tokens —
/// so the count is named and the sentence is plain. A per-repository opt-in defaulting to off would leave
/// repositories enrolled, addressable and unstartable: an agent that cannot be started cannot answer.
/// </para>
/// </remarks>
internal static class Onboarding
{
    /// <summary>What the dialog is called.</summary>
    /// <remarks>
    /// Names what the act does (scan a folder for agents) rather than the act's jargon.
    /// </remarks>
    internal const string Title = "Enroll agents from folders";

    /// <summary>What the window listing the repositories is called.</summary>
    /// <param name="project">The project they would join, or null when none is named.</param>
    /// <returns>The caption.</returns>
    /// <remarks>
    /// The project first: ticking a repository makes it an agent of one particular project, and the caption
    /// is the one thing on that window certain to be read.
    /// </remarks>
    internal static string Caption(ProjectSettings? project) =>
        project is { } named ? $"{named.Name.Value}: {Title}" : Title;

    /// <summary>What the confirmation offers.</summary>
    internal const string Apply = "Enrol them";

    /// <summary>Opens the enrolment flow.</summary>
    /// <param name="app">The application the dialogs open in.</param>
    /// <param name="project">The project being enrolled into, or null when none is named.</param>
    /// <param name="deployment">Every project this machine describes.</param>
    /// <param name="manifestPath">Where this machine's projects live.</param>
    /// <param name="startedIn">Where the tool was started, so the picker opens somewhere useful.</param>
    /// <param name="lastBrowsed">The folder last browsed to, or null.</param>
    /// <param name="remember">Told where the person browsed, so the next run starts there.</param>
    /// <param name="queue">Runs the command, so the caller can wait for it.</param>
    /// <param name="done">Told what the command said.</param>
    /// <param name="saying">Told, per agent, what is happening to it while the enrolment runs, or null.</param>
    /// <returns>When the first dialog is open.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    internal static Task OpenAsync(
        IApplication app,
        ProjectSettings? project,
        IReadOnlyList<ProjectSettings>? deployment,
        string? manifestPath,
        string? startedIn,
        string? lastBrowsed,
        Action<string> remember,
        Action<Func<CancellationToken, Task>> queue,
        Func<string, Task> done,
        Action<string, string>? saying = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(done);
        ArgumentNullException.ThrowIfNull(remember);

        // **A picker rather than a field**: a typed path can only be reported wrong afterwards.
        var browsing = Browsing.ForFolderOfRepositories(Browsing.Opening(lastBrowsed, startedIn));
        var token = Prompting.Open(app, browsing);

        browsing.Done += (_, directory) =>
        {
            Prompting.Close(app, token);

            if (directory is null)
            {
                _ = done(string.Empty);

                return;
            }

            Offer(app, directory, project, deployment, manifestPath, remember, queue, done, saying);
        };

        return Task.CompletedTask;
    }

    /// <summary>Shows what was found and takes the ones to enrol.</summary>
    private static void Offer(
        IApplication app,
        string directory,
        ProjectSettings? project,
        IReadOnlyList<ProjectSettings>? deployment,
        string? manifestPath,
        Action<string> remember,
        Action<Func<CancellationToken, Task>> queue,
        Func<string, Task> done,
        Action<string, string>? saying)
    {
        // Read beside this machine's registry, so a checkout already enrolled is offered under the name it has here.
        var found = EnrollCommand.Find(
            directory, ProjectResolution.NodeConfig(null, Environment.GetEnvironmentVariable, manifestPath).Value);

        if (found.Count == 0)
        {
            _ = done($"No git repositories directly under {Safe.Text(directory)}.");

            return;
        }

        // **A repository inside the folder is remembered, not the folder.** What is remembered is shared with
        // adding one repository, and the next picker opens beside it, at its parent, which is where the
        // repositories are.
        remember(found[0].Workspace);

        // **Nothing starts ticked.** `--all` on the command line is for scripts; a person looking at
        // a list of thirty has not yet said yes to any of them, and a pre-ticked list is a default
        // that enrols whatever they did not notice.
        var rows = found
            .Select(entry => new Tickable(entry.Agent, Note(entry), Ticked: false, Owns(entry)))
            .ToList();

        var ticking = new TickDialog(
            Caption(project),
            $"{found.Count} repositories under {Safe.Text(directory)}. Tick the ones that should "
            + "become agents"
            + (project is { } named ? $" of {named.Name.Value}" : string.Empty)
            + ".",
            rows);

        var token = Prompting.Open(app, ticking);

        ticking.Done += (_, chosen) =>
        {
            Prompting.Close(app, token);

            if (chosen is null)
            {
                _ = done(string.Empty);

                return;
            }

            var wanted = chosen
                .Select((row, index) => (row, index))
                .Where(pair => pair.row.Ticked)
                .Select(pair => found[pair.index] with { Enroll = true })
                .ToArray();

            if (wanted.Length == 0)
            {
                _ = done("Nothing was ticked, so nothing was enrolled.");

                return;
            }

            Confirm(app, wanted, project, deployment, manifestPath, queue, done, saying);
        };
    }

    /// <summary>What is worth knowing about a repository before ticking it.</summary>
    /// <remarks>
    /// <para>
    /// Read off the row the command produced rather than worked out here, so the note and what the
    /// command will do cannot disagree. What a scan reads is the repository's own
    /// text, so it is neutralised: <see cref="Safe"/> exists because a control character in somebody
    /// else's file can otherwise draw whatever it likes on this screen.
    /// </para>
    /// <para>
    /// Internal rather than private so that a test can press on the composition itself; a test that
    /// built the row from <see cref="EnrollmentEntry.Note"/> would pass whatever this method did.
    /// </para>
    /// </remarks>
    internal static string Note(EnrollmentEntry entry)
    {
        // The row's own note ("worktree of another checkout", "already an agent", "has an .mcp.json"), so
        // the note and the command cannot disagree.
        //
        // Not neutralised: it is one of three fixed phrases this program chooses. The owns line is its
        // own column, in `Owns`, so this column holds only those phrases and lines up.
        ArgumentNullException.ThrowIfNull(entry);

        return entry.Note;
    }

    /// <summary>What a repository says it owns, for its own column, or empty.</summary>
    /// <remarks>
    /// Neutralised, because it is the repository's own text: <see cref="Safe"/> exists because a control
    /// character in somebody else's file can otherwise draw whatever it likes on this screen. The grid
    /// gives it its own column so it lines up.
    /// </remarks>
    internal static string Owns(EnrollmentEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return entry.Owns is { Length: > 0 } owns ? Safe.Text(owns) : string.Empty;
    }

    /// <summary>What is asked before the repositories ticked are enrolled.</summary>
    /// <param name="wanted">The repositories.</param>
    /// <param name="project">The project they join, or null.</param>
    /// <param name="registry">This machine's registry, or null when there is none to read.</param>
    /// <returns>The question, with who leaves another computer's project of that name.</returns>
    internal static string Asked(IReadOnlyList<EnrollmentEntry> wanted, ProjectSettings? project, string? registry) =>
        EnrolmentConsent.Says(wanted.Count, project?.Name)
        + (project is not null && registry is not null
            && EnrollCommand.LeavingFrom([.. wanted.Select(entry => entry.Workspace)], EnrollCommand.Registered(registry), project.Name.Value) is { } leaving
                ? $"{Environment.NewLine}{Environment.NewLine}{Safe.Text(leaving)}"
                : string.Empty);

    /// <summary>States what enrolling costs, then does it.</summary>
    private static void Confirm(
        IApplication app,
        IReadOnlyList<EnrollmentEntry> wanted,
        ProjectSettings? project,
        IReadOnlyList<ProjectSettings>? deployment,
        string? manifestPath,
        Action<Func<CancellationToken, Task>> queue,
        Func<string, Task> done,
        Action<string, string>? saying)
    {
        // Said before anything is configured, and it names the number. "Some repositories" is a sentence
        // somebody agrees to without weighing; a count is one they can.
        //
        // The sentence is `EnrolmentConsent`'s, shared with `parley enroll`, so the two surfaces cannot drift.
        var asking = Prompting.Choose(
            Apply,
            Asked(wanted, project, ProjectResolution.NodeConfig(null, Environment.GetEnvironmentVariable, manifestPath).Value),
            ["Not now", Apply]);

        var token = Prompting.Open(app, asking);

        asking.Done += (_, chosen) =>
        {
            Prompting.Close(app, token);

            if (chosen != Apply)
            {
                _ = done(string.Empty);

                return;
            }

            // **Every agent chosen is shown as starting the moment the person agrees**, not when the work
            // reaches the front of the queue: each agent is started and waited for in turn, which can take
            // the better part of a minute. Shown on each agent's row rather than on the message line.
            foreach (var entry in wanted)
            {
                saying?.Invoke(entry.Agent, Waiting);
            }

            // The node catalogue is resolved the way every other command resolves it, so a machine
            // configured by environment or by project gets the same answer here as from a shell. Resolved
            // here and handed in, never read at the bottom of the call (surfaces/building.md).
            queue(cancellationToken => RunAsync(
                wanted,
                project,
                ProjectResolution.NodeConfig(null, Environment.GetEnvironmentVariable, manifestPath),
                manifestPath,
                done,
                saying,
                cancellationToken));
        };
    }

    /// <summary>What an agent's row says between the person agreeing and its turn to be started.</summary>
    internal const string Waiting = "queued";

    /// <summary>Runs the enrolment and says, in one line, what came of it.</summary>
    /// <remarks>
    /// <para>
    /// <b>It says what happened, not everything the command wrote for a shell</b>: which agents joined, and
    /// whether each came up; the agents pane beside it shows the rest.
    /// </para>
    /// <para>
    /// A failure still says why, in the command's own words: that is the one thing a person needs when it
    /// did not work, and a summary of it would take away which rule was broken.
    /// </para>
    /// </remarks>
    internal static async Task RunAsync(
        IReadOnlyList<EnrollmentEntry> wanted,
        ProjectSettings? project,
        Resolved nodeConfig,
        string? manifestPath,
        Func<string, Task> done,
        Action<string, string>? saying,
        CancellationToken cancellationToken)
    {
        var said = new StringWriter();
        var complained = new StringWriter();

        // The command says which agent it is starting and what it is waiting on, as it happens.
        var outcome = new EnrolmentOutcome(saying);

        var code = await EnrollCommand
            .EnrolAsync(
                wanted,
                describe: false,
                nodeConfig,
                said,
                complained,
                project,
                manifestPath,
                cancellationToken,
                outcome)
            .ConfigureAwait(false);

        await done(Summary(code, outcome, complained.ToString())).ConfigureAwait(false);
    }

    /// <summary>
    /// What the message line says when an enrolment is over: what the person must still do, and why it failed if it did.
    /// </summary>
    /// <param name="code">The command's exit code.</param>
    /// <param name="outcome">What it recorded.</param>
    /// <param name="complained">What it wrote as errors.</param>
    /// <returns>Why nothing was enrolled, or what is left to the person, or empty when neither.</returns>
    /// <remarks>
    /// <para>
    /// <b>A success says only what is left to the person.</b> Each agent's row showed what was happening to it while it
    /// happened, and the list drawn afterwards shows where each one landed -- running, or never run yet. A sentence
    /// restating that is clutter. An older Peers section to move, or a <c>.parley</c> left alone, is on no row, so it is
    /// said here in the command's own words (<see cref="ToDo"/>).
    /// </para>
    /// <para>
    /// A failure still says why, in the command's own words: nothing is on any row to say it, and a summary of
    /// it would take away which rule was broken. Joined through <see cref="Reports.Sentences"/>, never with a
    /// line break: the message line makes every control character visible on purpose.
    /// </para>
    /// </remarks>
    internal static string Summary(int code, EnrolmentOutcome outcome, string complained)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(complained);

        if (code == 0 && outcome.EnrolledAgents.Count > 0)
        {
            return Reports.Sentences(ToDo(outcome));
        }

        var why = complained
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd())
            .ToList();

        // A run stopped by a later repository has still enrolled the ones before it, and what they need is still true.
        return Reports.Sentences([.. why, "Nothing was enrolled.", .. ToDo(outcome)]);
    }

    /// <summary>What the person must still do in the repositories an enrolment wrote into, one sentence each.</summary>
    /// <param name="outcome">What the enrolment recorded.</param>
    /// <returns>Each of <see cref="EnrolmentOutcome.Notices"/>, after its role.</returns>
    /// <remarks>
    /// The command's sentence word for word, so what the documentation quotes from <c>parley enroll</c> is what this
    /// surface shows; the role goes first because the command says it in a heading above the sentence. Neutralised,
    /// since a path in one is the repository's own.
    /// </remarks>
    internal static IEnumerable<string> ToDo(EnrolmentOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        return outcome.Notices.Select((EnrolmentNotice notice) => $"{Safe.Text(notice.Role)}: {Safe.Text(notice.Says)}");
    }
}
