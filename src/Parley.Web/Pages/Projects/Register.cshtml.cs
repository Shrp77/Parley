using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Client;

namespace Parley.Web.Pages.Projects;

/// <summary>
/// How to register a new agent with this project by hand.
/// </summary>
/// <remarks>
/// Instructions rather than a form, and deliberately. An agent's name is given by the machine it runs on, in that
/// machine's Agents registry (SPEC.md §4.1.2), so a console that registered an agent would be naming one on behalf of a
/// process that had not started, which is the forgery the whole trust model rests on preventing. The form that does it
/// for a repository on this machine is the agents page's Register panel.
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
public sealed class RegisterModel(BrokerDirectory directory) : PageModel
{
    /// <summary>Which project the new agent would join.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Project { get; set; }

    /// <summary>Finds the project.</summary>
    /// <returns>The page, or a redirect when the project is not one this machine knows.</returns>
    public IActionResult OnGet() =>
        directory.Find(Project) is null ? RedirectToPage("/Index") : Page();
}
