namespace Parley.Client.Rendering;

/// <summary>What freezing and unfreezing an agent cost, in the words both surfaces use (SPEC.md §14).</summary>
/// <remarks>
/// One place, as <see cref="StoppingWords"/> is, so the web console, the terminal and the graph cannot describe the same act in
/// different words.
/// </remarks>
public static class FreezingWords
{
    /// <summary>Says what freezing an agent does before a person agrees to it.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <param name="leftRunning">Whether its process was left running by a node that is gone, which a freeze does not end.</param>
    /// <param name="openOutside">Whether it is open in an editor Parley did not start, which a freeze does not end.</param>
    /// <returns>The sentences.</returns>
    /// <remarks>
    /// The first sentence follows what holds the process: a freeze asks a node to stop only a process a node holds, so the person
    /// is not promised a stop that the broker's own answer then contradicts (review, lens 3 run B on 6257cf80).
    /// </remarks>
    public static string Freezing(string agent, bool leftRunning = false, bool openOutside = false) =>
        (leftRunning
            ? $"'{agent}' is a process a node that is gone left running, so freezing does not end it; end it with Kill. Then no new work will start it. "
            : openOutside
                ? $"'{agent}' is open in an editor Parley did not start, so its session stays until whoever opened it closes it. No new work will start it again. "
                : $"'{agent}' will be stopped once its current turn ends, and then no new work will start it. ")
        + "What it owes stays open and waits. Anything it started in the background ends with its process. "
        + "It stays frozen when the broker starts again, until you unfreeze or start it.";

    /// <summary>Says what unfreezing an agent does before a person agrees to it.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <returns>The sentences.</returns>
    public static string Unfreezing(string agent) =>
        $"'{agent}' is started now, and what waited for it reaches it.";

    /// <summary>Says what freezing every agent in a project does.</summary>
    /// <param name="project">The project.</param>
    /// <returns>The sentences.</returns>
    public static string FreezingAll(string project) =>
        $"Every agent in '{project}' that is not frozen will be frozen, each as freezing one is: one a node holds is stopped once its "
        + "turn ends; one a node that is gone left running keeps running until you end it with Kill; one open in an editor stays "
        + "open until whoever opened it closes it; one whose node is not joined runs until a node returns to stop it. None is started again until unfrozen. Each is frozen in every project that "
        + "serves it, so this may stop work for other projects too. What they owe stays open. Where a move of its repository holds one, it is left as it is.";

    /// <summary>Says what unfreezing every frozen agent in a project does.</summary>
    /// <param name="project">The project.</param>
    /// <returns>The sentences.</returns>
    public static string UnfreezingAll(string project) =>
        $"Every frozen agent in '{project}' is started now. "
        + "Each is unfrozen in every project that serves it, because one process serves them all, so work for other projects may "
        + "start it too. One whose repository is being moved is left as it is.";
}
