using System.Globalization;
using Parley.Configuration;
using Parley.Core;

namespace Parley.Headless;

/// <summary>
/// What to run to keep an agent resident, and where to run it.
/// </summary>
/// <param name="FileName">The executable.</param>
/// <param name="Arguments">Its arguments, already split.</param>
/// <param name="Timeout">How long to wait for one turn before giving up on it.</param>
/// <remarks>
/// <para>
/// The command carries no Request. The supervisor delegates a turn, never a judgement (SPEC.md §11.1):
/// a fleet that passed the work in would put it under the supervisor's identity instead of the
/// requester's, and would have to choose which of several waiting Requests to pass.
/// </para>
/// <para>
/// So the fleet's only job is to give the agent a turn. The agent then calls <c>parley_inbox</c>
/// through its own server, under its own identity, and sees exactly what it would have seen had a
/// person opened the session — which is what makes unattended work indistinguishable from attended
/// work, and what keeps §13's trust boundary intact.
/// </para>
/// </remarks>
public sealed record InvocationCommand(
    string FileName, IReadOnlyList<string> Arguments, TimeSpan Timeout)
{
    /// <summary>Which runner protocol this command speaks.</summary>
    public RunnerKind Kind { get; init; } = RunnerKind.Claude;
    /// <summary>
    /// The text that gives a resident agent a turn.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A turn is for doing the work</b> (§11.1). A runner that tells an agent to collect its mail and
    /// stop contradicts principle 2.1 and is a defect in the runner.
    /// </para>
    /// <para>
    /// It still does not describe the work: the messages carry their own, inside the envelope of §13 that
    /// marks them as another participant's words. A prompt that summarised them would be the operator
    /// paraphrasing one agent to another, outside that envelope and above it in authority.
    /// </para>
    /// </remarks>
    public const string Prompt =
        "Parley work is waiting for you. Call parley_inbox and act on what is there: do the work you " +
        "are asked for in this repository, or resolve what stops it, and send a parley_result for each " +
        "request. Pursue what you need from other agents with parley_request; a file a request names is " +
        "fetched into this repository with parley_file_fetch. An empty inbox does not mean there is nothing to do: " +
        "still_owed in its answer names every exchange that still waits on your next word. Carry each one on, or, if " +
        "its work is already done, send the parley_result that says so. Do not leave one to another session unless you " +
        "have checked that session is running now. End the turn only when each is answered, reported blocked, or " +
        "waiting on an answer you asked for, and say which.";

    /// <summary>
    /// The arguments that make a runner speak the fleet's turn protocol.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The vendor-specific part of this project, isolated here on purpose</b> (docs/runners.md). A resident
    /// agent is a process the fleet writes turns to and reads results from, and that requires
    /// agreeing on a wire format with whatever is on the other end. These are Claude Code's
    /// flags for it: a printing session that reads newline-delimited JSON turns from standard
    /// input and writes newline-delimited JSON events back. <see cref="AntigravityProtocolArguments"/> are the
    /// other runner's.
    /// </para>
    /// <para>
    /// They are appended rather than required, and skipped entirely when a template names its own
    /// <c>--input-format</c>, which is the escape hatch for a runner Parley does not know: the template is taken at its
    /// word and spoken to as the runner its executable names.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> ProtocolArguments { get; } =
    [
        "-p",
        "--input-format", "stream-json",
        "--output-format", "stream-json",
        "--verbose"
    ];

    /// <summary>
    /// The arguments that make the Antigravity CLI (<c>agy</c>) speak a persistent streaming session.
    /// </summary>
    /// <remarks>
    /// As Google's headless page gives them (antigravity.google/docs/cli/headless): streaming mode takes its prompts only
    /// from standard input, so there is no <c>-p</c>, and <c>--input-format stream-json</c> requires
    /// <c>--output-format stream-json</c>. Antigravity has no flag that names a session, so no
    /// <see cref="NamingArguments"/> are added.
    /// </remarks>
    public static IReadOnlyList<string> AntigravityProtocolArguments { get; } =
    [
        "--input-format", "stream-json",
        "--output-format", "stream-json"
    ];

    /// <summary>Identifies which runner a command line starts from its executable name.</summary>
    /// <param name="fileName">The executable name or path.</param>
    /// <returns><see cref="RunnerKind.Antigravity"/> for <c>agy</c>; otherwise <see cref="RunnerKind.Claude"/>.</returns>
    public static RunnerKind DetectKind(string? fileName) => AgentRunner.DetectKind(fileName);

    /// <summary>
    /// Whether a command template starts the Antigravity CLI rather than Claude Code.
    /// </summary>
    /// <param name="template">The command line from the registry.</param>
    /// <returns><see langword="true"/> when the executable is <c>agy</c>.</returns>
    public static bool IsAntigravityCommand(string? template) => AgentRunner.IsAntigravityCommand(template);

    /// <summary>
    /// Whether an OS process name belongs to a supported agent runner (<c>claude</c> or <c>agy</c>).
    /// </summary>
    /// <param name="processName">The running process name without extension.</param>
    /// <returns><see langword="true"/> when the process is a known agent runner.</returns>
    public static bool IsAgentProcessName(string? processName) => AgentRunner.IsAgentProcessName(processName);

    /// <summary>
    /// The arguments that make a resident session identifiable as the agent it is.
    /// </summary>
    /// <param name="agent">The registry name.</param>
    /// <returns>The runner's naming flag and its value.</returns>
    /// <remarks>
    /// <para>
    /// Supplied by the fleet from the registry rather than written into each launch
    /// configuration. The name already exists in this machine's Agents registry, and a second copy in
    /// a <c>-n</c> flag elsewhere is a copy that can disagree — at which point the session
    /// listing names one agent and the protocol names another, and the listing is the one a
    /// person reads.
    /// </para>
    /// <para>
    /// A resident agent persists, so its session is one an operator will later open by hand, and
    /// nineteen of them listed by first line rather than by name is a list nobody can use.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> NamingArguments(string agent) => ["-n", agent];

    /// <summary>How long to wait for one turn, when nothing says.</summary>
    /// <remarks>
    /// <para>
    /// Generous, because a resident agent survives its own timeouts, so the cost of waiting is
    /// small and the cost of giving up early is real: an abandoned turn leaves a reply owed to nobody, which has to be discarded before
    /// the next turn can trust what it reads.
    /// </para>
    /// <para>
    /// <b>Taken from <see cref="TurnBudget.Longest"/> rather than written here</b>, so the bound
    /// on a turn is stated once.
    /// </para>
    /// </remarks>
    public static TimeSpan DefaultTimeout { get; } = TurnBudget.Longest;

    /// <summary>
    /// Builds the command from a template written by an operator.
    /// </summary>
    /// <param name="template">The command line, with arguments separated by spaces.</param>
    /// <param name="agent">
    /// The registry name to label the session with, or <see langword="null"/> to leave it unnamed.
    /// </param>
    /// <param name="timeout">How long to wait for a turn, or <see langword="null"/> for the default.</param>
    /// <param name="workspace">
    /// The repository directory, which Antigravity is also given as <c>--add-dir</c> unless the template names one, so its
    /// <c>.agents</c> folder is read as the workspace's. Claude Code takes the working directory and is given nothing.
    /// </param>
    /// <param name="kind">
    /// Explicit runner protocol to speak, or <see langword="null"/> to detect from the executable name.
    /// </param>
    /// <returns>The parsed command.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="template"/> is empty, or starts Antigravity with an output format other than <c>stream-json</c>.
    /// </exception>
    /// <remarks>
    /// <para>
    /// Split on whitespace, honouring double quotes so a path containing spaces survives. It is
    /// not a shell: no pipes, no redirection, no variable expansion. That is a limitation and it
    /// is the safe direction — this string comes from a launch configuration, and a template
    /// interpreted by a shell would turn a typo in one into arbitrary command execution on the
    /// machine running the fleet.
    /// </para>
    /// <para>
    /// <see cref="ProtocolArguments"/> is appended rather than interpolated, so no template can
    /// place a protocol flag somewhere it would be read as a value, and no template can quietly
    /// omit one and leave the fleet talking to a process that cannot answer.
    /// </para>
    /// </remarks>
    public static InvocationCommand Parse(
        string template,
        string? agent = null,
        TimeSpan? timeout = null,
        string? workspace = null,
        RunnerKind? kind = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(template);

        var parts = AgentRunner.Split(template);

        if (parts.Count == 0)
        {
            throw new ArgumentException(
                "An invocation command needs at least an executable.", nameof(template));
        }

        var fileName = parts[0];
        var given = parts.Skip(1).ToList();
        var resolvedKind = kind ?? DetectKind(fileName);

        // A template that names its own input format is configuring a different runner (or pinning
        // its own stream flags), and appending Claude Code's flags to it would produce a command line
        // that means nothing to either. Taking the template at its word is the escape hatch, and it
        // covers the naming flag too: `-n` is Claude Code's spelling, not a universal one.
        if (given.Contains("--input-format", StringComparer.Ordinal))
        {
            return new InvocationCommand(fileName, given, timeout ?? DefaultTimeout)
            {
                Kind = resolvedKind,
            };
        }

        if (resolvedKind == RunnerKind.Antigravity)
        {
            List<string> agyArgs = [.. given];

            // The repository is named as a workspace folder as well as being the working directory. Unverified: the pull
            // request that added this saw a headless `agy` miss `.agents/` without it, and Google's documentation neither
            // says so nor contradicts it. Absolute, because `agy` before 1.6.1 skipped a relative `--add-dir` silently.
            if (!string.IsNullOrWhiteSpace(workspace)
                && !agyArgs.Contains("--add-dir", StringComparer.Ordinal))
            {
                agyArgs.Add("--add-dir");
                agyArgs.Add(Path.GetFullPath(workspace));
            }

            // `--input-format stream-json` requires `--output-format stream-json` (antigravity.google/docs/cli/headless), so a
            // template naming another output format cannot be a resident session, and starting it would fail every turn.
            var output = agyArgs.IndexOf("--output-format");

            if (output < 0)
            {
                agyArgs.AddRange(AntigravityProtocolArguments);
            }
            else if (output + 1 < agyArgs.Count && string.Equals(agyArgs[output + 1], "stream-json", StringComparison.Ordinal))
            {
                agyArgs.Add("--input-format");
                agyArgs.Add("stream-json");
            }
            else
            {
                throw new ArgumentException(
                    "an Antigravity command must leave out --output-format or give it stream-json: a resident session "
                    + "reads its turns as stream-json, which Antigravity speaks only with stream-json output.",
                    nameof(template));
            }

            return new InvocationCommand(fileName, agyArgs, timeout ?? DefaultTimeout)
            {
                Kind = RunnerKind.Antigravity,
            };
        }

        // An operator who named the session themselves meant it. Appending a second `-n` would
        // leave the runner to pick between them, which is a coin toss written as configuration.
        var named =
            agent is { Length: > 0 } &&
            !given.Contains("-n", StringComparer.Ordinal) &&
            !given.Contains("--name", StringComparer.Ordinal);

        List<string> arguments = named
            ? [.. given, .. NamingArguments(agent!), .. ProtocolArguments]
            : [.. given, .. ProtocolArguments];

        return new InvocationCommand(fileName, arguments, timeout ?? DefaultTimeout)
        {
            Kind = RunnerKind.Claude,
        };
    }

    /// <summary>Renders the command for a log or a refusal message.</summary>
    /// <returns>The executable and its arguments, quoted where they contain spaces.</returns>
    public override string ToString() =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{Quote(FileName)} {string.Join(' ', Arguments.Select(Quote))}");

    private static string Quote(string value) =>
        value.Contains(' ', StringComparison.Ordinal) ? "\"" + value + "\"" : value;
}
