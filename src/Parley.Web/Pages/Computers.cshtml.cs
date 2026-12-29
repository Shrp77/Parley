using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Client;
using Parley.Client.Views;
using Parley.Core;
using Parley.Web.Pages.Shared;

namespace Parley.Web.Pages;

/// <summary>The computers that agents run on, and how the memory of one stands (SPEC.md §11.6).</summary>
/// <remarks>It opens on one computer and never on a bare list, because somebody who comes here asks why work waits.</remarks>
/// <param name="directory">The projects and their brokers.</param>
public sealed class ComputersModel(BrokerDirectory directory) : PageModel
{
    /// <summary>What <see cref="Range"/> says for the last day. Anything else is the last hour.</summary>
    public const string Day = "day";

    /// <summary>How many waiting pieces of work are listed before the rest are folded.</summary>
    public const int WaitingShown = 5;

    /// <summary>The computer asked for, if any.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Name { get; set; }

    /// <summary>How far back the graph goes.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Range { get; set; }

    /// <summary>What was done, once.</summary>
    [TempData]
    public string? Did { get; set; }

    /// <summary>Every computer.</summary>
    public IReadOnlyList<Computer> All { get; private set; } = [];

    /// <summary>The one shown, or null when there is none.</summary>
    public Computer? Shown { get; private set; }

    /// <summary>The projects that could not be read, whose computers may be missing.</summary>
    public IReadOnlyList<string> Unread { get; private set; } = [];

    /// <summary>The graph, or null where nothing is read.</summary>
    public MemoryChart? Chart { get; private set; }

    /// <summary>When it was read.</summary>
    public DateTimeOffset AsOf { get; private set; }

    /// <summary>Whether the graph goes back a day.</summary>
    public bool ByDay => string.Equals(Range, Day, StringComparison.OrdinalIgnoreCase);

    /// <summary>The address of a computer's page.</summary>
    /// <param name="computer">Its name.</param>
    /// <param name="day">Whether its graph goes back a day.</param>
    /// <returns>The address.</returns>
    public static string Address(string computer, bool day = false) =>
        $"/Computers?name={Uri.EscapeDataString(computer)}{(day ? $"&range={Day}" : string.Empty)}";

    /// <summary>Reads the computers.</summary>
    /// <returns>The page.</returns>
    public async Task OnGetAsync()
    {
        var over = ByDay ? TimeSpan.FromDays(1) : TimeSpan.FromHours(1);

        (All, Unread) = await Computers.ReadAsync(directory, over, HttpContext.RequestAborted).ConfigureAwait(false);
        AsOf = DateTimeOffset.UtcNow;
        Shown = Computers.Shown(All, Name, MachineName.Current);

        if (Shown is { Report: { Count: not MemoryCount.NotRead } report })
        {
            Chart = new MemoryChart(report, over, Shown.Waiting.Count > 0);
        }
    }

    /// <summary>Has a computer forget what it learnt of one kind of work, which it then measures again.</summary>
    /// <param name="computer">The computer.</param>
    /// <param name="learnt">The repository and the kind, as <see cref="Learnt"/> writes them.</param>
    /// <returns>The page again.</returns>
    public async Task<IActionResult> OnPostForgetAsync([FromForm] string? computer, [FromForm] string? learnt)
    {
        var split = learnt?.IndexOf('|', StringComparison.Ordinal) ?? -1;

        if (string.IsNullOrEmpty(computer) || split < 0)
        {
            return RedirectToPage();
        }

        var kind = new MemoryKind(learnt![(split + 1)..], learnt[..split], 0, 0, Known: false);
        bool? forgot = null;

        // Every project that reaches the computer reaches the same node, so the first that answers is enough.
        foreach (var project in directory.Projects)
        {
            var read = await BrokerDirectory.ReadAsync(() => new BrokerClient(directory.ClientFor(project))
                .ForgetMemoryAsync(computer, kind, HttpContext.RequestAborted)).ConfigureAwait(false);

            if ((forgot = read.Value) is not null)
            {
                break;
            }
        }

        Did = forgot switch
        {
            true => $"{computer} forgot what {kind.Kind} takes in {kind.Repository}. It measures it again from the next run.",
            false => $"{computer} had already forgotten that.",
            null => $"{computer} did not answer, so nothing was forgotten. Try again when Parley runs there.",
        };

        return Redirect(Address(computer, ByDay));
    }

    /// <summary>What a Forget button sends.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>The repository, which cannot hold a bar, and the kind.</returns>
    public static string Learnt(MemoryKind kind)
    {
        ArgumentNullException.ThrowIfNull(kind);

        return $"{kind.Repository}|{kind.Kind}";
    }
}
