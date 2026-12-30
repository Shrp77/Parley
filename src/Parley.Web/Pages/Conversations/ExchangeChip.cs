using Parley.Client.Rendering;

namespace Parley.Web.Pages.Conversations;

/// <summary>How an exchange stands, as a message's chip shows it (specs/071-exchange-chip).</summary>
/// <remarks>
/// The kind picks the chip's colour, which only adds to its word and icon: every kind has a word of its own, so no state is
/// told by colour alone (FR-002).
/// </remarks>
public enum ChipKind
{
    /// <summary>The export does not hold the exchange, so the chip says its number and nothing else.</summary>
    Unknown = 0,

    /// <summary>Still open: something is still owed on it.</summary>
    Open,

    /// <summary>Finished: done, answered or acknowledged.</summary>
    Done,

    /// <summary>Finished blocked.</summary>
    Blocked,

    /// <summary>Closed before it finished: by the person, by the agents' consensus, or a to-do the person closed.</summary>
    Closed,

    /// <summary>Settled by something written in another exchange (SPEC.md §5.6).</summary>
    Settled,
}

/// <summary>One exchange's number and state, drawn at the right of a message's header.</summary>
/// <param name="Exchange">The exchange's number.</param>
/// <param name="Kind">How it stands.</param>
/// <param name="Word">The state in a word or two, such as <c>Open</c> or <c>Settled in #9</c>; empty for <see cref="ChipKind.Unknown"/>.</param>
/// <param name="Icon">The icon's SVG path data on Material's 960 unit grid, or <see langword="null"/> for none.</param>
/// <remarks>
/// Read from the exchange's record by <see cref="DetailModel.ChipOf"/>, never from a message's words (FR-010), so an agent
/// cannot make its message look finished by saying so.
/// </remarks>
public sealed record ExchangeChip(long Exchange, ChipKind Kind, string Word, string? Icon)
{
    /// <summary>The chip of a standing, which has the words (feature 084): this adds the icon.</summary>
    /// <param name="exchange">The exchange's number.</param>
    /// <param name="standing">How it stands.</param>
    /// <returns>The chip.</returns>
    /// <remarks>
    /// A request its agent took back has the neutral colour of settled, since nobody answered it, and the tick, since nothing is
    /// owed on it any more.
    /// </remarks>
    public static ExchangeChip Of(long exchange, ExchangeStanding standing) => standing.Kind switch
    {
        StandingKind.Open => new(exchange, ChipKind.Open, standing.Word, ChipIcons.Open),
        StandingKind.Done => new(exchange, ChipKind.Done, standing.Word, TodoIcons.Done),
        StandingKind.Blocked => new(exchange, ChipKind.Blocked, standing.Word, ChipIcons.Blocked),
        StandingKind.Closed => new(exchange, ChipKind.Closed, standing.Word, TodoIcons.Closed),
        _ => new(exchange, ChipKind.Settled, standing.Word, standing.Word == ExchangeStanding.Withdrawn ? TodoIcons.Done : ChipIcons.Settled),
    };

    /// <summary>The class the stylesheet colours the chip by.</summary>
    public string Css => Kind switch
    {
        ChipKind.Open => "open",
        ChipKind.Done => "done",
        ChipKind.Blocked => "blocked",
        ChipKind.Closed => "closed",
        ChipKind.Settled => "settled",
        _ => "unknown",
    };
}

/// <summary>The outlines a message's header draws, as SVG path data on Material's 960 unit grid whose top is -960.</summary>
/// <remarks>The ones the approved mockups used (exchange #361); the rest are shared with <see cref="TodoIcons"/>.</remarks>
public static class ChipIcons
{
    /// <summary>A clock: still open.</summary>
    public const string Open = "m612-292 56-56-148-148v-184h-80v216l172 172ZM480-80q-83 0-156-31.5T197-197q-54-54-85.5-127T80-480q0-83 31.5-156T197-763q54-54 127-85.5T480-880q83 0 156 31.5T763-763q54 54 85.5 127T880-480q0 83-31.5 156T763-197q-54 54-127 85.5T480-80Zm0-80q134 0 227-93t93-227q0-134-93-227t-227-93q-134 0-227 93t-93 227q0 134 93 227t227 93Z";

    /// <summary>A barred circle: finished blocked.</summary>
    public const string Blocked = "M480-80q-83 0-156-31.5T197-197q-54-54-85.5-127T80-480q0-83 31.5-156T197-763q54-54 127-85.5T480-880q83 0 156 31.5T763-763q54 54 85.5 127T880-480q0 83-31.5 156T763-197q-54 54-127 85.5T480-80Zm0-80q54 0 104-17.5t92-50.5L228-676q-33 42-50.5 92T160-480q0 134 93 227t227 93Zm252-124q33-42 50.5-92T800-480q0-134-93-227t-227-93q-54 0-104 17.5T284-732l448 448Z";

    /// <summary>An arrow on: settled in another exchange.</summary>
    public const string Settled = "M647-440H160v-80h487L423-744l57-56 320 320-320 320-57-56 224-224Z";

    /// <summary>A branch off: Spin off.</summary>
    public const string SpinOff = "M440-160v-304L240-664v104h-80v-240h240v80H296l224 224v336h-80Zm154-376-58-58 128-126H560v-80h240v240h-80v-104L594-536Z";

    /// <summary>Two arrows passing, on a 24 unit grid: Move, for a message's Move and the page's Move entries alike.</summary>
    public const string Move24 = "M6.99 11L3 15l3.99 4v-3H14v-2H6.99v-3zM21 9l-3.99-4v3H10v2h7.01v3L21 9z";
}
