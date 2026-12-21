using System.Net;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>
/// That the confirm page for starting everything held up gives no all-clear about a project it could not read.
/// </summary>
/// <remarks>
/// With its only project out of reach, the page said "Nothing is held up." beside the line naming that project: the all-clear
/// the terminal's Alt+h was fixed for, which the terminal and the web said in different words (lens 3 on a6e1d26f). Both
/// now take their sentences from <c>StartEverything</c>.
/// </remarks>
[Integration]
public sealed class StartHeldSpeaksOnlyOfWhatItReadTests
{
    [Fact]
    public async Task A_project_that_could_not_be_read_is_named_and_nothing_held_is_said_only_of_what_was_read()
    {
        using var console = new DeadBrokerConsole();
        using var client = console.CreateStubbornClient();

        var body = WebUtility.HtmlDecode(await client.GetStringAsync(
            new Uri("/StartHeld", UriKind.Relative), TestContext.Current.CancellationToken));

        Assert.Contains(
            $"{DeadBrokerConsole.Project} could not be read, so this starts no agent: a freeze there is not known, and it may be on any of them.",
            body,
            StringComparison.Ordinal);
        Assert.Contains("Nothing is held up in what could be read.", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Nothing is held up.", body, StringComparison.Ordinal);
    }
}
