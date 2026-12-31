using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Parley.Client;
using Parley.Tests;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>A console of four projects that answer a search as the approved drawing has it (feature 084).</summary>
public sealed class FindConsole : WebApplicationFactory<Program>
{
    /// <summary>The projects, with the exchanges #351 of the drawing, one #97 and a few words.</summary>
    public FindConsole()
    {
        Brokers["alpha"].Lines.Add(FindBrokers.Line(351, "nightly-stock-report", "2026-12-22T21:10:00Z", "Please add the unit price to the nightly report.", "inventory@devbox", open: true));
        Brokers["beta"].Lines.Add(FindBrokers.Line(351, "first-import", "2026-09-14T18:35:00Z", "Import the first 200 products and tell me what was left out.", "human-user@beta", "orders@devbox"));
        Brokers["catalogue"].Lines.Add(FindBrokers.Line(351, "product-photos", "2026-11-03T14:02:00Z", "Which photo sizes do you store for a product?", "billing@devbox", "inventory@devbox"));
        Brokers["catalogue"].Lines.Add(FindBrokers.Line(97, "price-rounding", "2026-10-17T19:44:00Z", "Which rounding do your invoices use?", "inventory@devbox", message: 970));
        Brokers["storefront"].Lines.Add(FindBrokers.Line(351, "spring-prices", "2026-12-28T15:48:00Z", "Which rounding rule should the checkout use: half up, or half to even?", "orders@devbox", "human-user@storefront", you: true));

        var found = new Wire.FoundConversation { ConversationId = "price-rounding", AtUtc = "2026-10-17T19:44:00Z" };
        found.Participants.Add("billing@devbox");
        found.Participants.Add("inventory@devbox");
        Brokers["catalogue"].Conversations.Add(found);
        Brokers["alpha"].Agents.Add("rounding@devbox");
    }

    /// <summary>The projects.</summary>
    internal FindBrokers Brokers { get; } = new();

    /// <inheritdoc/>
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<BrokerDirectory>();
            services.AddSingleton(_ => Brokers.Directory());
        });
    }

    /// <summary>Reads a page.</summary>
    /// <param name="address">Its address.</param>
    /// <returns>Its text, with entities decoded where a test reads words.</returns>
    internal async Task<string> ReadAsync(string address)
    {
        using var client = CreateClient();
        return await client.GetStringAsync(new Uri(address, UriKind.Relative), TestContext.Current.CancellationToken);
    }
}
