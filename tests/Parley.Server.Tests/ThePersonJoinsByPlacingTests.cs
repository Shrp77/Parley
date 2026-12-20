using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Server.Tests;

/// <summary>A file the person places makes them a participant, as an agent's placement does (SPEC.md §5.0).</summary>
/// <remarks>
/// Asked for by the owner in exchange #314: a conversation the person started, and then an agent placed a file in, read as
/// the agents' alone, because the person's own file had joined nobody.
/// </remarks>
[Integration]
public sealed class ThePersonJoinsByPlacingTests
{
    private const string Orders = "orders@alpha";
    private const string Billing = "billing@alpha";

    private static readonly string Person = PersonSeat.On(ProjectName.Create("test")).Value;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_persons_file_in_the_agents_conversation_makes_the_person_one_of_its_participants()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var seat = await AttachedClient.AttachAsync(broker, Person, cancellationToken: Ct, adapter: PersonSeat.Adapter);
        await using var orders = await AttachedClient.AttachAsync(broker, Orders, cancellationToken: Ct);
        await using var billing = await AttachedClient.AttachAsync(broker, Billing, cancellationToken: Ct);
        var operators = broker.ConnectAsOperator();

        _ = await orders.Client.RequestAsync(Requests.Open(Orders, Billing, "what are the payment terms", "pricing"), cancellationToken: Ct);
        Assert.DoesNotContain(Person, await ParticipantsAsync(operators, "pricing"));

        var placed = await FileWire.PlaceAsPersonAsync(operators, "terms.md", "thirty days"u8.ToArray(), "pricing", Ct);

        Assert.Equal(Wire.PlaceOutcome.Placed, placed.Outcome);
        Assert.Contains(Person, await ParticipantsAsync(operators, "pricing"));
    }

    [Fact]
    public async Task The_person_stays_in_a_conversation_their_file_is_still_in_after_their_exchange_is_moved_out()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var seat = await AttachedClient.AttachAsync(broker, Person, cancellationToken: Ct, adapter: PersonSeat.Adapter);
        await using var billing = await AttachedClient.AttachAsync(broker, Billing, cancellationToken: Ct);
        await using var orders = await AttachedClient.AttachAsync(broker, Orders, cancellationToken: Ct);
        var operators = broker.ConnectAsOperator();

        var asked = Assert.Single((await seat.Client.RequestAsync(
            Requests.Open(Person, Billing, "check the rates", "handoff"), cancellationToken: Ct)).Outcomes).ExchangeId;
        _ = await FileWire.PlaceAsPersonAsync(operators, "rates.md", "twenty percent"u8.ToArray(), "handoff", Ct);
        _ = await billing.Client.RequestAsync(Requests.Open(Billing, Orders, "which rate do you use", "handoff"), cancellationToken: Ct);

        var move = new Wire.MoveExchangesRequest { Source = "handoff", Destination = "rates", NewConversation = true };
        move.Exchanges.Add(asked);
        Assert.Equal(string.Empty, (await operators.MoveExchangesAsync(move, cancellationToken: Ct)).Refused);

        Assert.Contains(Person, await ParticipantsAsync(operators, "handoff"));
        Assert.Contains(Person, await ParticipantsAsync(operators, "rates"));
    }

    private static async Task<IReadOnlyList<string>> ParticipantsAsync(Wire.Operators.OperatorsClient operators, string conversation)
    {
        var listed = await operators.ListConversationsAsync(new Wire.ListConversationsRequest(), cancellationToken: Ct);

        return [.. Assert.Single(listed.Conversations, c => c.ConversationId == conversation).Participants];
    }
}
