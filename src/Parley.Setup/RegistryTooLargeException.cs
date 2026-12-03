namespace Parley.Setup;

/// <summary>
/// A change to this machine's Agents registry refused because the file would be larger than every reader reads.
/// </summary>
/// <remarks>
/// <para>
/// <b>An <see cref="IOException"/>, so every writer's existing handling still reports it</b>, and its own type, so a caller
/// that means something particular by it can tell it from a disk that is full or a file another program holds. Accepting
/// an ownership line says "a shorter line fits" for this and only this (review, round 4, PR #122).
/// </para>
/// <para>
/// Thrown before anything is written, by <c>Enrolment.RefuseTooLarge</c>, which both of the registry's writers ask.
/// </para>
/// </remarks>
internal sealed class RegistryTooLargeException : IOException
{
    /// <summary>Makes one with no message.</summary>
    public RegistryTooLargeException()
    {
    }

    /// <summary>Makes one that says why.</summary>
    /// <param name="message">What would have happened, and that nothing was written.</param>
    public RegistryTooLargeException(string message)
        : base(message)
    {
    }

    /// <summary>Makes one that says why, and what caused it.</summary>
    /// <param name="message">What would have happened, and that nothing was written.</param>
    /// <param name="innerException">What caused it.</param>
    public RegistryTooLargeException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
