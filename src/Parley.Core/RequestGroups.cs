namespace Parley.Core;

/// <summary>What an exchange's group says about it: a Request to a role, or a Result's to-dos (SPEC.md §5.3, §5.5).</summary>
/// <remarks>
/// <para>
/// <b>Two things share the one column.</b> The members of a Request to a role carry its group and go together: counted
/// together, read together, moved whole (§5.0). The to-dos one Result handed the person carry <c>todo-&lt;N&gt;</c>
/// (<see cref="ResultTodos"/>) and are none of that: each is its own Request, answered and moved on its own.
/// </para>
/// <para>
/// Every reader that treats a group as binding exchanges together asks here, so a new reader cannot bind a Result's to-dos
/// by reading the column bare, which is how a single to-do once could not be moved alone (lens 1, round 2). The store's
/// SQL readers apply the same prefix test in the query.
/// </para>
/// </remarks>
public static class RequestGroups
{
    /// <summary>Whether a group binds a Request to a role, whose members go together.</summary>
    /// <param name="group">An exchange's group, or null.</param>
    /// <returns>True for a role's group; false for none and for a Result's to-dos.</returns>
    public static bool IsRole(string? group) =>
        !string.IsNullOrEmpty(group) && !group.StartsWith(ResultTodos.GroupPrefix, StringComparison.Ordinal);
}
