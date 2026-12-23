using Parley.Core;

namespace Parley.Setup;

/// <summary>
/// What a person is told before any repository is enrolled.
/// </summary>
/// <remarks>
/// <para>
/// <b>Said before anything is configured, and it names the count.</b> "Some repositories"
/// is a sentence somebody agrees to without weighing; a number is one they can. And what is being
/// agreed to is not filing: enrolling catalogues each repository, so a peer's request can start it
/// with nobody watching, which spends whatever that agent costs to run.
/// </para>
/// <para>
/// <b>One sentence, every surface.</b> The same act states its consequence wherever it is done, and
/// two spellings of a consent notice would drift.
/// </para>
/// <para>
/// Public because <c>Parley.Terminal</c> reads it, which is the same reason this whole project is
/// public to the two tools and no further.
/// </para>
/// </remarks>
public static class EnrolmentConsent
{
    /// <summary>What enrolling these repositories will do, in one paragraph.</summary>
    /// <param name="count">How many are about to be enrolled.</param>
    /// <param name="project">The project they become agents of, or null when none is named.</param>
    /// <returns>The sentence to put in front of somebody before anything is written.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative.</exception>
    public static string Says(int count, ProjectName? project)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        var of = project is { } named ? $" of {named.Value}" : string.Empty;

        // Plain interpolation, not `string.Create`: a concatenated interpolated string is not an
        // interpolated-string handler, so passing one to `string.Create` is CS1620.
        // With no project, nothing is started (review, round 20, PR #122): an agent registers in a project, so it runs
        // once when one includes it, and promising processes now was a count of nothing.
        var starts = project is null
            ? "No project was named, so nothing is started now; one that is in no project yet is started once, so that it "
              + "registers itself, when a project includes it."
            : $"Each is then started once so that it registers itself, so expect {count} processes.";

        return $"{count} repositories will be configured as agents{of}. This writes into each one, "
            + "and catalogues it so that a peer's request can start it with nobody watching — which "
            + "spends whatever that agent costs to run. " + starts;
    }
}
