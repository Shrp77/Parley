using System.Globalization;
using Grpc.Core;
using Grpc.Net.Client;
using Parley.Core;
using Parley.Setup;
using Wire = Parley.Transport;

namespace Parley.Cli;

/// <summary>
/// <c>parley waiting</c> with no agent named: what waits for the agent the repository it runs in is, in every project this
/// machine includes it in, added together.
/// </summary>
/// <remarks>
/// <para>
/// <b>The plugin's waiting hook asks this, because it cannot find the agent itself.</b> A repository's <c>.mcp.json</c>
/// says only which agent it is; the name and the projects are in this machine's Agents registry, which only this tool reads
/// (<see cref="RepositoryAgent"/>). A hook that read the old entries found nothing in a moved file and said nothing at all,
/// which strands mail and work owed with every indicator quiet.
/// </para>
/// <para>
/// <b>Each project is asked at once, and each within <see cref="Within"/>.</b> A broker that accepts a connection and never
/// answers costs that long and is dropped, and the others' counts are still printed: one project slow to answer must not
/// silence the mail in the rest. The bound is under the hook's own five seconds, so a warm tool answers inside it. A project
/// that could not be asked is named on standard error, so a person running this sees which, and, with <c>--with-reach</c>,
/// on a line after the counts on standard output, which is all the hook reads, so counts missing a project never read as
/// complete.
/// </para>
/// <para>
/// The counts are printed as <c>parley waiting &lt;agent&gt;</c> prints them, so a reader of one reads the other. Nothing is
/// marked delivered: the broker's waiting call counts and takes nothing.
/// </para>
/// </remarks>
internal static class WaitingHere
{
    private const int Config = 78;
    private const int Unavailable = 69;

    /// <summary>How long one project's broker is given to answer.</summary>
    internal static readonly TimeSpan Within = TimeSpan.FromSeconds(3);

    /// <summary>Asks every project the repository's agent is in, and prints the counts added together.</summary>
    /// <param name="here">The repository's agent, or null when the folder is not one.</param>
    /// <param name="whyNot">Why <paramref name="here"/> is null.</param>
    /// <param name="onlyProject">A project named with <c>--project</c>, to ask that one alone, or null.</param>
    /// <param name="withFiles">Whether to add the file gone notices as a third count.</param>
    /// <param name="withOwed">Whether to add the exchanges owed as the last count.</param>
    /// <param name="output">Where the counts go.</param>
    /// <param name="error">Where a refusal, or a project that could not be asked, goes.</param>
    /// <param name="withReach">Whether to name a project that could not be asked on a line after the counts as well.</param>
    /// <returns>0 when something answered or nothing needed asking; 78 when this is not an agent here, or the project
    /// named is not one of its; 69 when no project's broker answered.</returns>
    public static async Task<int> RunAsync(
        RepositoryAgent? here,
        string whyNot,
        string? onlyProject,
        bool withFiles,
        bool withOwed,
        TextWriter output,
        TextWriter error,
        bool withReach = false)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (here is null)
        {
            await error.WriteLineAsync(
                whyNot + " `parley waiting` with no agent asks about the agent this repository is; name one to ask about " +
                "another.").ConfigureAwait(false);

            return Config;
        }

        var asked = here.Projects;

        if (!string.IsNullOrWhiteSpace(onlyProject))
        {
            asked = [.. asked.Where(each => string.Equals(each.Project, onlyProject, StringComparison.Ordinal))];

            if (asked.Count == 0)
            {
                await error.WriteLineAsync(
                    $"{here.Agent.Value} is not in {onlyProject} on this machine" +
                    (here.Projects.Count == 0
                        ? "; it is in no project here."
                        : $"; it is in {string.Join(", ", here.Projects.Select(each => each.Project))}."))
                    .ConfigureAwait(false);

                return Config;
            }
        }

        var answers = await Task.WhenAll(asked.Select(each => AskAsync(here.Agent, each))).ConfigureAwait(false);

        long messages = 0, polls = 0, notices = 0, owed = 0;
        var answered = 0;
        var missed = new List<string>();

        foreach (var (inclusion, notice, problem) in answers)
        {
            if (notice is null)
            {
                await error.WriteLineAsync($"{inclusion.Project}: {problem}").ConfigureAwait(false);
                missed.Add($"{inclusion.Project} ({problem})");

                continue;
            }

            answered++;
            messages += notice.MessagesWaiting;
            polls += notice.ClosurePollsWaiting;
            notices += notice.FileNoticesWaiting;
            owed += notice.ExchangesOwed;
        }

        // Nothing answering is not "nothing waiting": said by the exit code, so a reader of the counts does not take
        // silence for an empty inbox. An agent in no project has nothing to wait for, which is an answer.
        if (asked.Count > 0 && answered == 0)
        {
            return Unavailable;
        }

        var line = string.Create(CultureInfo.InvariantCulture, $"{messages} {polls}");

        if (withFiles)
        {
            line += string.Create(CultureInfo.InvariantCulture, $" {notices}");
        }

        if (withOwed)
        {
            line += string.Create(CultureInfo.InvariantCulture, $" {owed}");
        }

        await output.WriteLineAsync(line).ConfigureAwait(false);

        // **Said beside the counts as well, when asked**, on a line of its own after them, because the hook reads only
        // standard output: without it, counts missing a project read as complete (review, round 16, PR #122). Only with
        // --with-reach, because an older hook reads every word on standard output as a count, and a line it did not ask for
        // made it read the whole answer as nothing waiting (round 17).
        if (withReach && missed.Count > 0)
        {
            await output.WriteLineAsync("not reached: " + string.Join("; ", missed)).ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>Asks one project's broker, giving up after <see cref="Within"/>.</summary>
    /// <param name="agent">Who to ask about.</param>
    /// <param name="inclusion">The project, and where its broker is.</param>
    /// <returns>The counts, or null and why.</returns>
    private static async Task<(RepositoryInclusion Inclusion, Wire.Notice? Notice, string? Problem)> AskAsync(
        AgentName agent,
        RepositoryInclusion inclusion)
    {
        if (inclusion.Endpoint is not { } configured)
        {
            return (inclusion, null, "this machine has no project of that name, so its broker is not known");
        }

        string endpoint;

        try
        {
            // Validated as every other address this tool dials is, so one the registry holds is refused for the same
            // reasons a flag would be.
            endpoint = BrokerEndpoint.Read(name => name == BrokerEndpoint.Variable ? configured : null);
        }
        catch (InvalidOperationException refused)
        {
            return (inclusion, null, refused.Message);
        }

        try
        {
            using var channel = GrpcChannel.ForAddress(endpoint);

            var notice = await new Wire.Agents.AgentsClient(channel)
                .WaitingAsync(new Wire.WaitingRequest { Agent = agent.Value }, deadline: DateTime.UtcNow.Add(Within))
                .ConfigureAwait(false);

            return (inclusion, notice, null);
        }
        catch (RpcException failure)
        {
            return (inclusion, null, failure.StatusCode switch
            {
                StatusCode.Unavailable => $"no broker is listening at {endpoint}",
                StatusCode.DeadlineExceeded => $"the broker at {endpoint} did not answer within {Within.TotalSeconds.ToString(CultureInfo.InvariantCulture)} seconds",
                _ => "the broker refused that: " + Inert.Line(failure.Status.Detail),
            });
        }
    }
}
