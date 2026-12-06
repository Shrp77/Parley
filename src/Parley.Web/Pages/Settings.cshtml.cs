using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Client;
using Parley.Configuration;
using Parley.Core;

namespace Parley.Web.Pages;

/// <summary>One project as the Parley-wide settings page lists it.</summary>
/// <param name="Project">What this machine's manifest says about it.</param>
/// <param name="Health">What its broker said when asked what it speaks and which build it is.</param>
public sealed record MachineProject(ProjectSettings Project, ProjectHealth Health);

/// <summary>
/// Settings for Parley as a whole rather than one project: how this browser draws the console, and what is on this
/// machine.
/// </summary>
/// <remarks>
/// <para>
/// <b>Nothing on this page changes the deployment.</b> The theme and density are preferences of this browser, kept in its
/// storage beside the navigation's collapsed state, so no surface owes them and no broker holds them. A setting that
/// changes the machine (autostart, defaults for new projects) is a decision about the deployment, which the terminal
/// owns; it would come here only with the same setting on every surface.
/// </para>
/// <para>
/// <b>The Inbox's closed window is the one setting kept for the machine</b> (spec 036): how far back the Closed view looks,
/// in <c>&lt;root&gt;/settings.json</c>, because the terminal's Inbox reads the same number. It changes what is shown, never
/// anything a broker holds.
/// </para>
/// <para>
/// <b>What is on this machine is read, never acted on</b>: the root the console follows, each project's address and
/// store, and the build each broker says it is, so a person can tell from one page whether an install took everywhere.
/// </para>
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
public sealed class ParleySettingsModel(BrokerDirectory directory) : PageModel
{
    /// <summary>The root this console follows, or null when it was handed a fixed list.</summary>
    public string? Root { get; private set; }

    /// <summary>Why the manifest could not be read, when it could not.</summary>
    public string? ManifestProblem { get; private set; }

    /// <summary>Each project and what its broker said.</summary>
    public IReadOnlyList<MachineProject> Projects { get; private set; } = [];

    /// <summary>How many days the Inbox's Closed view covers, as this machine's settings say.</summary>
    public int ClosedDays { get; private set; } = Parley.Configuration.ParleySettings.DefaultClosedDays;

    /// <summary>The window the person asked for.</summary>
    [BindProperty, FromForm]
    public int? Days { get; set; }

    /// <summary>What saving the window came to, when it was just saved or refused.</summary>
    public string? InboxSaid { get; private set; }

    /// <summary>Whether that was a refusal.</summary>
    public bool InboxRefused { get; private set; }

    /// <summary>How far this request may browse, and what Settings says other devices may.</summary>
    public FolderLimit Browsing { get; private set; } = new(true, FolderReach.Inside, [], FoldersDefaulted: true);

    /// <summary>The name this request reached the console by, as sent, for the banner that says where the person is.</summary>
    public string ReachedBy => new Microsoft.AspNetCore.Http.HostString(Request.Headers.Host.ToString()).Host;

    /// <summary>The names listed for other devices (<c>webUi.hosts</c>), for the banner shown at this machine.</summary>
    public IReadOnlyList<string> OtherDeviceNames { get; private set; } = [];

    /// <summary>How far other devices may reach, as the person chose: <c>anywhere</c>, <c>inside</c> or <c>nowhere</c>.</summary>
    [BindProperty, FromForm]
    public string? Allow { get; set; }

    /// <summary>The folders listed when the form was drawn, each as it is.</summary>
    [BindProperty, FromForm]
    public IList<string> Folders { get; set; } = [];

    /// <summary>A folder whose remove button was pressed.</summary>
    [BindProperty, FromForm]
    public string? Drop { get; set; }

    /// <summary>A folder typed to be added.</summary>
    [BindProperty, FromForm]
    public string? NewFolder { get; set; }

    /// <summary>What saving the folder limit came to, when it was just saved or refused.</summary>
    public string? BrowsingSaid { get; private set; }

    /// <summary>Whether that was a refusal.</summary>
    public bool BrowsingRefused { get; private set; }

    /// <summary>Sets how far the folder dialog reaches for other devices.</summary>
    /// <returns>The page, saying what happened.</returns>
    /// <remarks>
    /// <para>
    /// <b>From another device a limit only narrows</b> (owner, exchange #119): someone else who can reach the console's
    /// listed name must not be able to open more of this machine than the person chose. Narrower means a choice no wider
    /// than the one saved (Not at all, then Only inside these folders, then Anywhere) and, inside, folders each within one
    /// already allowed. Judged here, on the server, on what is saved at the moment of saving; the page greying out the wider
    /// choices only spares the person a refusal.
    /// </para>
    /// <para>
    /// The remove buttons and Add submit the whole form, so a removal or an addition saves with the choice shown.
    /// </para>
    /// </remarks>
    public async Task<IActionResult> OnPostBrowsingAsync()
    {
        var limit = FolderLimit.For(HttpContext, directory);

        if (directory.ManifestPath is not { Length: > 0 } root)
        {
            Refuse("This console was given its projects directly, so it has no deployment folder to keep the limit in.");
        }
        else if (Allow switch { "anywhere" => FolderReach.Anywhere, "inside" => FolderReach.Inside, "nowhere" => FolderReach.Nowhere, _ => (FolderReach?)null } is not { } reach)
        {
            Refuse("Choose how far other devices may browse.");
        }
        else if (Wanted(limit.OnThisMachine) is var (folders, problem) && problem is not null)
        {
            Refuse(problem);
        }
        else if (!limit.OnThisMachine && Widens(limit, reach, folders))
        {
            Refuse($"From another device you can narrow this, not widen it. To allow more, open Settings on {Parley.Core.MachineName.Current} itself.");
        }
        else if (ParleySettings.WriteFolderBrowsing(root, new FolderBrowsing(reach, folders)) is { } refused)
        {
            Refuse(refused);
        }
        else
        {
            BrowsingSaid = reach switch
            {
                FolderReach.Anywhere => "Saved. Other devices may browse every folder on this machine.",
                FolderReach.Nowhere => "Saved. Other devices cannot browse folders: they type a repository's path, which must be inside the folders listed.",
                _ when folders.Count == 0 => $"Saved. No folders are listed, so other devices cannot browse any until one is added on {Parley.Core.MachineName.Current} itself.",
                _ => $"Saved. Other devices may browse only inside {folders.Count} {(folders.Count == 1 ? "folder" : "folders")}.",
            };
        }

        await OnGetAsync().ConfigureAwait(false);

        return Page();

        void Refuse(string why)
        {
            BrowsingRefused = true;
            BrowsingSaid = why;
        }
    }

    /// <summary>The folders the form asks for: those listed, less the one removed, plus the one added.</summary>
    /// <param name="onThisMachine">Whether a folder may be added: only at this machine, where nothing is limited.</param>
    /// <returns>The folders, each once and as kept, or why the form cannot be taken.</returns>
    private (List<string> Folders, string? Problem) Wanted(bool onThisMachine)
    {
        var folders = new List<string>();

        foreach (var folder in Folders.Append(onThisMachine && !string.IsNullOrWhiteSpace(NewFolder) ? NewFolder : null))
        {
            if (folder is null || (Drop is not null && string.Equals(folder, Drop, StringComparison.Ordinal)))
            {
                continue;
            }

            if (ParleySettings.BrowsingFolderProblem(folder) is { } problem)
            {
                return ([], problem);
            }

            var kept = ParleySettings.BrowsingFolder(folder);

            if (!folders.Contains(kept, ParleySettings.PathComparer))
            {
                folders.Add(kept);
            }
        }

        if (!onThisMachine && !string.IsNullOrWhiteSpace(NewFolder))
        {
            return ([], $"Folders can be added only on {Parley.Core.MachineName.Current} itself.");
        }

        return folders.Count > ParleySettings.MostBrowsingFolders
            ? ([], $"At most {ParleySettings.MostBrowsingFolders} folders can be listed.")
            : (folders, null);
    }

    /// <summary>Whether a limit asked for from another device opens anything the saved one does not.</summary>
    /// <param name="saved">The limit as saved, read at the moment of saving.</param>
    /// <param name="reach">The reach asked for.</param>
    /// <param name="folders">The folders asked for.</param>
    /// <returns>True when it is wider in any way.</returns>
    /// <remarks>
    /// Every folder asked for must be within one already listed, whatever the reach: the folders count under Not at all,
    /// where a repository typed from another device is held to them, and a folder planted under Anywhere or Not at all
    /// would be kept when the person at this machine later picks Only inside (review, lens 1 run 1).
    /// </remarks>
    private static bool Widens(FolderLimit saved, FolderReach reach, IReadOnlyList<string> folders) =>
        reach > saved.Reach || !folders.All(saved.Holds);

    /// <summary>Sets how far back the Inbox's Closed view looks.</summary>
    /// <returns>The page, saying what happened.</returns>
    public async Task<IActionResult> OnPostInboxAsync()
    {
        if (directory.ManifestPath is not { Length: > 0 } root)
        {
            InboxRefused = true;
            InboxSaid = "This console was given its projects directly, so it has no deployment folder to keep the window in.";
        }
        else if (Days is not { } days)
        {
            InboxRefused = true;
            InboxSaid = $"Enter a whole number of days from {Parley.Configuration.ParleySettings.FewestClosedDays} to {Parley.Configuration.ParleySettings.MostClosedDays}.";
        }
        else if (Parley.Configuration.ParleySettings.WriteClosedDays(root, days) is { } refused)
        {
            InboxRefused = true;
            InboxSaid = refused;
        }
        else
        {
            InboxSaid = $"Saved. The Inbox's Closed view covers {days} {(days == 1 ? "day" : "days")}, here and in the terminal.";
        }

        await OnGetAsync().ConfigureAwait(false);

        return Page();
    }

    /// <summary>Asks every project's broker which build and protocol it is.</summary>
    /// <returns>A task that completes when every broker answered or could not.</returns>
    public async Task OnGetAsync()
    {
        Root = directory.ManifestPath;
        ClosedDays = Root is { Length: > 0 } root
            ? Parley.Configuration.ParleySettings.ReadClosedDays(root)
            : Parley.Configuration.ParleySettings.DefaultClosedDays;
        ManifestProblem = directory.ManifestProblem;
        Browsing = FolderLimit.For(HttpContext, directory);
        OtherDeviceNames = Root is { Length: > 0 } listedIn ? ParleySettings.ReadWebUiHosts(listedIn, out _) : [];

        var asked = directory.Projects
            .Select(async project =>
            {
                var said = await BrokerDirectory.ReadAsync(async () =>
                    await new BrokerClient(directory.ClientFor(project))
                        .ImplementsAsync(HttpContext.RequestAborted).ConfigureAwait(false)).ConfigureAwait(false);

                return new MachineProject(
                    project,
                    new ProjectHealth(said.Value?.Protocol, said.Problem, said.Value?.BrokerVersion, said.Value?.StoreProblems));
            })
            .ToList();

        Projects = [.. (await Task.WhenAll(asked).ConfigureAwait(false)).OrderBy(p => p.Project.Name.Value, StringComparer.Ordinal)];
    }
}
