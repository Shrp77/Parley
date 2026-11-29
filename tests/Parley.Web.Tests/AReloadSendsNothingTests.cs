using System.Text.RegularExpressions;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>A page drawn as the answer to a form is remembered as a plain load of its address, so a reload sends nothing.</summary>
/// <remarks>
/// The person's report, exchange #58: after an install, reloading a page they had sent something from showed
/// ERR_CACHE_MISS on Android, because the browser kept the entry as a form to send again. Read off the page as served,
/// because the claim is about what the browser is given.
/// </remarks>
[Integration]
public sealed partial class AReloadSendsNothingTests
{
    private static readonly Uri SettingsUri = new("/Settings", UriKind.Relative);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("""name="__RequestVerificationToken"[^>]*value="([^"]+)""")]
    private static partial Regex Token();

    [Fact]
    public async Task A_page_answering_a_form_replaces_its_entry_with_its_address_without_the_handler()
    {
        var console = new TranscriptConsole();
        using var client = console.CreateClient();

        var form = await client.GetStringAsync(SettingsUri, Ct);

        Assert.DoesNotContain("data-forget-the-post", form, StringComparison.Ordinal);

        // No days given, so the page answers with itself and a refusal, as a failed send does.
        using var posted = await client.PostAsync(
            new Uri("/Settings?handler=Inbox", UriKind.Relative),
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = Token().Match(form).Groups[1].Value,
            }),
            Ct);

        var page = await posted.Content.ReadAsStringAsync(Ct);

        Assert.Equal(System.Net.HttpStatusCode.OK, posted.StatusCode);
        Assert.Contains("<script data-forget-the-post>", page, StringComparison.Ordinal);
        Assert.Contains("plain.searchParams.delete(\"handler\");", page, StringComparison.Ordinal);
        Assert.Contains("history.replaceState(history.state, \"\", plain.pathname + plain.search + plain.hash);", page, StringComparison.Ordinal);
    }
}
