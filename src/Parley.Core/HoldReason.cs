namespace Parley.Core;

/// <summary>Why nothing may start an agent (SPEC.md §14).</summary>
public enum HoldReason
{
    /// <summary>A person stopped it. It lasts until they start it, and through every start of the broker.</summary>
    Person,

    /// <summary>The safe restart of the broker holds it, so that nothing new begins meanwhile. It ends at the broker's next start.</summary>
    Restart,

    /// <summary>Its repository is being moved. It ends with the move.</summary>
    Move,
}
