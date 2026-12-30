using System.Text;
using System.Globalization;
using System.Text.Json.Nodes;
using Parley.Configuration;
using Parley.Core;

namespace Parley.Setup;

/// <summary>
/// Making one repository an agent of a project, and unmaking it.
/// </summary>
/// <remarks>
/// <para>
/// <b>One writer, because two would disagree.</b> The files that make a repository an agent are
/// its launch configuration and its line in a project's catalogue, and until this existed only
/// <c>parley enroll apply</c> wrote them — driven by a manifest, in bulk. The terminal adds one
/// repository at a time and has no manifest, and reimplementing the writes there would have been
/// a second writer. So the writing lives here and both callers use it.
/// </para>
/// <para>
/// <b><see cref="WithdrawAsync(string?, string?, AgentName, CancellationToken)"/> is written beside <see cref="AddAsync"/>,
/// and is not its inverse.</b> Adding enrols the checkout and includes it in a project; withdrawing takes out that one
/// inclusion and nothing else (SPEC.md §4.1.2). Undoing everything adding did would take the checkout out of its other
/// projects, which nobody asked for, and would have to infer from shared files what the other projects still need.
/// </para>
/// <para>
/// <b>The instructions file is never rewritten, and withdrawing never touches it at all.</b>
/// Adding appends one line pointing to <c>.parley/peers.md</c> when the file has no <c>## Peers</c> section, and does
/// nothing to it when it has one: an older section is moved by <c>/parley:write-peers</c>, which reads its lines, because
/// nothing here can tell a line the project added from a line a tool did. <c>.parley/peers.md</c> and
/// <c>.parley/files/.gitignore</c> are written only where nothing is. Withdrawing reads and writes no repository file,
/// and says the repository is as it was rather than leaving somebody to wonder.
/// </para>
/// </remarks>
public static class Enrolment
{
    /// <summary>The launch configuration's name, in every repository.</summary>
    public const string LaunchFile = ".mcp.json";

    /// <summary>Text without a byte-order mark.</summary>
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Text with one, for a file that already had one.</summary>
    private static readonly UTF8Encoding Utf8WithMark = new(encoderShouldEmitUTF8Identifier: true);

    /// <summary>The launch configuration of a repository.</summary>
    /// <param name="workspace">The repository directory.</param>
    /// <returns>The path, whether or not anything is there.</returns>
    public static string LaunchPath(string workspace) => Path.Combine(workspace, LaunchFile);

    /// <summary>The Antigravity workspace MCP configuration inside a repository.</summary>
    /// <param name="workspace">The repository directory.</param>
    /// <returns>The path, whether or not anything is there.</returns>
    internal static string ClientMcpPath(string workspace) =>
        Path.Combine(workspace, AgentRunner.AntigravityMcpRelativePath);

    /// <summary>
    /// Writes what a plan decided, and says which files changed.
    /// </summary>
    /// <param name="decide">
    /// Given the launch configuration and the standing instructions as they stand — each null when
    /// there is none — says what to write. Called while both are held, so that reading one and
    /// replacing it are one act.
    /// </param>
    /// <param name="workspace">The repository the plan is for.</param>
    /// <param name="instructionsPath">Where its standing instructions live.</param>
    /// <param name="cancellationToken">Stops the writes.</param>
    /// <returns>
    /// What was decided, every path written in the order written, and anything the writing itself
    /// had to say — which is only ever a file it declined to touch, since everything else was decided
    /// before the writing began.
    /// </returns>
    /// <remarks>
    /// <para>
    /// <b>The caller holds this machine's registry lock (<see cref="LockAsync"/>) across the call.</b> This takes none of its
    /// own: the launch configuration and the instructions are only opened, shared, and replaced whole, so two writers not
    /// holding the lock could each read and each replace, and one's change would be lost.
    /// </para>
    /// <para>
    /// The byte-order mark a file already had is kept. <c>ReadAllText</c> strips one and
    /// <c>WriteAllText</c> does not put it back, so appending a block to a file that had one
    /// rewrites every byte of it — a whole-file diff for a twelve-line addition, in the file a
    /// project reads on every turn.
    /// </para>
    /// </remarks>
    public static Task<(RepositoryPlan Plan, IReadOnlyList<string> Written, IReadOnlyList<string> Said)> WriteAsync(
        Func<string?, string?, RepositoryPlan> decide,
        string workspace,
        string instructionsPath,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decide);

        return WriteWithRunnerFileAsync(
            (launch, instructions, _) => decide(launch, instructions),
            workspace,
            instructionsPath,
            readClientMcp: false,
            cancellationToken);
    }

    /// <summary>
    /// Writes what a plan decided, as <see cref="WriteAsync"/> does, and the runner's own MCP configuration when it reads
    /// one (<c>.agents/mcp_config.json</c> for Antigravity), held under the same lock.
    /// </summary>
    /// <param name="decide">As <see cref="WriteAsync"/> takes it, given the runner's file as well, null when absent.</param>
    /// <param name="workspace">The repository the plan is for.</param>
    /// <param name="instructionsPath">Where its standing instructions live.</param>
    /// <param name="readClientMcp">Whether the runner reads a configuration file of its own.</param>
    /// <param name="cancellationToken">Stops the writes.</param>
    /// <returns>As <see cref="WriteAsync"/> returns.</returns>
    internal static async Task<(RepositoryPlan Plan, IReadOnlyList<string> Written, IReadOnlyList<string> Said)> WriteWithRunnerFileAsync(
        Func<string?, string?, string?, RepositoryPlan> decide,
        string workspace,
        string instructionsPath,
        bool readClientMcp,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decide);

        var written = new List<string>();
        var said = new List<string>();
        RepositoryPlan plan;
        var clientMcpPath = ClientMcpPath(workspace);

        // The launch configuration is held across the decision and the write, for the reason
        // AddAsync holds it: reading it, deciding, and writing it back without exclusion is a lost
        // update, and this is the path `parley enroll` takes.
        using (var held = await HoldAsync(LaunchPath(workspace), cancellationToken).ConfigureAwait(false))
        {
            // Launch then instructions, the order AddAsync takes them in after the catalogue. Two
            // runs acquiring in opposite orders is how each comes to hold the half the other wants.
            var (notes, declined) = await HoldInstructionsAsync(instructionsPath, cancellationToken)
                .ConfigureAwait(false);

            using (notes)
            using (var clientHeld = readClientMcp
                ? await HoldInCheckedFolderAsync(clientMcpPath, cancellationToken).ConfigureAwait(false)
                : null)
            {
                var mark = notes is not null && HeldHasByteOrderMark(notes);
                var launchText = held is null ? null : await ReadHeldAsync(held, cancellationToken).ConfigureAwait(false);

                (var instructionsText, declined) =
                    await ReadInstructionsAsync(notes, declined, instructionsPath, cancellationToken).ConfigureAwait(false);

                plan = decide(launchText, instructionsText, await ReadRunnerFileAsync(clientHeld, cancellationToken).ConfigureAwait(false));

                if (plan.LaunchConfiguration is { } launch)
                {
                    var path = LaunchPath(workspace);

                    await OverwriteHeldAsync(held, path, launch, cancellationToken).ConfigureAwait(false);
                    written.Add(path);
                }

                if (plan.ClientMcpConfiguration is { } clientMcp)
                {
                    EnsureCheckedFolder(Path.GetDirectoryName(clientMcpPath)!);
                    await OverwriteHeldAsync(clientHeld, clientMcpPath, clientMcp, cancellationToken).ConfigureAwait(false);
                    written.Add(clientMcpPath);
                }

                if (plan.Instructions is { } instructions)
                {
                    if (declined is not null)
                    {
                        said.Add(declined);
                    }
                    else
                    {
                        await OverwriteHeldAsync(
                            notes,
                            instructionsPath,
                            instructions,
                            cancellationToken,
                            mark ? Utf8WithMark : Utf8).ConfigureAwait(false);

                        written.Add(instructionsPath);
                    }
                }

                WriteParleyFolder(workspace, plan, written, said);
            }
        }

        return (plan, written, said);
    }

    /// <summary>Why the folder holding the runner's own configuration may not be written in, or null when it may.</summary>
    /// <param name="folder">The folder: <c>.agents</c> for Antigravity.</param>
    /// <returns>Null when nothing is there or it is a folder on this machine that is not a link; otherwise why not.</returns>
    /// <remarks>
    /// <b>A link is refused even when it stays on this machine</b>, as <see cref="ParleyFolder.Make"/> refuses one: the folder
    /// is a tracked path, so a clone can ship it as a link, and a write through one lands in whatever it points at. Unlike
    /// the <c>.parley</c> files this refuses the enrolment rather than going on without the file, because an agent whose
    /// runner finds no <c>parley</c> server has no Parley tools at all, as with a refused <c>.mcp.json</c>.
    /// </remarks>
    internal static string? RunnerFolderRefusal(string folder)
    {
        switch (LocalOpen.Itself(folder))
        {
            case LocalOpenStatus.Missing:
                return null;
            case LocalOpenStatus.Changed:
                return $"{folder} is a link, and Parley does not write through one";
        }

        return LocalOpen.Folder(folder) switch
        {
            LocalOpenStatus.Opened => null,
            LocalOpenStatus.OffThisMachine => $"{folder} leads to another machine, and Parley does not look up a path there",
            _ => $"{folder} is a link or is not a folder Parley can write into",
        };
    }

    /// <summary>What an enrolment that writes nothing would find in the runner's own server file.</summary>
    /// <param name="workspace">The repository.</param>
    /// <returns>Its text, or null when it is not there.</returns>
    /// <exception cref="InvalidDataException">The write would refuse it, for the reason the message gives.</exception>
    /// <exception cref="System.Text.Json.JsonException">It is longer than any file Parley reads.</exception>
    /// <exception cref="IOException">Something is there and could not be read.</exception>
    internal static string? PlannedRunnerFile(string workspace)
    {
        var path = ClientMcpPath(workspace);
        var folder = Path.GetDirectoryName(path)!;

        if (RunnerFolderRefusal(folder) is { } refused)
        {
            throw new InvalidDataException(refused);
        }

        if (LocalOpen.Folder(folder) != LocalOpenStatus.Opened)
        {
            return null;
        }

        var (read, text) = LocalOpen.ReadText(path, json: true);

        return read is LocalOpenStatus.OffThisMachine or LocalOpenStatus.Changed
            ? throw new InvalidDataException($"{path} leads to another machine, and Parley does not look up a path there")
            : text;
    }

    private static Task<FileStream?> HoldInCheckedFolderAsync(string path, CancellationToken cancellationToken) =>
        RunnerFileRefusal.MarkAsync(async () =>
        {
            var folder = Path.GetDirectoryName(path)!;

            if (RunnerFolderRefusal(folder) is { } refused)
            {
                throw new InvalidDataException(refused + ".");
            }

            return LocalOpen.Folder(folder) == LocalOpenStatus.Opened
                ? await HoldAsync(path, cancellationToken).ConfigureAwait(false)
                : null;
        });

    private static async Task<string?> ReadRunnerFileAsync(FileStream? held, CancellationToken cancellationToken) =>
        held is null
            ? null
            : await RunnerFileRefusal.MarkAsync(() => ReadHeldAsync(held, cancellationToken)).ConfigureAwait(false);

    private static void EnsureCheckedFolder(string folder) =>
        _ = RunnerFileRefusal.Mark(() =>
            // Asked again, and made the way the .parley folder is: whatever was there when the plan looked may have changed.
            (RunnerFolderRefusal(folder) ?? ParleyFolder.Make(folder)) is { } refused
                ? throw new InvalidDataException(refused.TrimEnd('.') + ".")
                : folder);

    /// <summary>What is already in a repository's <c>.parley</c> folder, for the plan to leave as found.</summary>
    /// <param name="workspace">The repository.</param>
    /// <returns>Whether something is at <c>.parley/peers.md</c>, and at <c>.parley/files/.gitignore</c>.</returns>
    /// <remarks>
    /// Asked of each path itself, following no link: something there that is a link, or cannot be read, is left as found
    /// rather than written over.
    /// </remarks>
    internal static (bool Peers, bool FilesIgnore) ParleyFilesThere(string workspace) =>
        (ParleyFolder.There(ParleyFolder.PeersOf(workspace)), ParleyFolder.There(ParleyFolder.IgnoreOf(workspace)));

    /// <summary>Writes the <c>.parley</c> files a plan decided, each only where nothing is.</summary>
    /// <param name="workspace">The repository.</param>
    /// <param name="plan">What was decided.</param>
    /// <param name="written">Every path written, to which these are added.</param>
    /// <param name="said">What the writing had to say, to which a declined folder or file is added.</param>
    /// <remarks>
    /// <para>
    /// <b>Under the registry's lock, as the other two files are</b>, so no lock file of its own lands in a checkout.
    /// </para>
    /// <para>
    /// <b>A folder that is a link, a file, or off this machine is declined with a sentence, and nothing is written in
    /// it</b> (<see cref="ParleyFolder.Make"/>), as a linked instructions file is: these are the least of the writes, and a
    /// repository is an agent without them. A file that appeared since the plan looked is left as it is, never written
    /// over (<see cref="LocalOpen.Publish"/> puts a new file only where nothing is).
    /// </para>
    /// </remarks>
    private static void WriteParleyFolder(string workspace, RepositoryPlan plan, List<string> written, List<string> said)
    {
        if (plan.PeersFile is null && plan.FilesIgnore is null)
        {
            return;
        }

        var folder = ParleyFolder.Of(workspace);

        if (ParleyFolder.Make(folder) is { } refused)
        {
            said.Add(Declining(folder, refused));

            return;
        }

        if (plan.PeersFile is { } peers)
        {
            CreateOnly(ParleyFolder.PeersOf(workspace), peers, written, said);
        }

        if (plan.FilesIgnore is { } ignore)
        {
            var files = ParleyFolder.FilesOf(workspace);

            if (ParleyFolder.Make(files) is { } notFiles)
            {
                said.Add(Declining(files, notFiles));
            }
            else
            {
                CreateOnly(ParleyFolder.IgnoreOf(workspace), ignore, written, said);
            }
        }
    }

    /// <summary>Puts a new file where nothing is, or says why it did not.</summary>
    /// <param name="path">The file.</param>
    /// <param name="text">What it holds.</param>
    /// <param name="written">Where the path is added when it was written.</param>
    /// <param name="said">Where the reason is added when it was not.</param>
    private static void CreateOnly(string path, string text, List<string> written, List<string> said)
    {
        if (ParleyFolder.There(path))
        {
            said.Add(Declining(path, "something is already there"));

            return;
        }

        try
        {
            LocalOpen.Publish(path, Utf8.GetBytes(text), held: null);
            written.Add(path);
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            said.Add(Declining(path, OneLine(failed.Message)));
        }
    }

    private static string OneLine(string text) => Quoting.Flat(text.TrimEnd().TrimEnd('.'));

    /// <summary>Turns a failure arriving after files have changed into one that says which.</summary>
    /// <param name="cause">What went wrong.</param>
    /// <param name="written">Everything already changed on disk.</param>
    /// <returns>The failure to raise instead.</returns>
    /// <remarks>
    /// <para>
    /// <b>Three files are written in order and the exception carried only the last one's reason.</b>
    /// A catalogue that cannot be written arrives after the launch configuration has been replaced —
    /// so the run reports a failure, the person's reasonable reading is that nothing happened, and
    /// what has actually happened is a repository announcing itself as an agent that no node will
    /// ever start. *The damage is not the failure, it is the report*, which this repository has now
    /// written down in three features.
    /// </para>
    /// <para>
    /// <b>Reported rather than rolled back.</b> Undoing a write is another write that can fail the
    /// same way, on a file whose previous contents this would have to have kept — and the previous
    /// contents include other people's servers. The state left behind is a working attended agent
    /// that is not startable unattended, which is an ordinary configuration; being told is what was
    /// missing.
    /// </para>
    /// <para>
    /// Cancellation is deliberately not wrapped: it is somebody pressing Ctrl+C, and callers and
    /// tests both distinguish it by type. The files it leaves are the same, and
    /// <see cref="OverwriteHeldAsync"/> is what keeps each of them whole.
    /// </para>
    /// </remarks>
    private static InterruptedEnrolment Interrupted(Exception cause, IReadOnlyList<string> written) =>
        new(
            $"{cause.Message} This did not finish, and had already changed "
            + $"{string.Join(", ", written.Select(Quoting.Flat))}. Nothing is undone automatically, "
            + "because undoing a write is another write that can fail the same way: re-run once the "
            + "fault is fixed, or withdraw.",
            cause,
            [.. written]);

    /// <summary>What a declined instructions file currently holds, for the plan's sake.</summary>
    /// <param name="declined">Why it was declined, or null when it simply is not there.</param>
    /// <param name="path">Where it lives.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>Its text, or null.</returns>
    /// <remarks>
    /// Read unheld, and only ever to decide. A declined file is one nothing is going to write, so
    /// the read is safe where the write is not — and without it the plan would report a *create* for
    /// a file that plainly exists, which reads as a fault in the tool rather than as a link refused.
    /// </remarks>
    internal static Task<string?> DeclinedTextAsync(
        string? declined,
        string path,
        CancellationToken cancellationToken)
    {
        // Walked before it is read (lens 2 run 126): a repository can ship its instructions file as a link, and the plan's
        // read of a declined one followed a link to a share, signing in to that host as the person.
        cancellationToken.ThrowIfCancellationRequested();

        // Prose, so read whole as ReadHeldProseAsync reads a held one; opened part by part (LocalOpen), so nothing is
        // looked up through a link that appeared after a check (lens 2 round 13).
        try
        {
            return Task.FromResult(declined is null ? null : LocalOpen.ReadText(path, json: false).Text);
        }
        catch (IOException)
        {
            return Task.FromResult<string?>(null);
        }
    }

    /// <summary>What a path is a link to, or null when it is an ordinary file.</summary>
    /// <param name="path">The file.</param>
    /// <returns>Its target, or null.</returns>
    /// <remarks>
    /// <para>
    /// <b>Every file this tooling writes inside a checkout asks this first.</b> Both of them are
    /// tracked, so a repository can ship either as a link — and this tooling is pointed at directories
    /// of clones somebody else wrote. Following one turns a clone into a write wherever the link says.
    /// </para>
    /// <para>
    /// <b>And every file it reads out of one.</b> Enrolment reads a clone's <c>.mcp.json</c> to suggest a
    /// name and owns line, so a link pointing out of the checkout would copy a line of somebody else's file
    /// into what the person reads. Internal rather than private because the readers are in
    /// <c>EnrollCommand</c>, and a second implementation is how two rules come to differ.
    /// </para>
    /// <para>
    /// <b>A link whose target cannot be read is still a link.</b> Its own permissions can hide the target, and then reading
    /// it gives nothing rather than failing; taking that as "no link" let a write go through it (review, lens 2 run 72).
    /// So a reparse point is a link whatever its target reads as, and so is a path whose attributes cannot be read.
    /// </para>
    /// <para>
    /// <b>Asked by opening, never by a lookup and then another.</b> A path's attributes and then its target, each by
    /// path, is a gap an agent flipping its own folder to a link to a share won within seconds (review, lens 2 round 13).
    /// <see cref="LocalOpen"/> opens each part as itself, so the answer is the file's and nothing is followed.
    /// </para>
    /// </remarks>
    internal static string? Linked(string path) =>
        LocalOpen.Itself(path) switch
        {
            LocalOpenStatus.Changed or LocalOpenStatus.Unreadable => UnreadableTarget,
            LocalOpenStatus.OffThisMachine => "another machine",
            _ => null,
        };

    private const string UnreadableTarget = "something Parley does not follow";

    /// <summary>How many times, fifty milliseconds apart, <see cref="LockAsync"/> asks for the lock before refusing.</summary>
    private const int LockAttempts = 200;

    /// <summary>Takes this machine's registry for writing, by its lock file, for a whole read-modify-publish.</summary>
    /// <param name="registry">The Agents registry.</param>
    /// <param name="cancellationToken">Stops the waiting.</param>
    /// <returns>The lock, which the caller disposes when its last write is published.</returns>
    /// <exception cref="IOException">Another run held it throughout, or the lock file is a link or not a file.</exception>
    /// <remarks>
    /// <para>
    /// <b>A lock file beside the registry, never renamed and never deleted</b>, so the lock is always on the same file. A
    /// writer publishes the registry by renaming a new file onto its name (<see cref="LocalOpen.Publish"/>), and a lock taken
    /// on the registry itself was on a file the next publish replaced: a writer that opened it just before took the lock once
    /// the publisher let go, read the old contents and published them over the new (review, round 17, PR #122). Deleting the
    /// lock file on release would let a second run make a new one under the same name while the first still held the old.
    /// </para>
    /// <para>
    /// <b>It also covers what a writer writes into a repository while it holds it.</b> Every writer of a launch
    /// configuration, an instructions file or a client's approvals takes this first (an enrolment, the move for its whole
    /// run), so a lock file of its own in a checkout, which would show in somebody's working tree, is not needed. Readers
    /// take nothing: each publish is a rename, so a reader sees the old file or the new one, whole.
    /// </para>
    /// <para>
    /// Opened through <see cref="LocalOpen"/>, so a link planted at its name is refused, never followed. It waits up to ten
    /// seconds, long enough for a queue of writers on a loaded machine to pass (two seconds refused one under a full test
    /// run, review round 18), and then throws, because a wait with no end is a tool that hangs, and this one is often run
    /// from a script.
    /// </para>
    /// </remarks>
    internal static async Task<IDisposable> LockAsync(string registry, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(registry);

        var lockPath = registry + ".lock";
        var folder = Path.GetDirectoryName(Path.GetFullPath(lockPath))!;

        // The folder is looked at as LocalOpen looks, before anything is made in it: one that leads off this machine, or is
        // a link swapped in, is refused, never created through (review, round 18, PR #122).
        switch (LocalOpen.Folder(folder))
        {
            case LocalOpenStatus.Opened:
                break;
            case LocalOpenStatus.Missing:
                _ = Directory.CreateDirectory(folder);
                break;
            case LocalOpenStatus.OffThisMachine:
                throw new IOException($"{folder} leads to another machine, and Parley does not look up a path there.");
            default:
                throw new IOException($"{folder} is not a folder Parley can open for this machine's registry.");
        }

        for (var attempt = 0; ; attempt++)
        {
            var (status, held) = LocalOpen.File(lockPath, FileAccess.ReadWrite, FileShare.None);

            switch (status)
            {
                case LocalOpenStatus.Opened:
                    return held!;
                case LocalOpenStatus.Missing:
                    try
                    {
                        // Empty is what a lock file holds, so one left empty by a create that lost its lock is still one.
                        return LocalOpen.Create(lockPath);
                    }
                    catch (IOException) when (attempt < LockAttempts)
                    {
                        // Made by another run between the look and the create: look again.
                        break;
                    }

                case LocalOpenStatus.Changed or LocalOpenStatus.OffThisMachine:
                    throw new IOException($"{lockPath} is a link, and Parley does not hold a lock through one.");
                case LocalOpenStatus.NotAFile:
                    throw new IOException(LocalOpen.NotAFileProblem(lockPath));
                default:
                    if (attempt >= LockAttempts)
                    {
                        throw new IOException($"{lockPath} is held by another run changing this machine's registry.");
                    }

                    break;
            }

            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Opens a file a writer is about to read and publish, under the registry's lock.</summary>
    /// <param name="path">The file: the registry, a launch configuration or an instructions file.</param>
    /// <param name="cancellationToken">Stops the waiting.</param>
    /// <returns>The open file, or null when there is no file yet.</returns>
    /// <exception cref="IOException">Another program held it throughout, or it is not a file.</exception>
    /// <remarks>
    /// <para>
    /// <b>Not a lock: the caller holds the registry's (<see cref="LockAsync"/>)</b>, which every writer takes first, so this
    /// only opens the file, sharing it, for the read and for the publish that replaces it (<see cref="LocalOpen.Publish"/>
    /// needs the replaced file shared for delete on Windows, and keeps its mode from this handle).
    /// </para>
    /// <para>
    /// <b>It waits rather than failing at once</b> on a file another program holds unshared, a bounded time, and then throws.
    /// </para>
    /// <para>
    /// <b>Null when the file does not exist, and it is not created here.</b> Opening
    /// <c>OpenOrCreate</c> would leave an empty <c>.mcp.json</c> in a repository the run then
    /// decided to change nothing in — a file written into somebody's checkout by a command that
    /// reported writing nothing.
    /// </para>
    /// </remarks>
    internal static async Task<FileStream?> HoldAsync(string path, CancellationToken cancellationToken)
    {
        // **A launch configuration that is a link is refused, and this is the one place it can be.**
        // `.mcp.json` is a tracked file, so a repository can ship one as a symlink — and this tooling
        // is pointed at directories of clones somebody else wrote (`parley enroll scan /src`) and then
        // writes into each. Following the link makes a hostile checkout into a write-anywhere-the-user
        // -can primitive: a link to a shell profile, and the next enrolment overwrites it with JSON.
        //
        // Refused rather than replaced. Replacing it would silently destroy a link somebody may have
        // meant, and this cannot tell the two apart; the person can.
        //
        // Opened as itself, part by part (LocalOpen), never checked and then opened by path: an agent flipping its folder
        // or this file to a link to a share won that gap within seconds, and Windows offered the person's sign-in to the
        // host (review, lens 2 round 13).
        for (var attempt = 0; ; attempt++)
        {
            var (status, stream) = LocalOpen.File(path, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            switch (status)
            {
                case LocalOpenStatus.Opened:
                    return stream;
                case LocalOpenStatus.Missing:
                    return null;
                case LocalOpenStatus.Changed:
                    throw new InvalidDataException(LinkRefusal(path, UnreadableTarget));
                case LocalOpenStatus.OffThisMachine:
                    throw new InvalidDataException($"{path} leads to another machine, and Parley does not look up a path there");
                case LocalOpenStatus.NotAFile:
                    throw new IOException(LocalOpen.NotAFileProblem(path));
                case LocalOpenStatus.Busy when attempt < 40:
                    await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                    break;
                default:
                    throw new IOException($"{path} is held by another program, or could not be opened.");
            }
        }
    }

    /// <summary>Reads a held JSON file from the start; <see cref="ReadHeldProseAsync"/> reads an instructions file.</summary>
    /// <param name="stream">The handle.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>Its text.</returns>
    /// <exception cref="InvalidDataException">The file is larger than <see cref="StrictJson.MostBytes"/>.</exception>
    /// <remarks>
    /// Bounded for the reason <see cref="StrictJson.MostBytes"/> gives, and refused as everything else here this cannot
    /// act on is. The broker reads a repository's launch configuration this way when an ownership line is accepted.
    /// </remarks>
    internal static async Task<string> ReadHeldAsync(FileStream stream, CancellationToken cancellationToken)
    {
        stream.Position = 0;

        return await Bounded(StrictJson.ReadAsync(stream, cancellationToken), stream.Name).ConfigureAwait(false);
    }

    /// <summary>Reads the standing instructions for the plan, whether they are held, declined or absent.</summary>
    /// <param name="held">The handle, or null when the file is absent or was declined.</param>
    /// <param name="declined">Why it was declined, or null.</param>
    /// <param name="path">Where they live.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>Their text, or null when there are none; and why they are left alone, or null when they may be written.</returns>
    private static async Task<(string? Text, string? Declined)> ReadInstructionsAsync(
        FileStream? held, string? declined, string path, CancellationToken cancellationToken)
    {
        if (held is null)
        {
            return (await DeclinedTextAsync(declined, path, cancellationToken).ConfigureAwait(false), declined);
        }

        return await ReadHeldProseAsync(held, path, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>What an enrolment that writes nothing would find in the standing instructions, as the write finds it.</summary>
    /// <param name="path">Where they live.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>As the write reads them: their text, and why they would be left alone.</returns>
    /// <exception cref="IOException">Something is there and could not be read.</exception>
    internal static async Task<(string? Text, string? Declined)> PlannedInstructionsAsync(string path, CancellationToken cancellationToken)
    {
        if (InstructionsDeclined(path) is { } declined)
        {
            return (await DeclinedTextAsync(declined, path, cancellationToken).ConfigureAwait(false), declined);
        }

        return LocalOpen.ReadBytes(path).Bytes is { } bytes ? Prose(bytes, path) : (null, null);
    }

    /// <summary>Reads a held instructions file from the start, whole.</summary>
    /// <param name="stream">The handle.</param>
    /// <param name="path">Where it lives, for the note.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>Its text, and why it may not be written back, or null when it may.</returns>
    /// <remarks>
    /// Not bounded as <see cref="ReadHeldAsync"/> is. The bound is for JSON files nobody writes long, and an
    /// instructions file is somebody's prose, of any length: bounded, a long one stopped the enrolment it is merely
    /// appended to (lens 3 run 147).
    /// </remarks>
    private static async Task<(string Text, string? Declined)> ReadHeldProseAsync(
        FileStream stream, string path, CancellationToken cancellationToken)
    {
        stream.Position = 0;

        using var whole = new MemoryStream();

        await stream.CopyToAsync(whole, cancellationToken).ConfigureAwait(false);

        return Prose(whole.ToArray(), path);
    }

    /// <summary>Reads prose, and says whether writing it back as UTF-8 would keep what is there.</summary>
    /// <param name="bytes">The whole file.</param>
    /// <param name="path">Where it lives, for the note.</param>
    /// <returns>Its text, and why it may not be written back, or null when it may.</returns>
    /// <remarks>
    /// <b>The pointer is appended by writing the whole file again</b>, so a file in another encoding would come back with
    /// every accented letter turned into a replacement character, which no later run can undo. It is left alone, as a link
    /// is, and its text is still read, so a pointer it already holds is seen. A NUL is taken for another encoding too:
    /// UTF-16 with no byte-order mark is otherwise valid UTF-8.
    /// </remarks>
    private static (string Text, string? Declined) Prose(byte[] bytes, string path)
    {
        using var reader = new StreamReader(new MemoryStream(bytes));

        return (
            reader.ReadToEnd(),
            System.Text.Unicode.Utf8.IsValid(bytes) && !bytes.AsSpan().Contains((byte)0)
                ? null
                : Declining(
                    path,
                    "it is not valid UTF-8, so adding a line would damage what it holds. Save it as UTF-8, then enrol again"));
    }

    // A file refused for its size, as the InvalidDataException every caller here already reports.
    private static async Task<string> Bounded(Task<string> read, string path)
    {
        try
        {
            return await read.ConfigureAwait(false);
        }
        catch (System.Text.Json.JsonException tooLarge)
        {
            throw new InvalidDataException($"{path} cannot be read: {tooLarge.Message}", tooLarge);
        }
    }

    /// <summary>Takes the standing instructions for the length of a read-modify-write.</summary>
    /// <param name="path">Where they live.</param>
    /// <param name="cancellationToken">Stops the waiting.</param>
    /// <returns>The handle — null when the file is absent or declined — and why it was declined.</returns>
    /// <remarks>
    /// <para>
    /// <b>The third file, held the way the other two are.</b> The launch configuration's acquisition
    /// retries for two seconds, and somebody saving in an editor during that window would otherwise be
    /// overwritten by the copy read before they typed; with no file the plan is <i>create</i>, so a file
    /// that appeared meanwhile would be replaced wholesale by the frame.
    /// </para>
    /// <para>
    /// <b>A link is declined rather than thrown, and that is why this exists as a helper.</b>
    /// <c>HoldAsync</c> refuses one with an exception, which is right for the launch configuration —
    /// a repository that cannot be merged into stops the run. The frame is the least of the three
    /// writes and this tooling has always said it does not own this file, so here the same refusal
    /// becomes a sentence and the enrolment carries on. One helper because both writers need both
    /// halves, and the last time only one of them got them the other was still following links.
    /// </para>
    /// </remarks>
    private static async Task<(FileStream? Held, string? Declined)> HoldInstructionsAsync(
        string path,
        CancellationToken cancellationToken)
    {
        try
        {
            return (await HoldAsync(path, cancellationToken).ConfigureAwait(false), null);
        }
        catch (InvalidDataException linked)
        {
            return (null, Declining(path, linked.Message));
        }
    }

    /// <summary>Why the standing instructions would be left alone, said without holding them.</summary>
    /// <param name="path">Where they live.</param>
    /// <returns>The note a write gives for them, or null when a write would hold them and write them.</returns>
    /// <remarks>
    /// For the plan, which holds nothing and must say what the write would do: it refused the whole plan for an
    /// instructions file the write leaves alone and carries on past. The same test as
    /// <see cref="HoldAsync"/>'s and the same words as <see cref="HoldInstructionsAsync"/>'s, so the two cannot differ.
    /// </remarks>
    internal static string? InstructionsDeclined(string path) =>
        Linked(path) is { } target ? Declining(path, LinkRefusal(path, target)) : null;

    private static string LinkRefusal(string path, string target) =>
        $"{path} is a link to {Quoting.Flat(target)}, so writing it would write somewhere "
        + "outside this repository. Replace the link with a file, or remove it";

    private static string Declining(string path, string why) => $"{path}: left alone, {why}";

    /// <summary>Whether a held file starts with a byte-order mark.</summary>
    /// <param name="stream">The handle.</param>
    /// <returns>Whether the first three bytes are one.</returns>
    /// <remarks>
    /// Asked of the handle rather than of the path, so the answer is about the file that was read and will be replaced,
    /// whatever another program does at the path meanwhile. A silent false here rewrites every byte of a file that had
    /// one, which is the whole-file diff keeping the mark exists to avoid.
    /// </remarks>
    internal static bool HeldHasByteOrderMark(FileStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        stream.Position = 0;

        Span<byte> first = stackalloc byte[3];

        return stream.ReadAtLeast(first, 3, throwOnEndOfStream: false) == 3
            && first[0] == 0xEF
            && first[1] == 0xBB
            && first[2] == 0xBF;
    }

    /// <summary>Writes this machine's Agents registry back in the shape it was read in.</summary>
    /// <param name="held">The registry's hold, or null when there was no file.</param>
    /// <param name="path">The registry.</param>
    /// <param name="root">What it holds from now on.</param>
    /// <param name="original">The text it was read from, or null when there was no file.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <remarks>
    /// Its byte-order mark and its line endings are kept, so an edit is a diff of what changed and not of every line
    /// (CLAUDE.md, project files). One writer for each registry edit that reads the file whole and writes it back
    /// (review, lens 1, PR #122: <c>--leave</c>, <c>--rename</c> and <c>--forget</c> dropped both).
    /// </remarks>
    /// <exception cref="RegistryTooLargeException">The result would be larger than Parley reads from one file; nothing is written.</exception>
    internal static Task OverwriteRegistryAsync(
        FileStream? held, string path, JsonObject root, string? original, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(root);

        var mark = held is not null && HeldHasByteOrderMark(held);
        var text = RegistryText(root, original);

        RefuseTooLarge(path, text, mark);

        return OverwriteHeldAsync(held, path, text, cancellationToken, mark ? Utf8WithMark : Utf8);
    }

    /// <summary>Refuses a registry that every reader would refuse for its size, before anything is written.</summary>
    /// <param name="path">The registry.</param>
    /// <param name="text">What it would hold.</param>
    /// <param name="mark">Whether it would start with a byte-order mark.</param>
    /// <exception cref="RegistryTooLargeException">It would be larger than <see cref="StrictJson.MostBytes"/>.</exception>
    /// <remarks>
    /// <b>Every reader refuses a file over <see cref="StrictJson.MostBytes"/>, so a writer must never make one</b> (review,
    /// lens 2, round 3, PR #122). An ownership line has no length limit, and one long answer accepted automatically made
    /// <c>node.json</c> too large to read: every adapter on the machine then started with no name, and no writer could put
    /// it right, because each refuses the file too. Both of the registry's writers ask this, this class's and the move's
    /// (round 4), before they write anything.
    /// </remarks>
    internal static void RefuseTooLarge(string path, string text, bool mark)
    {
        var size = Utf8.GetByteCount(text) + (mark ? 3 : 0);

        if (size > StrictJson.MostBytes)
        {
            throw new RegistryTooLargeException(string.Create(
                CultureInfo.InvariantCulture,
                $"{path} would hold {size} bytes after this change, more than the {StrictJson.MostBytes} Parley reads from one file, so every reader would refuse it. Nothing was written."));
        }
    }

    /// <summary>Refuses a registry that every reader would refuse for its size, as it would be written from this.</summary>
    /// <param name="path">The registry.</param>
    /// <param name="root">What it would hold.</param>
    /// <param name="original">The text it was read from, or null.</param>
    /// <param name="held">Its hold, whose byte-order mark is kept, or null.</param>
    /// <exception cref="RegistryTooLargeException">It would be larger than <see cref="StrictJson.MostBytes"/>.</exception>
    internal static void RefuseTooLarge(string path, JsonObject root, string? original, FileStream? held)
    {
        ArgumentNullException.ThrowIfNull(root);

        RefuseTooLarge(path, RegistryText(root, original), held is not null && HeldHasByteOrderMark(held));
    }

    /// <summary>A registry's text, in the line endings the text it was read from had.</summary>
    /// <param name="root">What it holds.</param>
    /// <param name="original">The text it was read from, or null when there was none.</param>
    /// <returns>The text, ending in a line break.</returns>
    private static string RegistryText(JsonObject root, string? original)
    {
        var text = root.ToJsonString(SerialisationOptions.Indented).ReplaceLineEndings("\n") + "\n";

        return original is not null && original.Contains("\r\n", StringComparison.Ordinal)
            ? text.ReplaceLineEndings("\r\n")
            : text;
    }

    /// <summary>Replaces what a held file holds, or writes one that was not there.</summary>
    /// <param name="stream">The handle, or null when the file did not exist.</param>
    /// <param name="path">Where it goes when it did not exist.</param>
    /// <param name="text">What it should hold.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <param name="encoding">How to encode it, or null for UTF-8 with no mark.</param>
    /// <remarks>
    /// <para>
    /// <b>The create arm refuses a file already there, and has to.</b> Two runs both finding no file and both
    /// creating one is the same lost update at a different moment; publishing without replacing means the second
    /// is refused rather than silently overwriting the first — and refused loudly, since a caller
    /// that meant to add a second entry has just been told the file appeared underneath it.
    /// </para>
    /// <para>
    /// <b>Either way the file is there whole or as it was</b> (<see cref="LocalOpen.Publish"/>). A create made the file
    /// visible empty, and off Windows another opener's lock in that moment left it empty for good, which every reader and
    /// writer then refused; a rewrite in place left it empty or partial when the process was killed between the truncate
    /// and the write (review, round 17, PR #122). The held handle is replaced, so this is the last write under its hold.
    /// </para>
    /// </remarks>
    internal static Task OverwriteHeldAsync(
        FileStream? stream,
        string path,
        string text,
        CancellationToken cancellationToken,
        Encoding? encoding = null)
    {
        // **Cancellation is honoured before the write and never during it.** Passing the token into
        // the write left a cancelled run holding an empty `.mcp.json` -- created, truncated, and
        // then abandoned -- which every reader afterwards reports as "not readable JSON". A few
        // kilobytes is not worth being able to interrupt half way, and the file being destroyed by
        // a Ctrl+C is a worse outcome than the write finishing.
        cancellationToken.ThrowIfCancellationRequested();

        // **The preamble is written here rather than left to the encoding.** `Encoding.GetBytes`
        // never emits one — only the `File.WriteAllText` family does — so an encoding chosen to keep
        // a byte-order mark would have quietly dropped it on the way through this.
        var chosen = encoding ?? Utf8;
        var body = chosen.GetBytes(text);
        var preamble = chosen.GetPreamble();
        var bytes = preamble.Length == 0 ? body : [.. preamble, .. body];

        // A new file is put only where nothing is, so a link cannot be followed here: a link is itself a directory entry the
        // publish refuses to write over. Its contents are written beside it first, created relative to the folder opened part
        // by part (LocalOpen.Create), so a folder swapped for a link to a share since the hold found no file is not followed
        // either (lens 3 round 13).
        LocalOpen.Publish(path, bytes, stream);

        return Task.CompletedTask;
    }

    /// <summary>Refuses an enrolment of a second checkout of a repository this machine already starts.</summary>
    /// <param name="catalogued">Where the catalogue says that identity lives, or null when it says nothing.</param>
    /// <param name="offered">Where this enrolment says it lives.</param>
    /// <exception cref="InvalidDataException">Both are there, so they are two checkouts of one agent.</exception>
    /// <remarks>
    /// <para>
    /// <b>A move and a copy are the same two facts from the files, and the filesystem is what tells them
    /// apart.</b> An identity catalogued at one path and offered at another is either a checkout that moved
    /// or a checkout that was copied — and they want opposite repairs. What distinguishes them is whether
    /// anything is still at the old path: if there is not, it moved, and the entry is repointed with a note.
    /// If there is, both exist, and cataloguing the second would point one identity at two working
    /// directories.
    /// </para>
    /// <para>
    /// <b>Asked here rather than in <see cref="EnrollmentPlan"/>, which decides everything else about an
    /// enrolment.</b> That type takes file contents as strings and returns file contents as strings, and
    /// reaching a filesystem from inside it would hand every one of its tests one.
    /// </para>
    /// </remarks>
    private static void RefuseACopy(string? catalogued, string offered)
    {
        if (Refused(catalogued, offered) is { } refusal)
        {
            throw new InvalidDataException(refusal);
        }
    }

    /// <summary>Why a repository cannot be enrolled against this catalogue, if it cannot.</summary>
    /// <param name="agents">The catalogue's <c>agents</c> object.</param>
    /// <param name="workspace">The repository being enrolled.</param>
    /// <returns>The refusal, or <see langword="null"/> when there is none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="agents"/> is null.</exception>
    /// <remarks>
    /// <b>The bulk command asks this and <see cref="AddAsync"/> applies it, which is one rule and two
    /// callers rather than two rules.</b> They differ only in when: a bulk run refuses the whole manifest
    /// before writing any of it, because a half-enrolled set is worse than none, and the single-repository
    /// path has nothing to be half of. The answer is the same either way, and a rule enforced on
    /// one writer and not the other is the mistake this guards against.
    /// </remarks>
    public static string? CopyRefusal(JsonObject agents, string workspace)
    {
        ArgumentNullException.ThrowIfNull(agents);

        var identity = EnrollmentPlan.IdentityIn(ReadLaunchText(workspace));

        if (!identity.Known)
        {
            // Nothing declared, so nothing is already catalogued under it: the enrolment is about to mint
            // one, and a minted identity is in no catalogue by construction.
            return null;
        }

        return Refused(WorkspaceOf(agents, identity), workspace);
    }

    /// <summary>The folder this registry lists an agent at, or null when its entry is missing, not an object, or names none.</summary>
    /// <param name="agents">The registry's <c>agents</c> object.</param>
    /// <param name="identity">Which agent.</param>
    /// <returns>The folder, or null.</returns>
    /// <remarks>
    /// Read without trusting the shape: an entry somebody edited into a number or a string, or a <c>workspace</c> that is not
    /// text, threw from the indexer or from <c>GetValue</c> and crashed the enrolment (review, round 9, PR #122). Such an
    /// entry is then refused in words by <see cref="AgentsRegistry.EnrolRefusal"/>.
    /// </remarks>
    internal static string? WorkspaceOf(JsonObject agents, AgentIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(agents);

        return AgentsRegistry.EntryOf(agents, identity) is { } entry
            && entry["workspace"] is JsonValue where
            && where.TryGetValue<string>(out var path)
                ? path
                : null;
    }

    /// <summary>Reads a repository's launch configuration, or null when there is none to read.</summary>
    /// <param name="workspace">The repository.</param>
    /// <returns>The file's contents, or null.</returns>
    internal static string? ReadLaunchText(string workspace)
    {
        var path = LaunchPath(workspace);

        try
        {
            // Opened part by part before it is read, as every launch configuration is (lens 2 run 126, round 13).
            return LocalOpen.ReadText(path, json: true).Text;
        }
        catch (Exception failure)
            when (failure is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>The one comparison behind both callers.</summary>
    /// <param name="catalogued">Where the catalogue says that identity lives, or null.</param>
    /// <param name="offered">Where this enrolment says it lives.</param>
    /// <returns>The refusal, or null.</returns>
    private static string? Refused(string? catalogued, string offered) =>
        catalogued is { Length: > 0 }
        && !LocalFolder.Same(catalogued, offered)
        && LocalOpen.FolderThere(catalogued)
            ? Catalogues.Copied(catalogued, offered)
            : null;

    /// <summary>
    /// Makes one repository an agent of a project.
    /// </summary>
    /// <param name="entry">The repository, its role, and whether it may run unattended.</param>
    /// <param name="project">The project it becomes an agent of.</param>
    /// <param name="catalogueFile">The project's catalogue.</param>
    /// <param name="instructionsPath">Its standing instructions; the pointer to <c>.parley/peers.md</c> is appended when it has no Peers section.</param>
    /// <param name="cancellationToken">Stops the reads and writes.</param>
    /// <param name="manifestPath">
    /// The machine's root, whose lock is held for the length of the call so that deciding from the
    /// catalogue and writing to it are one act. Null where there is none.
    /// </param>
    /// <param name="instructionsFor">
    /// Picks the instructions file from the agent's launch command (the one enrolled with, else the one the registry
    /// holds), under the holds this takes, in place of <paramref name="instructionsPath"/>; null to use that path.
    /// </param>
    /// <returns>What was decided and what was written.</returns>
    /// <exception cref="InvalidDataException">
    /// A file is in a shape this cannot merge into, or the repository already belongs somewhere.
    /// </exception>
    /// <remarks>
    /// The catalogue is read again here rather than taken from the caller, because the surface
    /// draws from it continuously and somebody may have edited it by hand between the draw and
    /// the confirmation. Reading it at the moment of writing is what makes the write true.
    /// </remarks>
    public static async Task<Outcome> AddAsync(
        EnrollmentEntry entry,
        string project,
        string catalogueFile,
        string instructionsPath,
        CancellationToken cancellationToken,
        string? manifestPath = null,
        Func<string?, string>? instructionsFor = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrWhiteSpace(project);
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogueFile);

        // `EnrollmentPlan.Validate` holds every rule: a name an `AgentName` can parse, and an owns line
        // inside the cap the broker's schema enforces and free of anything that could break its own
        // roster row. Both ways in apply it, because neither failure is visible where it is caused: a
        // bad name announces a repository that appears on no roster, and an over-long owns line is
        // refused by a CHECK constraint at registration, far from the person who typed it.
        if (EnrollmentPlan.Validate([entry], LocalOpen.FolderThere, _ => "enrolment") is { Count: > 0 } wrong)
        {
            throw new InvalidDataException(string.Join("; ", wrong));
        }

        // The machine-wide gate first, then this project's catalogue, then the repository's launch
        // configuration. Three files, one order, everywhere -- the gate is the only thing that can
        // make "nobody else starts this workspace" and "now I do" one act, because those touch
        // different files and no hold on either covers the other.
        using var gate = await Catalogues.GateAsync(manifestPath, cancellationToken).ConfigureAwait(false);

        // The catalogue is held first, and every writer that holds both acquires in this order. It has the
        // same read-modify-write shape as the launch configuration and a commoner collision: six
        // repositories joining one project is what setting a deployment up looks like. Catalogue before
        // launch, so two runs cannot each hold the half the other is waiting for.
        using var registryLock = await LockAsync(catalogueFile, cancellationToken).ConfigureAwait(false);
        using var catalogueHeld = await HoldAsync(catalogueFile, cancellationToken).ConfigureAwait(false);

        var catalogueText = catalogueHeld is null
            ? null
            : await ReadHeldAsync(catalogueHeld, cancellationToken).ConfigureAwait(false);

        var catalogue = catalogueText is null
            ? await ReadCatalogueAsync(catalogueFile, cancellationToken).ConfigureAwait(false)
            : ParseCatalogue(catalogueText, catalogueFile);

        var agents = AgentsOf(catalogue, catalogueFile);
        var launchPath = LaunchPath(entry.Workspace);

        var written = new List<string>();
        var said = new List<string>();

        // The catalogue is one file keyed by the agent's identity, so one checkout has one entry whatever
        // it is called in however many projects; enrolling into a further project adds a name and
        // touches nothing else.

        // Read and written under the registry's lock, taken above, because a repository may have several writers
        // (one per project it joins). Read-modify-write without exclusion loses the earlier writer's
        // entry and reports success; the damage is not the failure, it is the report.
        RepositoryPlan plan = null!;

        try
        {
            using (var launch = await HoldAsync(launchPath, cancellationToken).ConfigureAwait(false))
            {
                var declared = launch is null
                    ? null
                    : await ReadHeldAsync(launch, cancellationToken).ConfigureAwait(false);

                // **The identity is read before the catalogue is asked anything, because it is the
                // key.** Whether this machine already starts this checkout is not a question about a
                // name — a name is what one project calls it — so it cannot be asked until the
                // repository has said which agent it is.
                var identity = EnrollmentPlan.IdentityIn(declared);

                if (!identity.Known)
                {
                    identity = AgentIdentity.Mint();
                }

                var key = identity.ToString();

                // **The runner decides which instructions file is the agent's (docs/runners.md), so it is known before
                // that file is held.** Both halves are already held: the registry under its lock above, and the
                // launch configuration that says which entry is this agent's. Holding the instructions only after
                // them keeps the order every writer takes (registry, launch, instructions), and picking here, under
                // the same holds, means the file held is the one written.
                var existingCommand = agents[key] is JsonObject existingEntry
                    && existingEntry["command"] is System.Text.Json.Nodes.JsonValue cmdValue
                    && cmdValue.TryGetValue<string>(out var cmdText)
                        ? cmdText
                        : null;
                var instructions = instructionsFor?.Invoke(entry.Command ?? existingCommand) ?? instructionsPath;

                // The third file, held from here. The frame replaces this file with its own contents plus
                // the frame, so the read and the write have to be one act as the other two are.
                var (notes, declined) = await HoldInstructionsAsync(instructions, cancellationToken)
                    .ConfigureAwait(false);

                using (notes)
                {
                    var mark = notes is not null && HeldHasByteOrderMark(notes);

                    var listed = WorkspaceOf(agents, identity);

                    RefuseACopy(listed, entry.Workspace);

                    // Before any file is written, so a refused name leaves the repository as it was.
                    if ((AgentsRegistry.EnrolRefusal(
                                agents, identity, entry.Agent, LaunchConfiguration.NamesProjects(declared), entry.Command)
                            ?? AgentsRegistry.IncludeRefusal(agents, identity, ProjectName.Create(project))) is { } refused)
                    {
                        throw new InvalidDataException($"{entry.Workspace}: {refused}");
                    }

                    // **The registry's change is tried on a copy before any file is written** (SPEC.md §4.1.2; review,
                    // round 5, PR #122). The registry is written last, so a size refusal found only then left .mcp.json and
                    // the instructions written for an agent the registry does not hold, and said both "nothing was written"
                    // and "had already changed". Refused here, nothing has been written and the refusal says so alone.
                    var trial = (JsonObject)catalogue.DeepClone();
                    var trialAgents = AgentsOf(trial, catalogueFile);

                    _ = AgentsRegistry.Enrol(trialAgents, identity, entry.Agent, entry.Workspace, launchNamesProjects: false, entry.Command);

                    if (AgentsRegistry.Include(trialAgents, identity, ProjectName.Create(project)) && entry.Owns is { Length: > 0 } line)
                    {
                        _ = AgentsRegistry.SetOwns(trialAgents, identity, ProjectName.Create(project), line.Trim());
                    }

                    RefuseTooLarge(catalogueFile, trial, catalogueText, catalogueHeld);

                    // **An attended enrolment beside a catalogued checkout still widens what a start
                    // starts, and this is the only moment anybody could be told.** The entry about to be
                    // written here is loaded by the client the node launches — one working directory has
                    // one launch configuration and a client brings up every server in it — so this
                    // project gets an agent that answers unattended without having asked for one. Consent
                    // is the machine's, because there is one catalogue.
                    if (!entry.Unattended && agents.ContainsKey(key))
                    {
                        said.Add(
                            $"this machine already starts {Quoting.Flat(entry.Workspace)}, so its node "
                            + $"will bring this entry up as well and {Quoting.Quoted(project)} will have "
                            + "an agent here with nobody watching");
                    }

                    var includeClientMcp = AgentRunner.IsAntigravityCommand(entry.Command ?? existingCommand);
                    var clientMcpPath = ClientMcpPath(entry.Workspace);

                    using var clientHeld = includeClientMcp
                        ? await HoldInCheckedFolderAsync(clientMcpPath, cancellationToken).ConfigureAwait(false)
                        : null;
                    var (hasPeers, hasIgnore) = ParleyFilesThere(entry.Workspace);

                    (var instructionsText, declined) =
                        await ReadInstructionsAsync(notes, declined, instructions, cancellationToken).ConfigureAwait(false);

                    plan = EnrollmentPlan.Describe(
                        entry,
                        declared,
                        instructionsText,
                        agents.ContainsKey(key),
                        listed,
                        identity,
                        hasPeers,
                        hasIgnore,
                        await ReadRunnerFileAsync(clientHeld, cancellationToken).ConfigureAwait(false),
                        includeClientMcp,
                        existingCommand);

                    if (plan.LaunchConfiguration is { } text)
                    {
                        await OverwriteHeldAsync(launch, launchPath, text, cancellationToken).ConfigureAwait(false);
                        written.Add(launchPath);
                    }

                    if (plan.ClientMcpConfiguration is { } clientMcp)
                    {
                        EnsureCheckedFolder(Path.GetDirectoryName(clientMcpPath)!);
                        await OverwriteHeldAsync(clientHeld, clientMcpPath, clientMcp, cancellationToken).ConfigureAwait(false);
                        written.Add(clientMcpPath);
                    }

                    if (plan.Instructions is { } appended)
                    {
                        // Skipped with a note rather than refusing the enrolment. The frame is the least
                        // of the three writes: a repository is an agent without it, and it is the one
                        // file here this tooling has always said it does not own.
                        if (declined is not null)
                        {
                            said.Add(declined);
                        }
                        else
                        {
                            await OverwriteHeldAsync(
                                notes,
                                instructions,
                                appended,
                                cancellationToken,
                                mark ? Utf8WithMark : Utf8).ConfigureAwait(false);

                            written.Add(instructions);
                        }
                    }

                    WriteParleyFolder(entry.Workspace, plan, written, said);
                }
            }

            var before = agents.ToJsonString();

            // Asked before the files were written, under the same hold, so this refuses only if that check and this one
            // came to disagree. The plan refused a file that names projects, so the one written names none.
            if (AgentsRegistry.Enrol(agents, plan.Identity, entry.Agent, entry.Workspace, launchNamesProjects: false, entry.Command)
                is { } late)
            {
                throw new InvalidDataException($"{entry.Workspace}: {late}");
            }

            if (EnrollCommand.MovesHere(agents, plan.Identity, ProjectName.Create(project), own: null, done: true) is { } moves)
            {
                said.Add(moves);
            }

            // Enrol has just written the entry, so this cannot find it missing unless the two disagree.
            if (!AgentsRegistry.IncludeHere(agents, plan.Identity, ProjectName.Create(project)))
            {
                throw new InvalidOperationException($"{entry.Workspace}: enrolled but not included in {project}");
            }

            // A line the person typed while adding it is theirs to give, and it is this project's alone.
            if (entry.Owns is { Length: > 0 } owns
                && !AgentsRegistry.SetOwns(agents, plan.Identity, ProjectName.Create(project), owns.Trim()))
            {
                throw new InvalidOperationException($"{entry.Workspace}: included but its line was not recorded");
            }

            if (!string.Equals(before, agents.ToJsonString(), StringComparison.Ordinal))
            {
                await SaveHeldCatalogueAsync(catalogueHeld, catalogueFile, catalogue, catalogueText, cancellationToken)
                    .ConfigureAwait(false);

                written.Add(catalogueFile);
            }
        }
        catch (Exception ex) when (written.Count > 0 && ex is not OperationCanceledException)
        {
            throw Interrupted(ex, written);
        }

        return new Outcome([.. plan.Notes, .. said], written);
    }

    /// <summary>Takes one agent out of one project on this machine, and changes nothing else.</summary>
    /// <param name="registry">This machine's Agents registry, or null when it could not be found.</param>
    /// <param name="project">The project it leaves, by its own name, never a window's.</param>
    /// <param name="agent">The agent, as the project's broker names it.</param>
    /// <param name="cancellationToken">Stops the read and the write.</param>
    /// <returns>What was done, and the registry when it was written.</returns>
    /// <remarks>
    /// <para>
    /// <b>One inclusion, and only in this machine's registry</b> (SPEC.md §4.1.2, FR-017). The agent's other projects, its
    /// name, other machines and every file in its repository are left as they were. Nothing here reads a repository, so
    /// nothing in one can make a withdrawal keep or take anything: a withdrawal made by editing shared files was undone by
    /// the next enrolment, move or pull (#103, review round 5).
    /// </para>
    /// <para>
    /// <b>Held until a person adds it again.</b> Enrolling into another project, moving the checkout and enrolling it from
    /// the new folder, accepting a line and starting a session each write or read other inclusions and never make this
    /// one, so nothing but adding it to this project brings it back.
    /// </para>
    /// <para>
    /// <b>Found by name unless a broker row's identity and folder agree with an entry.</b> See <see cref="WithdrawAsync(string?, string?, AgentName, AgentIdentity, string?, CancellationToken)"/>,
    /// which a surface acting on a broker's row calls with that row's identity and folder.
    /// </para>
    /// <para>
    /// Returns what happened rather than throwing for anything a person can read and act on: an agent of another machine,
    /// a registry that is missing or unreadable, an agent not in that project. The broker has already acted when a surface
    /// calls this, and a throw would read as though it had not.
    /// </para>
    /// </remarks>
    public static Task<Outcome> WithdrawAsync(
        string? registry,
        string? project,
        AgentName agent,
        CancellationToken cancellationToken) =>
        WithdrawAsync(registry, project, agent, default, null, MachineName.Current, cancellationToken);

    /// <summary>As <see cref="WithdrawAsync(string?, string?, AgentName, CancellationToken)"/>, with what the agent's broker row says of it.</summary>
    /// <param name="registry">This machine's Agents registry, or null when it could not be found.</param>
    /// <param name="project">The project it leaves, by its own name, never a window's.</param>
    /// <param name="agent">The agent, as the project's broker names it.</param>
    /// <param name="identity">The repository identifier the broker's row carries, or the default when it carries none.</param>
    /// <param name="workspace">The folder the broker's row carries, or null when it carries none.</param>
    /// <param name="cancellationToken">Stops the read and the write.</param>
    /// <returns>What was done, and the registry when it was written.</returns>
    /// <remarks>
    /// <para>
    /// <b>By identity when the row and this registry agree on the folder, because a name moves.</b> After a rename the
    /// broker's row keeps the old name while this machine's registry gives it, later, to another checkout; found by name,
    /// retiring or purging the old row took the other checkout out of the project, and a purged agent came back under its
    /// new name (review, pass 2 of round 13, PR #122).
    /// </para>
    /// <para>
    /// <b>Otherwise by name, as before.</b> What a row carries is what the attach reported, a label and never authority
    /// (SPEC.md §4.1.1): a row carrying another agent's identity must not take that agent out of a project. So the identity
    /// is followed only when the entry it names is at the folder the row reports, which a rename keeps and a row borrowing
    /// another's identity does not; a row with neither, an older adapter's, is found by name.
    /// </para>
    /// <para>
    /// <b>And never to another agent.</b> A row whose identity is known and is not the identity of the entry holding its name
    /// is for another agent, one forgotten here or repointed and renamed, or one borrowing an identity: nobody is taken out,
    /// and the person is told how to withdraw one by hand (review, round 15, PR #122). The broker's act still happened.
    /// </para>
    /// </remarks>
    public static Task<Outcome> WithdrawAsync(
        string? registry,
        string? project,
        AgentName agent,
        AgentIdentity identity,
        string? workspace,
        CancellationToken cancellationToken) =>
        WithdrawAsync(registry, project, agent, identity, workspace, MachineName.Current, cancellationToken);

    /// <summary>As <see cref="WithdrawAsync(string?, string?, AgentName, CancellationToken)"/>, as a named machine.</summary>
    /// <param name="registry">That machine's Agents registry, or null.</param>
    /// <param name="project">The project it leaves.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="identity">The identity its broker row carries, or the default.</param>
    /// <param name="workspace">The folder its broker row carries, or null.</param>
    /// <param name="here">The machine this is.</param>
    /// <param name="cancellationToken">Stops the read and the write.</param>
    /// <returns>What was done, and the registry when it was written.</returns>
    /// <remarks>
    /// A seam for tests of an agent on another machine, because <see cref="MachineName.Current"/> is fixed once per
    /// process.
    /// </remarks>
    internal static async Task<Outcome> WithdrawAsync(
        string? registry,
        string? project,
        AgentName agent,
        AgentIdentity identity,
        string? workspace,
        string here,
        CancellationToken cancellationToken)
    {
        // **Only this machine's agent.** Its inclusions are in the registry on the machine it runs on, and this machine's
        // registry may hold an agent of the same name, which is a different agent (CLAUDE.md: no surface writes for an agent
        // whose machine is not this one).
        if (string.IsNullOrEmpty(here))
        {
            return Said("This machine's name could not be read, so its Agents registry was left as it was.");
        }

        if (!string.Equals(agent.Machine, here, StringComparison.Ordinal))
        {
            return Said(
                $"'{agent.Value}' runs on {agent.Machine}, so which projects it is in is kept in that machine's Agents "
                + $"registry, and this machine's was left as it was. On {agent.Machine}, take it out of the project there.");
        }

        if (!ProjectName.TryCreate(project, out var leaving))
        {
            return Said("No project was named, so it was not taken out of one.");
        }

        if (string.IsNullOrWhiteSpace(registry))
        {
            return Said("This machine's Agents registry could not be found, so it was not taken out of the project here.");
        }

        FileStream? held;
        IDisposable registryLock;

        try
        {
            registryLock = await LockAsync(registry, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception busy) when (busy is IOException or UnauthorizedAccessException)
        {
            return Said($"{registry} could not be taken: {busy.Message} It was not taken out of the project here.");
        }

        using var locked = registryLock;

        try
        {
            held = await HoldAsync(registry, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception busy) when (busy is IOException or UnauthorizedAccessException)
        {
            return Said($"{registry} could not be taken: {busy.Message} It was not taken out of the project here.");
        }
        catch (InvalidDataException refused)
        {
            // A link, or a path off this machine, which HoldAsync will not write through.
            return Said($"{refused.Message}. It was not taken out of the project here.");
        }

        using (held)
        {
            if (held is null)
            {
                return Said(
                    $"This machine has no Agents registry at {registry}, so '{agent.Value}' is in no project here.");
            }

            JsonObject root;
            JsonObject agents;
            string text;

            try
            {
                text = await ReadHeldAsync(held, cancellationToken).ConfigureAwait(false);
                if (NodeCatalogue.Problem(registry, text) is { } shape)
                {
                    throw new InvalidDataException(shape);
                }

                root = StrictJson.Parse(text) as JsonObject
                       ?? throw new InvalidDataException("the file is not a JSON object.");
                agents = AgentsOf(root, registry);
            }
            catch (Exception unreadable) when (unreadable is System.Text.Json.JsonException or InvalidDataException)
            {
                return Said(
                    $"{registry} is not readable as this machine's Agents registry ({unreadable.Message}), so it was left "
                    + "as it was and the agent was not taken out of the project here.");
            }

            var entry = AgentsRegistry.ForRow(agents, agent.Role, identity, workspace);

            // **A row for another agent than the one this machine now calls that** takes nobody out (review, round 15,
            // PR #122): the agent the row was for was forgotten here, or repointed and renamed, and another checkout took
            // its name. Taking that one out was the wrong agent, recorded as the right one.
            if (entry.Another)
            {
                return Said(
                    $"'{agent.Value}' in this project is a different agent from the one this machine now calls "
                    + $"'{agent.Role}' (their repository identifiers differ), so this machine's Agents registry was left as "
                    + $"it was and that one stays in {Quoting.Quoted(leaving.Value)}. To take an agent out of it here by "
                    + $"hand, run 'parley enroll <its folder> --leave {leaving.Value}'.");
            }

            if (entry.Whose is not { } whose)
            {
                return Said(
                    $"'{agent.Role}' is not enrolled on this machine under that name, so this machine's Agents registry was "
                    + "left as it was.");
            }

            if (!AgentsRegistry.Exclude(agents, whose, leaving))
            {
                return Said($"'{agent.Value}' was not in {Quoting.Quoted(leaving.Value)} on this machine.");
            }

            await OverwriteRegistryAsync(held, registry, root, text, cancellationToken).ConfigureAwait(false);

            return new Outcome(
                [
                    $"Took '{agent.Value}' out of {Quoting.Quoted(leaving.Value)} on this machine. Its other projects, its "
                    + "name and its repository are as they were, and it stays out until a person adds it again."
                ],
                [registry]);
        }

        static Outcome Said(string note) => new([note], []);
    }

    /// <summary>Reads a catalogue, refusing shapes that writing over would destroy.</summary>
    /// <param name="path">The catalogue file.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>The catalogue, or an empty one when the file is not there.</returns>
    /// <exception cref="InvalidDataException">It exists and is not readable JSON.</exception>
    public static async Task<JsonObject> ReadCatalogueAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        return ParseCatalogue(
            await Bounded(StrictJson.ReadFileAsync(path, cancellationToken), path).ConfigureAwait(false), path);
    }

    /// <summary>Reads a catalogue's text, refusing shapes that writing over would destroy.</summary>
    /// <param name="text">What the file holds.</param>
    /// <param name="path">Its path, for the message.</param>
    /// <returns>The catalogue.</returns>
    /// <exception cref="InvalidDataException">It is not a readable JSON object.</exception>
    /// <remarks>
    /// Split out so that a read through a held handle refuses exactly what a read by path
    /// refuses. Two parsers would agree until one of them was edited.
    /// </remarks>
    private static JsonObject ParseCatalogue(string text, string path)
    {
        // The reader's rule (NodeCatalogue.Problem): a file that is there and empty, or any shape the reader refuses, is
        // refused here too, and never read as empty and written over (review, round 9, PR #122).
        if (NodeCatalogue.Problem(path, text) is { } problem)
        {
            throw new InvalidDataException(problem);
        }

        return StrictJson.Parse(text) as JsonObject ?? throw new InvalidDataException(NodeCatalogue.Problem(path, "null"));
    }

    /// <summary>The catalogue's agents, refusing a shape that writing over would destroy.</summary>
    /// <param name="catalogue">The catalogue.</param>
    /// <param name="path">Where it came from, for the refusal.</param>
    /// <returns>The agents object, created and attached when absent.</returns>
    /// <exception cref="InvalidDataException"><c>agents</c> is present and is not an object.</exception>
    /// <remarks>
    /// Absent is the only shape that means "empty". An <c>agents</c> that is an array or a string
    /// is somebody's file in a state this does not understand, and casting it away and writing an
    /// object over it loses what it held as completely as an unparseable file would. That exact
    /// bug was found three times in this feature's first form, which is why it is refused here
    /// rather than tidied up.
    /// </remarks>
    public static JsonObject AgentsOf(JsonObject catalogue, string path)
    {
        ArgumentNullException.ThrowIfNull(catalogue);

        // An `agents` spelled another way holds somebody's agents too: writing a fresh `agents` beside it would leave them
        // unread for good, so it is refused as the reader refuses it (review, round 8, PR #122).
        if (catalogue.Select(member => member.Key).FirstOrDefault(key =>
                !string.Equals(key, "agents", StringComparison.Ordinal)
                && string.Equals(key, "agents", StringComparison.OrdinalIgnoreCase)) is { } misspelled)
        {
            throw new InvalidDataException(NodeCatalogue.MisspelledAgents(path, misspelled));
        }

        // `"agents": null` included: the reader refuses it, so a writer must not read it as absent (review, round 9).
        if (catalogue.ContainsKey("agents") && catalogue["agents"] is not JsonObject)
        {
            throw new InvalidDataException(NodeCatalogue.AgentsNotAnObject(path));
        }

        if (catalogue["agents"] is not JsonObject agents)
        {
            agents = [];
            catalogue["agents"] = agents;
        }

        Canonicalise(agents, path);

        return agents;
    }

    /// <summary>Writes each agent's key in an identity's one spelling, where it is, so every writer finds it by that.</summary>
    /// <param name="agents">The registry's <c>agents</c> object, changed in place.</param>
    /// <param name="path">Where it came from, for the refusal.</param>
    /// <exception cref="InvalidDataException">Two keys are one identity.</exception>
    /// <remarks>
    /// <para>
    /// <b>The reader parses a key past case and spacing; every writer looks one up by <see cref="AgentIdentity.ToString"/>.</b>
    /// A hand-edited upper-case key was therefore never found by a writer, which added a second, lower-case entry beside it,
    /// and the reader then refused the whole registry as naming one agent twice (review, lens 1, PR #122). Rewriting the key
    /// here, before any writer looks, keeps the two in agreement, and what is written back is the one spelling.
    /// </para>
    /// <para>
    /// In place, so the file's order is kept. Two keys that are one identity are refused, as the reader refuses them:
    /// choosing one would be choosing which entry is that agent.
    /// </para>
    /// </remarks>
    internal static void Canonicalise(JsonObject agents, string path)
    {
        ArgumentNullException.ThrowIfNull(agents);

        // Every key is read before any is rewritten: renaming one onto a canonical key further down would collide with it
        // before the second was ever seen, and the collision was an unhandled exception rather than this refusal (review,
        // lens 1 and lens 2, round 3, PR #122). Both orders now get the same plain sentence.
        var seen = new HashSet<AgentIdentity>();

        foreach (var (key, _) in agents)
        {
            if (AgentIdentity.TryRead(key, out var each) && !seen.Add(each))
            {
                throw new InvalidDataException(
                    $"{path} lists the agent {each} more than once, under keys that differ only in case or spacing, "
                    + "so Parley cannot tell which entry is that agent's. Keep one and remove the other.");
            }
        }

        for (var at = 0; at < agents.Count; at++)
        {
            var key = agents.GetAt(at).Key;

            if (!AgentIdentity.TryRead(key, out var identity))
            {
                continue;
            }

            var canonical = identity.ToString();

            if (!string.Equals(key, canonical, StringComparison.Ordinal))
            {
                var value = agents.GetAt(at).Value;

                agents.RemoveAt(at);
                agents.Insert(at, canonical, value);
            }
        }
    }

    /// <summary>Creates this machine's registry, unless one is there, in which case nothing is written.</summary>
    /// <param name="path">Where it goes.</param>
    /// <param name="catalogue">What a new one holds.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <returns>True when it was created; false when one was already there, which is left exactly as it is.</returns>
    /// <remarks>
    /// <b>Only ever a create.</b> The terminal asks for a registry before its first enrolment; one another writer made
    /// between that look and this was written over with an empty one, and the enrolment it held was lost (review, round
    /// 18, PR #122). Under the registry's lock the look and the create are one act, and one that is there is never
    /// touched.
    /// </remarks>
    public static async Task<bool> CreateCatalogueAsync(
        string path,
        JsonObject catalogue,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalogue);

        using var registryLock = await LockAsync(path, cancellationToken).ConfigureAwait(false);
        using var held = await HoldAsync(path, cancellationToken).ConfigureAwait(false);

        if (held is not null)
        {
            return false;
        }

        await OverwriteRegistryAsync(null, path, catalogue, null, cancellationToken).ConfigureAwait(false);

        return true;
    }

    /// <summary>Writes a catalogue back through the handle it was read under.</summary>
    /// <param name="held">The handle, or null when the file did not exist.</param>
    /// <param name="path">The catalogue file.</param>
    /// <param name="catalogue">What it should hold.</param>
    /// <param name="original">The text it was read from, whose byte-order mark and line endings are kept, or null.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <returns>The write.</returns>
    /// <remarks>
    /// The public <see cref="CreateCatalogueAsync"/> is for a caller that only creates one, under the lock it takes itself.
    /// </remarks>
    private static async Task SaveHeldCatalogueAsync(
        FileStream? held,
        string path,
        JsonObject catalogue,
        string? original,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await OverwriteRegistryAsync(held, path, catalogue, original, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>What an add or a withdrawal decided, and what it wrote.</summary>
    /// <param name="Notes">One human-readable line per decision, in the order decided.</param>
    /// <param name="Written">Every file whose contents changed.</param>
    /// <remarks>
    /// The two are separate because a note is not evidence. Every step says what it did, including
    /// the ones that did nothing, and only the paths in <paramref name="Written"/> actually
    /// changed on disk — which is what a surface reporting "exactly what was removed" needs.
    /// </remarks>
    public sealed record Outcome(IReadOnlyList<string> Notes, IReadOnlyList<string> Written);
}
