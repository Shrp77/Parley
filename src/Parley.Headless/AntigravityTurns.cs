namespace Parley.Headless;

/// <summary>Turns the totals Antigravity reports for a whole session into what each turn did.</summary>
/// <remarks>
/// <para>
/// Every <c>result</c> carries the session's <c>num_turns</c> and <c>denied_actions</c> so far. Read as the turn's own, one
/// refused tool call made every later turn read as refused, and the agent as stopped for want of permission.
/// </para>
/// <para>
/// <b>A refusal is counted from its own step</b> (<see cref="ResidentAgent.RunnerEvent.RefusedStep"/>): each refused call
/// writes one, in the turn it happened in. An entry of <c>denied_actions</c> says only the kind of action, and nothing says
/// whether a second refusal of one kind adds another, so what that list grew by is used only when it says more: the step is
/// known by the runner's words, and a version that changes them must not hide a refusal.
/// </para>
/// <para>
/// <b>What was refused is named from the list where it grew by them all</b>, because its word is the one a person writes in
/// a rule (<c>command</c>, <c>mcp</c>); else by the tool each step names.
/// </para>
/// <para>One belongs to one process: a new one starts a new session. Used on the output pump alone.</para>
/// </remarks>
internal sealed class AntigravityTurns
{
    private readonly SortedDictionary<int, string?> _refused = [];
    private int _turns;
    private int _denied;

    /// <summary>Takes one event in the order it was written.</summary>
    /// <param name="evt">The event as read.</param>
    /// <returns>The same event; a result says what its own turn did.</returns>
    public ResidentAgent.RunnerEvent OfItsTurn(ResidentAgent.RunnerEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);

        // By its number, since a step may be written more than once.
        if (evt.RefusedStep is { } step)
        {
            _refused[step] = evt.Refused is [var tool] ? tool : null;
        }

        if (evt.Type != "result")
        {
            return evt;
        }

        var grew = Added(ref _denied, evt.PermissionDenials);

        // The list is the session's in the order it was refused, so this turn's are its last.
        string?[] refused = grew >= _refused.Count ? [.. (evt.Refused ?? []).TakeLast(grew)] : [.. _refused.Values];

        _refused.Clear();

        return evt with
        {
            ModelTurns = Added(ref _turns, evt.ModelTurns),
            PermissionDenials = refused.Length,
            Refused = refused,
        };
    }

    // A total that is not there reads as 0 and says nothing. One that fell began again, so all of it is new.
    private static int Added(ref int before, int total)
    {
        if (total <= 0)
        {
            return 0;
        }

        var added = total >= before ? total - before : total;

        before = total;

        return added;
    }
}
