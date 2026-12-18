using Parley.Configuration;
using Parley.Core;

namespace Parley.Mcp;

/// <summary>
/// Who this server speaks for, read once before the agent's first turn.
/// </summary>
/// <param name="Agent">
/// The agent every operation from this process acts as, or the default when <see cref="NotEnrolled"/> says why there is
/// none.
/// </param>
/// <param name="ResponderModel">
/// What to record as having produced a message when a call does not say. See SPEC.md §11.3.
/// </param>
/// <param name="Workspace">
/// The folder holding this checkout's <c>.mcp.json</c>, reported on attach so an operator can tell which repository a name
/// belongs to, or <see langword="null"/> when none was found.
/// </param>
/// <param name="LaunchToken">
/// What the node that started this process put in its environment (SPEC.md §11.7), presented on attach so the broker
/// knows Parley started it; null when somebody started it outside Parley.
/// </param>
/// <param name="Identity">
/// The repository's own identifier, read from its launch configuration, or the default when there is none (SPEC.md
/// §4.1.1). Reported on attach as a label and never as authority.
/// </param>
/// <remarks>
/// <para>
/// <b><see cref="Agent"/> comes from this machine's Agents registry and from nowhere else</b> (SPEC.md §4.1.2). It is
/// deliberately not a tool parameter, and that is the single most important decision in this project: no tool call can
/// change who the caller is, because no tool call mentions it. It is found by the identity in the checkout's
/// <c>.mcp.json</c>, and only when the registry's entry for that identity names the folder the file was found in, so a
/// commit that changes the identity cannot take another agent's name.
/// </para>
/// <para>
/// <b>The name is taken once, and kept for the session.</b> Which projects the agent is in may change while it runs, and
/// <see cref="AdapterLinks"/> follows them; the name does not, and a rename takes effect at the next start. A session that
/// started with no name, because its checkout was not enrolled yet or its setup was wrong, takes one the first time the
/// registry gives it one (<see cref="Again"/>), and keeps that one (the owner, 2026-12-01, exchange #68).
/// </para>
/// <para>
/// <b>A bad setup starts anyway, with no name, and says what to run</b> (the owner, 2026-12-01): an old launch
/// configuration, an unreadable one, an unreadable registry, or a registry entry enrolled from another folder. Refused at
/// the start, the agent had no tools at all and could not say why; started with no name, every tool answers with what is
/// wrong and what a person runs (<see cref="NotEnrolled"/>).
/// </para>
/// <para>
/// <b>Nothing a server entry sets decides where this connects.</b> The variables an entry from before the registry set
/// (<see cref="LaunchConfiguration.OldAgentVariable"/>, <see cref="LaunchConfiguration.OldProjectVariable"/>, a broker,
/// a workspace, an ownership line) are not read. A file whose entries still name an agent or a project is recognised as one
/// from before the registry (<see cref="LaunchConfiguration.IsOld"/>) and attaches nothing; a <c>parley</c> entry that sets
/// any other <c>PARLEY_</c> variable but the responder is refused by name (<see cref="LaunchConfiguration.Refused"/>) and
/// attaches nothing either, so a setting that does nothing is never left looking as if it did.
/// </para>
/// </remarks>
public sealed record ServerOptions(
    AgentName Agent,
    string ResponderModel,
    string? Workspace,
    string? LaunchToken = null,
    AgentIdentity Identity = default)
{
    /// <summary>The environment variable naming the default responder identity.</summary>
    public const string ResponderVariable = LaunchConfiguration.ResponderVariable;

    /// <summary>
    /// What a message is attributed to when the launch configuration names nothing.
    /// </summary>
    /// <remarks>
    /// SPEC.md §11.3 makes attribution a MUST on every message, so silence needs a value rather
    /// than an omission — and one that says plainly that nobody claimed anything, since the
    /// point of the field is telling a weak responder from a strong one.
    /// </remarks>
    public const string DefaultResponder = "unknown-model";

    /// <summary>Said after every reason a session has no name, so nobody restarts one to no purpose.</summary>
    private const string PicksItUp =
        "This session takes its name within a minute of the registry giving it one, with no restart.";

    /// <summary>Where this machine's Agents registry is, which <see cref="AdapterLinks"/> watches.</summary>
    public string? Registry { get; init; }

    /// <summary>This machine's root, whose projects say where a project with no address in the registry is.</summary>
    public string? Root { get; init; }

    /// <summary>Why this server has no name, in words for the agent, or null when it has one.</summary>
    /// <remarks>
    /// The adapter still starts (SPEC.md §4.1.2): a checkout nobody has enrolled here is an ordinary state, and so is one
    /// whose setup a person has still to put right. The agent is told what is wrong and what a person runs, and nothing is
    /// attached.
    /// </remarks>
    public string? NotEnrolled { get; init; }

    /// <summary>Reads who this server is again, from the same variables and folder, or null when nothing can.</summary>
    /// <remarks>
    /// <para>
    /// For a session that started with no name: <see cref="AdapterLinks"/> asks again at each look, and the first answer
    /// that has a name is the session's (decision 3 of 2026-12-01). Asked only while there is no name, so a name once taken
    /// is never replaced, and no tool call reaches it (Principle III).
    /// </para>
    /// <para>
    /// Null for options built by hand, as tests and the tools bound to one link build them, which have nothing to read.
    /// </para>
    /// </remarks>
    public Func<ServerOptions>? Again { get; init; }

    /// <summary>
    /// Reads the configuration from the process environment and the folder this process started in.
    /// </summary>
    /// <returns>The options this server was launched with.</returns>
    /// <exception cref="InvalidOperationException">
    /// The checkout's own <c>parley</c> entry sets a variable that is this machine's to choose, the machine's name and the
    /// registry's do not make an agent's name, or the responder claims the broker's namespace.
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>Most of what a person must put right starts the server with no name</b> (<see cref="NotEnrolled"/>), so the
    /// agent's tools can say what is wrong and what to run (the owner, 2026-12-01). The refusals that remain stop the
    /// start: an entry choosing the registry or the machine is a checked-in file reaching for what decides who this agent
    /// is (kept, the owner, 2026-12-01), and the other two are this machine's settings, which no tool could report better.
    /// </para>
    /// <para>
    /// Nothing here contacts a broker. A project whose broker is down is that project's problem (<see cref="AdapterLinks"/>).
    /// </para>
    /// </remarks>
    public static ServerOptions FromEnvironment() =>
        Read(Environment.GetEnvironmentVariable, Environment.CurrentDirectory);

    /// <summary>
    /// Reads the configuration from an arbitrary source of variables and a starting folder.
    /// </summary>
    /// <param name="read">Returns a variable's value, or <see langword="null"/> if it is unset.</param>
    /// <param name="startFolder">The folder the client started this process in.</param>
    /// <returns>The options this server was launched with.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="read"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="startFolder"/> is blank.</exception>
    /// <exception cref="InvalidOperationException">See <see cref="FromEnvironment"/>.</exception>
    /// <remarks>
    /// Separated from <see cref="FromEnvironment"/> so that the reading can be tested without mutating the process
    /// environment, which the test host shares between classes running in parallel.
    /// </remarks>
    public static ServerOptions Read(Func<string, string?> read, string startFolder)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentException.ThrowIfNullOrWhiteSpace(startFolder);

        var responder = Responder(read);
        var token = read(Parley.Core.LaunchToken.Variable) is { Length: > 0 } issued ? issued.Trim() : null;
        var registry = NodeCatalogue.PathFrom(read);
        var root = Path.GetFullPath(ProjectManifest.Locate(null, read));
        Func<ServerOptions> again = () => Read(read, startFolder);

        // Each sentence says what is wrong and what a person runs, and that this session needs nothing else: it takes its
        // name the first time the registry gives it one (AdapterLinks).
        ServerOptions Unnamed(string? workspace, AgentIdentity identity, string why) =>
            new(default, responder, workspace, token, identity)
            {
                Registry = registry,
                Root = root,
                NotEnrolled = why + " " + PicksItUp,
                Again = again,
            };

        string? Held(AgentIdentity identity, string at) =>
            NodeCatalogue.TryReadFrom(registry, out var held, out _) ? held.NameAt(identity, at) : null;

        if (LaunchConfiguration.Find(startFolder) is not { } folder)
        {
            return Unnamed(
                null, default,
                $"No {LaunchConfiguration.FileName} was found for {startFolder}, so " +
                (Held(default, startFolder) is { } lost
                    ? $"Parley cannot tell which agent this is. A person runs 'parley repair {lost}', which writes it again."
                    : "this is not a checkout enrolled with Parley. A person enrols it with 'parley enroll <folder>'."));
        }

        var file = Path.Combine(folder, LaunchConfiguration.FileName);

        if (!LaunchConfiguration.TryRead(folder, out var configuration, out var unreadable))
        {
            return Unnamed(
                folder, default,
                $"This repository's {LaunchConfiguration.FileName} could not be read, so Parley cannot tell which agent " +
                $"this is: {unreadable} A person fixes or replaces it, or runs 'parley enroll {folder}' to write it again.");
        }

        if (configuration.IsOld)
        {
            // Before the entry's variables are looked at: a file from before the registry set them in its entries, and it
            // needs the move whatever they were.
            // An agent this machine already holds needs only its file put right, by a name the person knows (feature 065).
            var known = Held(configuration.Identity, folder);

            return Unnamed(
                folder, configuration.Identity,
                $"This repository's {LaunchConfiguration.FileName} is from before the Agents registry: its entries name " +
                "projects, which this version does not obey. " +
                (known is not null
                    ? $"This machine still has the agent enrolled, so a person runs 'parley repair {known}', which puts the " +
                      "file right and starts it."
                    : "Run 'parley enroll --move'. It moves them into this " +
                      $"machine's registry and leaves the file holding one '{LaunchConfiguration.EntryKey}' entry and this " +
                      "checkout's identity."));
        }

        // Kept as a refusal to start (the owner, 2026-12-01): the entry is a checked-in file, and what it set is already in
        // this process's environment, so nothing read from here on could be trusted to be this machine's.
        // In any case: Windows reads `parley_node_config` as PARLEY_NODE_CONFIG (LaunchConfiguration.IsParleyVariable).
        if (configuration.EntrySets.FirstOrDefault(set => LaunchConfiguration.ChosenByTheMachine.Contains(set, StringComparer.OrdinalIgnoreCase)) is { } chosen)
        {
            throw new InvalidOperationException(
                $"Parley cannot start: the '{LaunchConfiguration.EntryKey}' entry in {file} sets {chosen}, which " +
                "decides which agent this is and is this machine's to say. Remove it from the entry.");
        }

        // Every other PARLEY_ setting an entry makes is a bad setup (the owner, 2026-12-01): refused, so the person who
        // wrote it is told, and started with no name, so the tools can say so. Nothing it chose is read.
        if (configuration.SpelledTwice is { } twice)
        {
            return Unnamed(
                folder, configuration.Identity,
                $"The '{LaunchConfiguration.EntryKey}' entry in {file} sets {twice} more than once, in different case, so " +
                "which value a process sees depends on the machine. A person keeps one spelling and removes the other.");
        }

        if (configuration.Refused is { } set)
        {
            return Unnamed(
                folder, configuration.Identity,
                $"The '{LaunchConfiguration.EntryKey}' entry in {file} sets {set}, and Parley obeys no setting in that " +
                $"entry but {LaunchConfiguration.ResponderVariable}: this agent's name, projects and brokers are this " +
                $"machine's, in its Agents registry. " +
                (Held(configuration.Identity, folder) is { } refused
                    ? $"A person runs 'parley repair {refused}', which takes it out. "
                    : $"A person removes {set} from the entry. ") +
                $"A project reached through a " +
                $"tunnel is added by address with 'parley enroll {folder} --into <project> --broker <address>'.");
        }

        if (!configuration.Identity.Known)
        {
            return Unnamed(
                folder, default,
                $"{file} holds no {LaunchConfiguration.IdentityMember}, so " +
                (Held(default, folder) is { } lost
                    ? $"Parley cannot tell which agent this is. A person runs 'parley repair {lost}', which puts it back."
                    : $"this checkout is not enrolled. A person enrols it with 'parley enroll {folder}'."));
        }

        var identity = configuration.Identity;

        if (!NodeCatalogue.TryReadFrom(registry, out var catalogue, out var problem))
        {
            // Never a fallback to the repository: that is the route from a commit to a name this registry exists to close.
            return Unnamed(
                folder, identity,
                $"This machine's Agents registry, {registry}, could not be read, so Parley cannot tell which agent this " +
                $"is. {problem} A person fixes or moves the file; 'parley enroll {folder}' then enrols this checkout again.");
        }

        if (catalogue.NameOf(identity) is not { } role)
        {
            return Unnamed(
                folder, identity,
                catalogue.ProblemOf(identity) is { } unusable
                    ? $"This machine's Agents registry ({registry}) cannot use its entry for this checkout: {unusable}"
                    : $"This checkout is not enrolled on this machine. A person enrols it with 'parley enroll {folder}'.");
        }

        // The defence against a commit that changes the identity to another agent's on this machine (research R6): that
        // agent's entry names its own folder, not this one, so this process takes no name.
        if (!LocalFolder.Same(catalogue.WorkspaceFor(identity), folder))
        {
            return Unnamed(
                folder, identity,
                "This machine's Agents registry has this checkout's identity enrolled from another folder, not " +
                $"{folder}, so this session takes no name. If this folder is the agent's now, run 'parley enroll {folder}' " +
                "to repoint it; if this repository's identity was copied from another, give it its own first.");
        }

        if (!MachineName.TryNameHere(role, out var agent))
        {
            throw new InvalidOperationException(
                $"Parley cannot start: '{role}' and this machine ({MachineName.Current}) do not make an agent's name.");
        }

        // **The registry's spelling of the folder, never the session's**, is what the broker is told. They are one folder on
        // this machine (LocalFolder), but the broker compares as it compares any machine's, by spelling, and a second
        // spelling read as another repository and refused the attach (review, round 17, PR #122).
        return new ServerOptions(agent, responder, catalogue.WorkspaceFor(identity) ?? folder, token, identity)
        {
            Registry = registry,
            Root = root,
        };
    }

    /// <summary>Reads the responder this server attributes messages to.</summary>
    /// <param name="read">The source of variables.</param>
    /// <returns>The responder, defaulted when unset.</returns>
    /// <exception cref="InvalidOperationException">It claims the broker's reserved namespace.</exception>
    /// <remarks>
    /// Refused at start-up, because the broker refuses it on every send. SPEC.md §11.3 reserves the namespace and makes
    /// refusing an adapter that claims it a MUST, so a server configured this way would launch cleanly and then fail every
    /// operation, reported to the model rather than to whoever wrote the launch configuration.
    /// </remarks>
    private static string Responder(Func<string, string?> read)
    {
        // Defaulted rather than required, because most deployments have one and the same answer
        // and a variable everybody must set is a variable everybody sets wrong once.
        var responder = read(ResponderVariable);

        if (string.IsNullOrWhiteSpace(responder))
        {
            return DefaultResponder;
        }

        if (Parley.Core.Responder.IsReserved(responder))
        {
            throw new InvalidOperationException(
                $"{ResponderVariable} is '{responder}', and the '{Parley.Core.Responder.ReservedPrefix}' " +
                "namespace is reserved for the broker's own attributions. See SPEC.md §11.3: an " +
                "adapter claiming it could forge a broker-authored close, so every message this " +
                "server sent would be refused.");
        }

        return responder;
    }
}
