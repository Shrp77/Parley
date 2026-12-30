using Microsoft.AspNetCore.Mvc;
using Parley.Client;
using Parley.Client.Finding;

namespace Parley.Web.Pages;

/// <summary>What the search's script fetches: the results drawn again after each project's answer (feature 084, FR-007).</summary>
/// <remarks>
/// One answer that goes on until every project has answered, each drawing whole and ended by <see cref="Finding.FindShown.Ends"/>. So the order and
/// every sentence are made here alone, a script only puts them in place, and a browser that allows few requests at a time needs
/// one. When the person types on, the browser drops it, and that stops every project's scan.
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
public sealed class FindLiveModel(BrokerDirectory directory) : FindAddress(directory)
{
    /// <summary>Whether the page's results are drawn, rather than the list under the field.</summary>
    [BindProperty(SupportsGet = true)]
    public bool Whole { get; set; }

    /// <summary>The results, as they come.</summary>
    public IAsyncEnumerable<FindResult> Results => Ask(brief: !Whole, HttpContext.RequestAborted);

    /// <summary>Reads what is looked for. The page asks as it is drawn.</summary>
    public void OnGet() => Read();
}
