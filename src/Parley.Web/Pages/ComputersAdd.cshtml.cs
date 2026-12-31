using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Client;
using Parley.Client.Views;
using Parley.Core;
using Parley.Web.AddComputer;

namespace Parley.Web.Pages;

/// <summary>A computer that arrived while the person was adding one.</summary>
/// <param name="Computer">The computer and its agents.</param>
/// <param name="Setup">What keeps an agent of it from starting, or null.</param>
/// <param name="Waits">The agent it keeps, or null.</param>
/// <param name="Stopped">An agent that stopped because it was refused a permission, or null.</param>
public sealed record Arrival(ComputerThere Computer, SetupHold? Setup, AgentThere? Waits, AgentThere? Stopped);

/// <summary>Takes a person through adding a computer, one step at a time (feature 083).</summary>
/// <remarks>
/// <b>Every step is a GET and changes nothing.</b> What was chosen is in the address, so a step can be loaded again, sent to another device and gone
/// back to. <see cref="AddChoices"/> checks all of it.
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
/// <param name="here">This computer.</param>
public sealed class ComputersAddModel(BrokerDirectory directory, ThisComputer here) : PageModel
{
    /// <summary>What was chosen.</summary>
    public AddChoices Choices { get; private set; } = null!;

    /// <summary>What the steps say.</summary>
    public StepWords Words { get; private set; } = null!;

    /// <summary>What this step says, or null for the two that only ask.</summary>
    public StepText? Text { get; private set; }

    /// <summary>This computer.</summary>
    public ThisComputer Here => here;

    /// <summary>The projects the new computer can work in.</summary>
    public IReadOnlyList<ProjectSettings> Projects { get; private set; } = [];

    /// <summary>Whether SSH is on here.</summary>
    public SshState Ssh { get; private set; }

    /// <summary>The computers that arrived.</summary>
    public IReadOnlyList<Arrival> Arrived { get; private set; } = [];

    /// <summary>The computers that are connected and were not at the start, and that the person may have had before.</summary>
    public IReadOnlyList<ComputerThere> Woke { get; private set; } = [];

    /// <summary>The projects that did not answer, so that a new computer may be missing.</summary>
    public IReadOnlyList<string> Unread { get; private set; } = [];

    /// <summary>What the part that looks again shows now, by which its script tells whether it changed.</summary>
    public string Standing { get; private set; } = string.Empty;

    /// <summary>Whether the page opens at its heading: after a step, and not where a field needs the person first.</summary>
    public bool HeadFirst => Request.Query.ContainsKey("step") && Choices is { Problem: null, FolderProblem: null, OtherProblem: null };

    /// <summary>Whether a computer was added since the person began, so that the first step begins with the next one.</summary>
    public bool Added { get; private set; }

    /// <summary>Whether the steps can be saved: not while the command in one of them lacks a name.</summary>
    public bool CanSave => Choices.Step == AddChoices.Prepare || Choices.Account.Length > 0;

    /// <summary>Shows a step, or gives the steps on the new computer as a file.</summary>
    /// <returns>The page or the file.</returns>
    public async Task<IActionResult> OnGetAsync()
    {
        var gone = HttpContext.RequestAborted;
        var reached = await NewComputers.ReadAsync(directory, gone).ConfigureAwait(false);

        Projects = directory.Projects;
        Unread = reached.Unread;
        Choices = AddChoices.Read(Request.Query, [.. Projects.Select(project => project.Name.Value)], here, reached);
        Words = new StepWords(Choices, here, WebBuild.Version);
        Added = Choices.Again is not null || reached.Connected.Any(computer => Choices.Came(computer) && !Choices.MayBeOld(computer));

        if (Choices.Step == AddChoices.Prepare)
        {
            Ssh = await here.LookForSshAsync(gone).ConfigureAwait(false);
        }

        if (Request.Query["as"] == "file" && Choices is { Problem: null, Step: >= AddChoices.Prepare } && CanSave)
        {
            return Steps(Choices.Step == AddChoices.Prepare);
        }

        switch (Choices.Step)
        {
            case AddChoices.Prepare:
                Standing = Ssh.ToString();
                break;

            case AddChoices.AddAgent when Choices.Again is null:
                var came = reached.Connected.Where(Choices.Came).ToLookup(Choices.MayBeOld);
                Arrived = [.. came[false].Select(Arrives)];
                Woke = [.. came[true]];
                Standing = string.Join(';', (Arrived.Count == 0 ? [Choices.Late ? "late" : "waiting"]
                    : Arrived.Select(one => $"{one.Computer.Name},{one.Computer.Agents.Count},{one.Setup?.Kind},{one.Stopped?.Agent.Name}{one.Stopped?.Agent.Presence}")).Concat(Woke.Select(computer => computer.Name)).Concat(Unread.Select(project => $"?{project}")));
                break;
        }

        Text = Choices.Step is AddChoices.Choose or AddChoices.Types ? null : TextOf(Choices.Step);

        return Page();
    }

    private static Arrival Arrives(ComputerThere computer)
    {
        var held = computer.Agents.Select(there => (There: there, Problem: SetupHolds.HeldBy(there.Agent))).FirstOrDefault(one => one.Problem is not null);

        return new Arrival(
            computer,
            held.Problem is { } problem ? SetupHolds.Of(held.There.Agent.Name, problem, owes: 0) : null,
            held.There,
            computer.Agents.FirstOrDefault(there => RunnerHolds.HeldBy(there.Agent) is null && MemoryHolds.HeldBy(there.Agent) is null && there.Agent is { Held: false, OpenOutside: false, Turns: { RunningSince: null, BackgroundTasks: 0, LastPermissionDenials: > 0 } }));
    }

    private StepText TextOf(int step, bool saved = false) => step switch
    {
        AddChoices.Prepare => Words.Prepare(Ssh),
        AddChoices.Install => Words.Install(),
        AddChoices.Connect => Words.Connect([.. Projects.Select(project => project.Name.Value)], saved),
        AddChoices.SetUp => Words.SetUp(saved),
        _ => Words.AddAgent(saved),
    };

    private FileContentResult Steps(bool prepare)
    {
        IEnumerable<int> steps = prepare ? [AddChoices.Prepare] : Words.All.Select(step => step.Step).Where(step => step >= AddChoices.Install);
        var title = prepare ? $"Turn on SSH on {here.Name}" : $"Connect a computer to Parley on {here.Name}";
        var system = prepare ? here.System : Choices.System;
        var text = StepsFile.Write(title, steps.Select(step => (Words.Shown(step), TextOf(step, saved: true))));

        // With a mark at the start, by which every editor on Windows reads it as what it is.
        return File(
            [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text.ReplaceLineEndings(system == ComputerSystem.Windows ? "\r\n" : "\n"))],
            "text/plain; charset=utf-8",
            prepare ? $"turn-on-ssh-on-{here.Name}.txt" : $"add-computer-to-{here.Name}.txt");
    }
}
