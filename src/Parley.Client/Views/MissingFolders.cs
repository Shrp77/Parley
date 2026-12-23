using System.Globalization;
using Parley.Client.Rendering;

namespace Parley.Client.Views;

/// <summary>One answer to where a missing folder is, and what to do then.</summary>
/// <param name="Title">The answer, in the person's words: <c>I moved it</c>.</param>
/// <param name="Text">What to do.</param>
/// <param name="Strong">Words in <paramref name="Text"/> to stress, or empty.</param>
/// <param name="Command">The command to copy, or null.</param>
/// <param name="After">What is said under the command; empty without one.</param>
/// <param name="Retires">Whether the way out is to retire the agent, in each project it is in.</param>
public sealed record FolderAnswer(
    string Title, string Text, string Strong = "", string? Command = null, string After = "", bool Retires = false);

/// <summary>What a surface shows in place of steps while a folder is missing: what waits, then each answer to where it is.</summary>
/// <param name="Waiting">How much waits, to stress.</param>
/// <param name="Kept">That it is kept.</param>
/// <param name="FirstMissing">When Parley first found the folder missing; with several, one line for each agent.</param>
/// <param name="Answers">The answers, the likeliest first.</param>
public sealed record FolderQuestion(string Waiting, string Kept, IReadOnlyList<string> FirstMissing, IReadOnlyList<FolderAnswer> Answers);

/// <summary>What every surface says of an agent whose folder is not where it was (SPEC.md §14, feature 067).</summary>
/// <remarks>
/// Apart from <see cref="SetupHolds"/>, whose other reasons each have one thing that puts them right. Parley can't tell a folder
/// that moved from one on a drive that is off or one deleted on purpose, so it asks, and each answer says what to do.
/// </remarks>
internal static class MissingFolders
{
    /// <summary>The banner's heading.</summary>
    internal static string Title(SetupHold hold) => One(hold)
        ? $"{Who(hold)}’s folder on {hold.Machine} is not where it was"
        : $"The folders of {Who(hold)} on {hold.Machine} are not where they were";

    /// <summary>The banner's line.</summary>
    internal static string Body(SetupHold hold, PersonClock clock)
    {
        var one = One(hold);
        var looked = one
            ? $"Parley looks for it in {hold.Problem.Path}{(hold.Since is { } at ? $", and first found it missing at {Moves.When(at, clock)}" : "")}."
            : hold.Since is { } first ? $"Parley first found one missing at {Moves.When(first, clock)}." : "Parley can’t find them.";
        var waiting = hold.Waiting == 0 ? "" : $" {Messages(hold.Waiting)} waiting for {(one ? Who(hold) : "them")}.";

        return $"{looked}{waiting} Nothing is lost. "
            + (one ? "If you moved the folder, one command puts this right." : "If you moved the folders, one command in each puts this right.");
    }

    /// <summary>The dialog's heading.</summary>
    internal static string DialogTitle(SetupHold hold) => One(hold) ? $"Where is {Who(hold)}’s folder now?" : "Where are these folders now?";

    /// <summary>The dialog's first lines.</summary>
    internal static string Why(SetupHold hold) => One(hold)
        ? $"Parley looks for {Who(hold)} in {hold.Problem.Path} on {hold.Machine}. That folder is not there, so {Who(hold)} can’t work. Parley can’t tell where it went."
        : $"The folders of these agents on {hold.Machine} are not there, so the agents can’t work. Parley can’t tell where they went.";

    /// <summary>What waits, and the answers.</summary>
    internal static FolderQuestion Question(SetupHold hold, PersonClock clock)
    {
        var one = One(hold);
        var who = Who(hold);
        var several = hold.Agents.SelectMany(agent => agent.Projects.Select(at => at.Project)).Distinct(StringComparer.Ordinal).Count() > 1;

        return new FolderQuestion(
            hold.Waiting == 0 ? $"Nothing is waiting for {who}." : $"{Messages(hold.Waiting)} waiting for {who}.",
            hold.Waiting switch
            {
                0 => $"If a message comes, Parley keeps it until {(one ? $"{who} can" : "they can")} collect it.",
                1 => $"Nothing is lost: Parley keeps it until {who} {(one ? "answers" : "answer")} it.",
                _ => $"Nothing is lost: Parley keeps them all until {who} {(one ? "answers" : "answer")} them.",
            },
            one
                ? hold.Since is { } at ? [$"Parley first found the folder missing at {Moves.When(at, clock)}. It may have moved before that."] : []
                : [.. hold.Agents.Select(agent => agent.Role
                    + (agent.Setup is { } setup ? $": {setup.Path}{(setup.Since is { } since ? $", first found missing at {Moves.When(since, clock)}" : "")}" : ""))],
            [
                new(one ? "I moved it" : "I moved them",
                    $"On {hold.Machine}, open a terminal {Where(hold)} and run this{(one ? "" : " in each")}. {Moves.TheDot}",
                    Where(hold),
                    Moves.Command,
                    "That’s all. " + (hold.Waiting, one) switch
                    {
                        (0, true) => $"{who} works from there when the next message comes.",
                        (0, false) => "Each works from there when the next message comes.",
                        (1, true) => $"{who} starts there and picks up its 1 message.",
                        (_, true) => $"{who} starts there and picks up its {Number(hold.Waiting)} messages.",
                        _ => "Each starts there and picks up its messages.",
                    }
                    + " There is nothing to press here."),
                new("It is on a drive that is not connected",
                    one ? $"Connect the drive. That’s all: Parley sees the folder, and {who} works again."
                        : "Connect the drive. That’s all: Parley sees the folders, and the agents work again."),
                new("I deleted it on purpose",
                    $"Retire {(one ? who : "each agent")}{(several ? " in each project" : "")}. Its history stays, and you can bring it back."
                    + hold.Waiting switch
                    {
                        0 => "",
                        1 => " The 1 message stays open until you close it.",
                        var n => $" The {Number(n)} messages stay open until you close them.",
                    },
                    Retires: true),
                new("I moved it to another computer",
                    $"This command can’t bring {(one ? who : "an agent")} there. It would make a new agent on that computer."),
            ]);
    }

    private static string Where(SetupHold hold) => One(hold) ? $"in the folder where {Who(hold)} is now" : "in the folder where each one is now";

    private static bool One(SetupHold hold) => hold.Agents.Count == 1;

    private static string Who(SetupHold hold) => RunnerHolds.Names([.. hold.Agents.Select(agent => agent.Role)]);

    private static string Messages(int n) => n == 1 ? "1 message is" : $"{Number(n)} messages are";

    private static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);
}
