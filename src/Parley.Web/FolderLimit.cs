using System.Net;
using Parley.Client;
using Parley.Configuration;
using Parley.Setup;

namespace Parley.Web;

/// <summary>
/// The folder dialog's limit as it applies to one request: none for the person at this machine, the one in
/// <c>settings.json</c> for any other device.
/// </summary>
/// <param name="OnThisMachine">Whether the request came from a browser on this machine.</param>
/// <param name="Reach">How far another device may reach, as the settings say.</param>
/// <param name="Folders">The folders another device may browse and enrol inside (under "Not at all", only enrol), as the
/// settings say or, when they say none, the folder holding this machine's agents.</param>
/// <param name="FoldersDefaulted">Whether <paramref name="Folders"/> came from the agents rather than the settings.</param>
/// <remarks>
/// <para>
/// <b>Why another device is limited and this machine is not</b> (owner, exchange #119): the console has no sign-in, and the
/// person reaches it from a tablet through a name a forwarder such as Tailscale's <c>serve</c> hands to this loopback console
/// (<c>webUi.hosts</c>). Whoever else can reach that name sees what the dialog lists. At this machine the person can open
/// any folder anyway.
/// </para>
/// <para>
/// <b>The server is the guard.</b> The dialog hides what it may not open, and every path a request names is judged here
/// before the disk is asked about it: the folders listed, the places offered, a folder searched for repositories, and a
/// repository enrolled.
/// </para>
/// </remarks>
public sealed record FolderLimit(bool OnThisMachine, FolderReach Reach, IReadOnlyList<string> Folders, bool FoldersDefaulted)
{
    /// <summary>What is said when browsing is turned off for other devices.</summary>
    public const string TurnedOff =
        "Browsing folders from another device is turned off in Settings. Type one repository's whole path instead; it must be inside the folders allowed there.";

    /// <summary>What is said when a path is outside the folders another device may browse.</summary>
    /// <remarks>Names the computer: shown only on another device, where "this machine" reads as the phone in the person's
    /// hand (review, lens 3 run 3).</remarks>
    public static string Outside { get; } =
        $"That folder is outside the folders set in Settings for other devices. To allow it, change Settings on {Parley.Core.MachineName.Current} itself.";

    /// <summary>What is said when another device asks to enrol the folder holding this machine's agents itself.</summary>
    /// <remarks>Enrolled, it would move the default limit up a level, so only the computer may (see
    /// <see cref="EnrolRefusal"/>).</remarks>
    public static string AtTheDefault { get; } =
        $"From another device, a repository must be inside the folder holding your agents, not that folder itself. Enrol it on {Parley.Core.MachineName.Current} itself.";

    /// <summary>The headers a forwarder adds. A browser on this machine sends none of them.</summary>
    private static readonly string[] Forwarded =
        ["Forwarded", "X-Forwarded-For", "X-Forwarded-Host", "X-Forwarded-Proto", "X-Real-IP", "Tailscale-User-Login"];

    /// <summary>The host names a browser on this machine reaches a loopback console by.</summary>
    private static readonly string[] Loopback = ["localhost", "127.0.0.1", "[::1]"];

    /// <summary>Whether the folder dialog is limited for this request.</summary>
    public bool Limits => !OnThisMachine && Reach != FolderReach.Anywhere;

    /// <summary>The limit for one request.</summary>
    /// <param name="context">The request.</param>
    /// <param name="directory">The projects this console serves, whose root holds the settings.</param>
    /// <returns>The limit.</returns>
    public static FolderLimit For(HttpContext context, BrokerDirectory directory)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(directory);

        var browsing = directory.ManifestPath is { Length: > 0 } root
            ? ParleySettings.ReadFolderBrowsing(root)
            : FolderBrowsing.Default;

        var defaulted = browsing.Folders is null;
        var folders = browsing.Folders
            ?? (Repositories(directory) is { } repositories ? [repositories] : []);

        return new FolderLimit(FromThisMachine(context), browsing.Reach, folders, defaulted);
    }

    /// <summary>Whether a request came from a browser on this machine.</summary>
    /// <param name="context">The request.</param>
    /// <returns>True only for a loopback host name, from a loopback address, with no forwarder's header.</returns>
    /// <remarks>
    /// <para>
    /// <b>Narrow on purpose.</b> Each test alone is enough to say "another device": a listed name (<c>webUi.hosts</c>), the
    /// machine's own name, an address the console was told to bind, a connection from another address, or a header only a
    /// forwarder adds. An SSH tunnel's far end arrives as loopback with none of those, so it counts as this machine, which is
    /// what the person was told (exchange #119): it needs this machine's own sign-in to open.
    /// </para>
    /// <para>
    /// The Host header is read as sent, as the host check reads it, because <c>Request.Host</c> decodes an <c>xn--</c> label.
    /// A connection with no address is a test host's in-memory one; it is judged by the rest.
    /// </para>
    /// </remarks>
    public static bool FromThisMachine(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var host = new HostString(context.Request.Headers.Host.ToString()).Host;

        if (!Loopback.Contains(host, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        if (context.Connection.RemoteIpAddress is { } from && !IPAddress.IsLoopback(from))
        {
            return false;
        }

        return !Forwarded.Any(context.Request.Headers.ContainsKey);
    }

    /// <summary>Why a folder may not be listed or searched for this request, or null when it may.</summary>
    /// <param name="path">A whole path.</param>
    /// <returns>The sentence to show, or null.</returns>
    /// <remarks>Judged where the path really leads, every link followed, so a link inside an allowed folder to a folder
    /// outside it is outside.</remarks>
    public string? BrowseRefusal(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return !Limits ? null
            : Reach == FolderReach.Nowhere ? TurnedOff
            : Within(path) ? null
            : Outside;
    }

    /// <summary>Why one repository may not be enrolled for this request, or null when it may.</summary>
    /// <param name="path">A whole path.</param>
    /// <returns>The sentence to show, or null.</returns>
    /// <remarks>
    /// <para>
    /// <b>Held to the listed folders whether browsing is on or off</b> (review, lens 3 run 1 on 30c92fc5). Turning browsing
    /// off only hides Browse: the person types the path, and it must still be inside a listed folder. Otherwise "Not at
    /// all", which another device may choose because it is the narrowest, would let that device enrol a repository
    /// anywhere, which "Only inside these folders" refuses.
    /// </para>
    /// <para>
    /// <b>Not the default folder itself</b> (review, lens 2 run 3 on 2543d788). While no folder is saved, the folder holding
    /// this machine's agents is the limit, so an agent enrolled at that folder would move it up to the folder above, and
    /// again from there: another device widening the limit. Inside it, never at it.
    /// </para>
    /// </remarks>
    public string? EnrolRefusal(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (!Limits)
        {
            return null;
        }

        if (!Within(path))
        {
            return Outside;
        }

        return FoldersDefaulted && Leads(path) is { } here && Folders.Select(Leads).Any(top => ParleySettings.PathComparer.Equals(top, here))
            ? AtTheDefault
            : null;
    }

    /// <summary>Whether a path is an allowed folder that no other allowed folder holds, so the dialog goes no higher.</summary>
    /// <param name="path">A whole path.</param>
    /// <returns>True when limited to inside the folders and the path is such a folder.</returns>
    public bool IsTop(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (!Limits || Reach != FolderReach.Inside)
        {
            return false;
        }

        if (Leads(path) is not { } here)
        {
            return false;
        }

        var tops = Folders.Select(Leads).OfType<string>().ToList();

        // An allowed folder inside another allowed one is not a top: Up from it goes to the folder holding it, which this
        // device may open too (review, lens 1 run 1).
        return tops.Any(top => ParleySettings.PathComparer.Equals(top, here))
            && !tops.Any(top => !ParleySettings.PathComparer.Equals(top, here) && Contains(top, here));
    }

    /// <summary>Whether a folder is one of the allowed folders or inside one, whoever is asking.</summary>
    /// <param name="path">A whole path.</param>
    /// <returns>True when it is, judged where each really leads.</returns>
    /// <remarks>For Settings, which lets another device list only folders already allowed.</remarks>
    public bool Holds(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return Within(path);
    }

    /// <summary>Whether a path is an allowed folder or inside one, judged where each really leads.</summary>
    private bool Within(string path)
    {
        if (Leads(path) is not { } here)
        {
            return false;
        }

        return Folders.Select(Leads).OfType<string>().Any(top => ParleySettings.PathComparer.Equals(here, top) || Contains(top, here));
    }

    /// <summary>Whether one resolved folder is strictly inside another, by its text.</summary>
    /// <param name="top">The outer folder, as <see cref="Leads"/> gives it.</param>
    /// <param name="here">The inner path, as <see cref="Leads"/> gives it.</param>
    /// <returns>True when <paramref name="here"/> lies below <paramref name="top"/>.</returns>
    private static bool Contains(string top, string here)
    {
        var withSeparator = top.EndsWith(Path.DirectorySeparatorChar) ? top : top + Path.DirectorySeparatorChar;

        return here.StartsWith(withSeparator, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    /// <summary>Where a path really leads, as one kind of path, or null when it cannot be told.</summary>
    /// <remarks>
    /// A path that leads off this machine, or one whose links cannot be read, is never within anything. A path past what is
    /// there keeps its missing parts as written, which <see cref="LocalOpen.Reach"/> resolves no further.
    /// </remarks>
    private static string? Leads(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path))
            {
                return null;
            }

            var full = Path.GetFullPath(path);

            if (LocalOpen.Reach(full, out var reached) == LocalOpenStatus.OffThisMachine)
            {
                return null;
            }

            var kept = Path.TrimEndingDirectorySeparator(Path.GetFullPath(reached));

            return kept.Length > 0 && kept[^1] == ':' ? kept + Path.DirectorySeparatorChar : kept;
        }
        catch (Exception unusable) when (unusable is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The deepest folder holding every agent's folder in this machine's Agents registry.</summary>
    /// <param name="directory">The projects this console serves.</param>
    /// <returns>The folder, or null when there is no registry, no agent, or the one folder they share is a root.</returns>
    public static string? Repositories(BrokerDirectory directory)
    {
        ArgumentNullException.ThrowIfNull(directory);

        var registered = WebCatalogue.Path(directory) is { } registry ? EnrollCommand.Registered(registry) : [];

        // Each taken where it really leads first: the parent is worked out from text, so a hand-written `src\..\..` would
        // otherwise become a drive's root once resolved (review, lens 2 run 1), and one repository written through a link
        // such as `My Documents` and another written plainly would share only the profile, which as a limit is all of it
        // (review, lens 2 run 2). A path that cannot be told reads as empty, and CommonParent gives up on it.
        return CommonParent(registered
            .Where(agent => agent.Row is not null)
            .Select(agent => Leads(OneKindOfSlash(agent.Row!.Workspace)) ?? string.Empty));
    }

    /// <summary>A path with this machine's own separator throughout.</summary>
    /// <param name="path">A path.</param>
    /// <returns>The path with one kind of separator.</returns>
    /// <remarks>A registry written by hand, or on another platform's habits, may mix the two, and a list mixing them reads as
    /// two kinds of path.</remarks>
    public static string OneKindOfSlash(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
    }

    /// <summary>The deepest folder that holds every one of these folders, worked out from their text alone.</summary>
    /// <param name="folders">Absolute folders.</param>
    /// <returns>The folder, or null when there are none, one is not absolute, they share no folder, or the one they share
    /// is a root.</returns>
    /// <remarks>Text only, so nothing here asks the disk, or another machine, about any of them.</remarks>
    public static string? CommonParent(IEnumerable<string> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var separator = Path.DirectorySeparatorChar;
        List<string>? shared = null;

        foreach (var folder in folders)
        {
            // Fully qualified, not merely rooted: `\src\a` and `C:src\a` are rooted, and a place made of either would resolve
            // against whatever drive or folder the console happens to be in.
            if (!Path.IsPathFullyQualified(folder))
            {
                return null;
            }

            var above = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder));

            if (string.IsNullOrEmpty(above))
            {
                return null;
            }

            var parts = above.Split(separator);

            if (shared is null)
            {
                shared = [.. parts];

                continue;
            }

            var same = 0;

            while (same < shared.Count && same < parts.Length && string.Equals(shared[same], parts[same], comparison))
            {
                same++;
            }

            shared.RemoveRange(same, shared.Count - same);
        }

        if (shared is null || shared.All(part => part.Length == 0))
        {
            return null;
        }

        var joined = string.Join(separator, shared);

        // "C:" alone names the drive's current folder rather than its root.
        if (joined.EndsWith(':'))
        {
            joined += separator;
        }

        return string.Equals(Path.GetPathRoot(joined), joined, comparison) ? null : joined;
    }
}
