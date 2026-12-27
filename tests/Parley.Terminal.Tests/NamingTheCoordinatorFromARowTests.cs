using Parley.Client.Views;
using Terminal.Gui.Input;
using Xunit;

namespace Parley.Terminal.Tests;

/// <summary>
/// That an agent's row names it the project's coordinator, or stops it being one, once the person has read what that
/// does, and changes nothing until the second choice is taken (SPEC.md §5.7, §10.2 <c>set_coordinator</c>).
/// </summary>
/// <remarks>Every case presses the keys and reads the broker, as <see cref="StoppingFromARowTests"/> does.</remarks>
[Integration]
public sealed class NamingTheCoordinatorFromARowTests
{
    private const string Entry = "Roadmap coordinator...";
    private const string Leave = "Leave it as it is";

    private static readonly string Make = $"Make {Seated.Orders.Value} the coordinator";
    private static readonly string Stop = $"Stop {Seated.Orders.Value} coordinating";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Naming_is_described_and_the_first_choice_changes_nothing()
    {
        await using var seated = await OnAgentsAsync();

        await ChooseAsync(seated, Seated.Orders.Value, Entry);

        var describing = (ChoiceDialog)seated.Session.Find(Entry);

        Assert.Equal([Leave, Make], Choices(describing));
        Assert.Contains("becomes the coordinator", describing.Described, StringComparison.Ordinal);
        Assert.Equal(Leave, describing.Chosen);

        await seated.Session.PressThenSettleAsync(Key.Enter, () => seated.Shell.Settled);

        Assert.Null(await seated.Operators.CoordinatorAsync(Ct));
    }

    [Fact]
    public async Task Choosing_it_names_the_agent_and_choosing_again_clears_it()
    {
        await using var seated = await OnAgentsAsync();

        await ChooseAsync(seated, Seated.Orders.Value, Entry);
        var naming = (ChoiceDialog)seated.Session.Find(Entry);
        seated.Session.Row(naming.Choices, Make);
        await seated.Session.PressThenSettleAsync(Key.Enter, () => seated.Shell.Settled);

        Assert.Equal(Seated.Orders, await seated.Operators.CoordinatorAsync(Ct));

        // The row says so, as All Agents does on the web (FR-004).
        Assert.Contains("  [ ] " + Seated.Orders.Value + AgentsRegion.CoordinatorMark, seated.Shell.Agents.List.Source!.ToList().Cast<object?>().Select(row => row?.ToString()));

        await ChooseAsync(seated, Seated.Orders.Value, Entry);
        var clearing = (ChoiceDialog)seated.Session.Find(Entry);

        Assert.Equal([Leave, Stop], Choices(clearing));

        seated.Session.Row(clearing.Choices, Stop);
        await seated.Session.PressThenSettleAsync(Key.Enter, () => seated.Shell.Settled);

        Assert.Null(await seated.Operators.CoordinatorAsync(Ct));
    }

    [Fact]
    public async Task A_retired_agent_is_not_offered_it()
    {
        await using var seated = await OnAgentsAsync();

        Assert.True(await seated.Operators.RetireAsync(Seated.Billing, Ct));
        await seated.Shell.RefreshAsync(Ct);
        await seated.Shell.Settled;
        await Walking.GoAsync(seated.Shell, Viewing.Project);
        seated.Focus<AgentsRegion>();

        Assert.DoesNotContain(Entry, Open(seated, Seated.Billing.Value));
    }

    private static async Task<Seated> OnAgentsAsync()
    {
        var seated = await Seated.OpenAsync(Ct);

        await Walking.GoAsync(seated.Shell, Viewing.Project);
        seated.Focus<AgentsRegion>();

        return seated;
    }

    private static IReadOnlyList<string> Open(Seated seated, string row)
    {
        seated.Session.Row(seated.Shell.Agents.List, row);
        seated.Session.Enter();

        return Choices((ChoiceDialog)seated.Session.Find(Seated.MenuOf(Parley.Core.AgentName.Create(row))));
    }

    private static async Task ChooseAsync(Seated seated, string row, string entry)
    {
        var offered = Open(seated, row);
        var menu = (ChoiceDialog)seated.Session.Find(Seated.MenuOf(Parley.Core.AgentName.Create(row)));

        menu.Choices.SelectedItem = offered.ToList().IndexOf(entry);
        Assert.Equal(entry, menu.Chosen);

        await seated.Session.PressThenSettleAsync(Key.Enter, () => seated.Shell.Settled);
    }

    private static IReadOnlyList<string> Choices(ChoiceDialog dialog) =>
        [.. dialog.Choices.Source!.ToList().Cast<object?>().Select(choice => choice?.ToString() ?? string.Empty)];
}
