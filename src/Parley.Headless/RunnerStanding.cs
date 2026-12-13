using Parley.Core;

namespace Parley.Headless;

/// <summary>Whether an agent's runner can take turns, as it last showed (SPEC.md §11.6).</summary>
/// <param name="Problem">What stops it, or null once it has answered, which is the one proof that nothing does.</param>
/// <param name="Sequence">When the node read it, from <see cref="BackgroundSnapshot.NextSequence"/>: a later reading is
/// higher, whichever process it is of.</param>
/// <remarks>
/// <b>The process's, not a turn's.</b> One checkout is one process in every project that enrols it, so every one of them is
/// told, as they are of its background work: told only to the project whose wake met it, the fix would never reach another
/// project that had met it too. And it is told as soon as the runner answers, not when the turn ends, which can be twenty
/// minutes later.
/// </remarks>
public sealed record RunnerStanding(RunnerProblem? Problem, long Sequence);
