using Parley.Client.Rendering;
using Xunit;

namespace Parley.Client.Tests;

/// <summary>The one form a message names an exchange in (spec 036, FR-019).</summary>
/// <remarks>
/// <b>The owner, 2026-11-06:</b> "exchange #[XXX]" or "exchanges #[XXX], #[YYY] and #[ZZZ]", and agents are told so. Every
/// other way of writing a number stays plain text, so ordinary numbers never become links.
/// </remarks>
[Unit]
public sealed class ExchangeReferencesTests
{
    [Theory]
    [InlineData("Thanks for the answers on exchange #351.", new long[] { 351 })]
    [InlineData("Exchange #7 is done.", new long[] { 7 })]
    [InlineData("EXCHANGE #12", new long[] { 12 })]
    [InlineData("exchanges #349, #350 and #351", new long[] { 349, 350, 351 })]
    [InlineData("exchanges #349, #350, and #351", new long[] { 349, 350, 351 })]
    [InlineData("Exchanges #12 or #13", new long[] { 12, 13 })]
    [InlineData("exchanges #1,#2", new long[] { 1, 2 })]
    [InlineData("see exchange #4 and exchange #5", new long[] { 4, 5 })]
    [InlineData("(exchange #9)", new long[] { 9 })]
    public void The_form_is_a_reference(string text, long[] expected)
    {
        Assert.Equal(expected, ExchangeReferences.Find(text).Select(found => found.Exchange));
    }

    [Theory]
    [InlineData("Thanks for the answers on 351.")]
    [InlineData("#351")]
    [InlineData("exchange 351")]
    [InlineData("exchange #0351")]
    [InlineData("16,000 characters in 2026")]
    [InlineData("exchange #351abc")]
    [InlineData("subexchange #351")]
    [InlineData("exchange #1234567890123456789")]
    [InlineData("")]
    public void Nothing_else_is(string text)
    {
        Assert.Empty(ExchangeReferences.Find(text));
    }

    private static string? Known(string written) =>
        new[] { "alpha", "gift-cards" }.FirstOrDefault(name => string.Equals(name, written, StringComparison.OrdinalIgnoreCase));

    [Theory]
    [InlineData("See alpha#1427 for that.", "alpha", 1427, "alpha#1427")]
    [InlineData("alpha#7", "alpha", 7, "alpha#7")]
    [InlineData("(gift-cards#12)", "gift-cards", 12, "gift-cards#12")]
    [InlineData("Alpha#3 is done.", "alpha", 3, "Alpha#3")]
    [InlineData("exchange alpha#9", "alpha", 9, "alpha#9")]
    public void A_known_projects_name_and_a_number_is_that_projects_exchange(string text, string project, long exchange, string covers)
    {
        var found = Assert.Single(ExchangeReferences.Find(text, Known));

        Assert.Equal((project, exchange), (found.Project, found.Exchange));
        Assert.Equal(covers, text.Substring(found.Start, found.Length));
    }

    [Theory]
    [InlineData("C#1")]
    [InlineData("billing#4")]
    [InlineData("orders/alpha#4")]
    [InlineData("orders-alpha#4")]
    [InlineData("alpha-orders#4")]
    [InlineData("me@alpha#4")]
    [InlineData("https://example.test/alpha#4")]
    [InlineData("alpha #4")]
    [InlineData("alpha#04")]
    [InlineData("alpha#4th")]
    [InlineData("alpha#1234567890123456789")]
    [InlineData("##alpha#")]
    public void Anything_else_before_a_number_is_plain_text(string text)
    {
        Assert.Empty(ExchangeReferences.Find(text, Known));
    }

    [Fact]
    public void Both_forms_are_found_in_the_order_they_are_written()
    {
        var found = ExchangeReferences.Find("alpha#5, then exchanges #1 and #2, then gift-cards#5", Known);

        Assert.Equal([("alpha", 5L), (null, 1L), (null, 2L), ("gift-cards", 5L)], found.Select(one => (one.Project, one.Exchange)));
    }

    [Fact]
    public void With_no_projects_given_a_name_and_a_number_is_plain_text()
    {
        Assert.Empty(ExchangeReferences.Find("alpha#5"));
    }

    [Fact]
    public void Each_reference_covers_exactly_its_hash_and_number()
    {
        const string text = "exchanges #349 and #35";

        Assert.Equal(["#349", "#35"], ExchangeReferences.Find(text).Select(found => text.Substring(found.Start, found.Length)));
    }

    [Fact]
    public void A_list_takes_only_numbers_written_with_their_hash()
    {
        // "and 351" ends the list: a number without its # is not one of them.
        Assert.Equal([349L], ExchangeReferences.Find("exchanges #349 and 351").Select(found => found.Exchange));
    }
}
