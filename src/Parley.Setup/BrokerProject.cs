using Parley.Configuration;
using Parley.Core;

namespace Parley.Setup;

/// <summary>Which project a broker is, as a surface on a machine that reaches it by address can tell (SPEC.md §4.1.2).</summary>
/// <remarks>
/// <para>
/// <b>Read from the person's seat, because the protocol has no concept of a project</b> (§4.1). Every project's registry
/// holds <c>human-user@&lt;project&gt;</c>, and a client comparing that name with the one it was given sends the broker
/// nothing new and asks it to decide nothing.
/// </para>
/// <para>
/// <b>Why a surface needs it.</b> A machine with no project of its own shows a broker it was given by address as a window
/// (<see cref="ProjectManifest.WindowName"/>), and an agent there is included under the project's real name, confirmed
/// against that broker when it was added (FR-016). A write for that agent, such as an accepted ownership line, must find
/// the inclusion by the real name, never by the window's.
/// </para>
/// </remarks>
public static class BrokerProject
{
    /// <summary>The project a registry belongs to, from its person's seat.</summary>
    /// <param name="names">Every name in the registry.</param>
    /// <returns>The project, or null when no seat says.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="names"/> is null.</exception>
    public static string? FromSeat(IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);

        var seat = names.FirstOrDefault(name => name.StartsWith(PersonSeat.Role + "@", StringComparison.Ordinal));

        return seat is not null && ProjectName.TryCreate(seat[(PersonSeat.Role.Length + 1)..], out var project)
            ? project.Value
            : null;
    }

    /// <summary>The project name a write should use for what a surface has open.</summary>
    /// <param name="shown">What the surface calls it.</param>
    /// <param name="names">Every name in that broker's registry, asked for only when needed.</param>
    /// <returns>
    /// The project. A window onto a broker is no project's name, so its own registry says, and the write then finds that
    /// project's inclusion or none: never another project's because it happened to be the one with an address. A window
    /// whose broker has no seat keeps the window's name, which no inclusion holds, so the write refuses.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="names"/> is null.</exception>
    public static async Task<string?> ForWritingAsync(string? shown, Func<Task<IEnumerable<string>>> names)
    {
        ArgumentNullException.ThrowIfNull(names);

        return string.Equals(shown, ProjectManifest.WindowName, StringComparison.Ordinal)
            ? FromSeat(await names().ConfigureAwait(false)) ?? shown
            : shown;
    }
}
