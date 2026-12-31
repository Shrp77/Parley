using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Parley.Configuration;
using Parley.Core;

namespace Parley.Setup;

/// <summary>A project on another computer, and where this one reaches it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="There">Its broker's port on the other computer.</param>
/// <param name="Here">The port of this computer that leads there.</param>
public sealed record ConnectedProject(string Name, int There, int Here)
{
    /// <summary>The address by which an agent here reaches it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Address => $"http://{IPAddress.Loopback}:{Here}";
}

/// <summary>A computer whose projects this one reaches over SSH.</summary>
/// <param name="Computer">What it calls itself.</param>
/// <param name="Address">The name or number it is found by on the network.</param>
/// <param name="Account">The account there.</param>
/// <param name="Projects">Its projects.</param>
public sealed record Connection(string Computer, string Address, string Account, IReadOnlyList<ConnectedProject> Projects)
{
    /// <summary>The projects whose ports here are opened.</summary>
    /// <remarks>A port there leads to one project. Those that computer has now stand first, and one that is away may have had the port of one that was
    /// made there since: it keeps its port here, which leads nowhere until it is back.</remarks>
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<ConnectedProject> Opened => Projects.DistinctBy(project => project.There);
}

/// <summary>The computers this one connects to: <c>connections.json</c>, beside its Agents registry (feature 082).</summary>
/// <remarks>
/// <b>Every value is checked again as it is read</b>, though Parley wrote it, because each becomes an argument of a program that runs with
/// nobody watching. It holds no password and no key, only where the key's file is found by its name.
/// </remarks>
public static partial class Connections
{
    /// <summary>The file's name.</summary>
    public const string FileName = "connections.json";

    /// <summary>The most computers it may name.</summary>
    internal const int Most = 100;

    private static readonly JsonSerializerOptions Shape = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    /// <summary>The file for a machine's Agents registry.</summary>
    /// <param name="registry">The registry.</param>
    /// <returns>Its path.</returns>
    public static string Beside(string registry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(registry);

        return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(registry))!, FileName);
    }

    /// <summary>The ports of this machine at which its agents are told to find a project, with that project.</summary>
    /// <param name="registry">The registry.</param>
    /// <returns>Each, or none when the registry cannot be read. Whatever answers at one gets those agents, so another project must not be given it.</returns>
    public static IReadOnlyList<(string Project, int Port)> PortsToldOf(string registry) =>
        NodeCatalogue.TryReadFrom(registry, out var catalogue, out _)
            ?
            [
                .. from project in catalogue.Included
                   from address in project.Value.Addresses
                   let at = Uri.TryCreate(address, UriKind.Absolute, out var read) ? read : null
                   where at is { IsLoopback: true }
                   select (project.Key, at.Port),
            ]
            : [];

    /// <summary>The computer that a connection leads to from an address here.</summary>
    /// <param name="registry">This machine's Agents registry, beside which the connections are.</param>
    /// <param name="address">The address.</param>
    /// <returns>Its name, or null when no connection has that address.</returns>
    public static string? ComputerAt(string registry, string address) =>
        TryRead(Beside(registry), out var connections, out _)
            ? connections.FirstOrDefault(one => one.Projects.Any(project => project.Address == address))?.Computer
            : null;

    /// <summary>The file of the key that signs in to one computer, and to no other.</summary>
    /// <param name="file">The file of connections.</param>
    /// <param name="address">The computer's address.</param>
    /// <returns>Its path. The open half is beside it, with <c>.pub</c> after its name.</returns>
    /// <remarks>
    /// Named by a hash and not by the address: <c>acme.pub</c> is an address too, and its key would be where the open half of <c>acme</c>'s
    /// goes, which is sent. Windows also takes a name with a dot at its end for the one without.
    /// </remarks>
    public static string KeyOf(string file, string address)
    {
        ArgumentNullException.ThrowIfNull(address);

        return IsAddress(address)
            ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, "keys", "to-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(address.ToLowerInvariant()))))
            : throw new ArgumentException("That is not a computer's address.", nameof(address));
    }

    /// <summary>Reads what a person typed: an account, <c>@</c>, and a computer.</summary>
    /// <param name="typed">What was typed.</param>
    /// <param name="account">The account, with the domain before it if there is one.</param>
    /// <param name="address">The computer.</param>
    /// <returns>Whether both are plain names. SSH would take one that begins with a hyphen for an option.</returns>
    public static bool TryReadTarget(string? typed, out string account, out string address)
    {
        // The last one: a Microsoft account has an @ of its own.
        var at = typed?.LastIndexOf('@') ?? -1;
        (account, address) = at < 0 ? (string.Empty, string.Empty) : (typed![..at], typed[(at + 1)..]);

        return IsAccount(account) && IsAddress(address);
    }

    /// <summary>Reads the file.</summary>
    /// <param name="file">Where it is.</param>
    /// <param name="connections">What it holds, empty when it is not there or cannot be used.</param>
    /// <param name="problem">Why it cannot be used, or null.</param>
    /// <returns>Whether it could be read. One that is not there could.</returns>
    public static bool TryRead(string file, out IReadOnlyList<Connection> connections, out string? problem)
    {
        (connections, problem) = ([], null);

        try
        {
            if (!File.Exists(file))
            {
                return true;
            }

            var held = StrictJson.Parse(StrictJson.ReadFile(file)).Deserialize<List<Connection>>(Shape);

            if (held is null || !IsWhole(held))
            {
                problem = $"{file} does not say what Parley writes there. Delete it and connect again.";

                return false;
            }

            connections = held;

            return true;
        }
        catch (Exception unread) when (unread is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            problem = $"{file} cannot be read: {unread.Message.TrimEnd('.')}.{(unread is JsonException ? " Delete it and connect again." : string.Empty)}";

            return false;
        }
    }

    /// <summary>Changes the file, with nobody else of Parley's changing it meanwhile.</summary>
    /// <param name="file">Where it is.</param>
    /// <param name="change">Gives what it should hold for what it holds.</param>
    /// <param name="cancellationToken">Ends the wait for the lock.</param>
    /// <param name="then">What goes with it, done once the file holds it and before anybody else may change it: the deletion of a key.</param>
    /// <returns>A task that completes once the file holds it.</returns>
    /// <exception cref="IOException">It cannot be written, or what is there cannot be read and so is not written over.</exception>
    public static async Task ChangeAsync(
        string file, Func<IReadOnlyList<Connection>, IReadOnlyList<Connection>> change, CancellationToken cancellationToken,
        Action<IReadOnlyList<Connection>>? then = null)
    {
        ArgumentNullException.ThrowIfNull(change);

        using var held = await HoldAsync(file, cancellationToken).ConfigureAwait(false);

        if (!TryRead(file, out var before, out var problem))
        {
            throw new IOException(problem);
        }

        var after = change(before);

        // What could not be read again would take every connection with it.
        if (!IsWhole(after))
        {
            throw new IOException($"{file} cannot hold that: it names at most {Most} computers, each once, and each port once.");
        }

        var pending = $"{file}.{Guid.NewGuid():N}.parley";

        try
        {
            await File.WriteAllTextAsync(pending, JsonSerializer.Serialize(after, Shape), cancellationToken).ConfigureAwait(false);

            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(pending, file, overwrite: true);

                    break;
                }
                catch (Exception busy) when (attempt < 20 && busy is IOException or UnauthorizedAccessException)
                {
                    // Windows refuses it while the node reads the file, which takes a moment.
                    await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            File.Delete(pending);
        }

        then?.Invoke(after);
    }

    /// <summary>Holds the file and the keys beside it, which only one of Parley's programs may change at a time.</summary>
    /// <param name="file">The file of connections.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>The lock, until it is let go.</returns>
    /// <exception cref="IOException">Somebody else held it all the time it was waited for.</exception>
    public static Task<FileStream> HoldAsync(string file, CancellationToken cancellationToken)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);

        return KeysFile.HoldAsync(file + ".lock", cancellationToken);
    }

    /// <summary>Whether a port of this computer can be opened now.</summary>
    /// <param name="port">The port.</param>
    /// <returns>Whether nothing listens on it.</returns>
    public static bool IsFree(int port)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            listener.Start();

            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>Whether a program listens on a port of this computer.</summary>
    /// <param name="port">The port.</param>
    /// <returns>Whether one does. The system is asked, so the port is never taken for a moment from whoever is about to open it.</returns>
    public static bool IsListening(int port) =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(at => at.Port == port
            && (IPAddress.IsLoopback(at.Address) || at.Address.Equals(IPAddress.Any) || at.Address.Equals(IPAddress.IPv6Any)));

    /// <summary>Whether the system keeps a port for itself, so that no program can open it though none listens there. Windows does so with blocks of them.</summary>
    /// <param name="port">The port.</param>
    /// <returns>Whether it does.</returns>
    public static bool IsReserved(int port)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            listener.Start();

            return false;
        }
        catch (SocketException refused)
        {
            // A port that is only in use is refused with another word, or something listens on it.
            return refused.SocketErrorCode == SocketError.AccessDenied && !IsListening(port);
        }
    }

    /// <summary>A port of this computer that nothing uses.</summary>
    /// <param name="taken">Ports that are spoken for though nothing listens on them now.</param>
    /// <returns>The port.</returns>
    public static int FreePort(IReadOnlySet<int> taken)
    {
        ArgumentNullException.ThrowIfNull(taken);

        while (true)
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;

            if (!taken.Contains(port))
            {
                return port;
            }
        }
    }

    /// <summary>Whether a project answers at an address.</summary>
    /// <param name="address">The address.</param>
    /// <param name="project">The project.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>Why it does not, or null. A broker that serves another project does not.</returns>
    public static Task<string?> UnreachableAsync(string address, string project, CancellationToken cancellationToken) =>
        Registering.UnreachableAsync(address, project, cancellationToken, confirm: true);

    /// <summary>Whether a port is one of those Parley gives its own projects.</summary>
    /// <param name="port">The number.</param>
    /// <returns>Whether it is. Any other may be one that a person or a program of this computer knows as something else.</returns>
    public static bool IsOfParley(int port) => port is >= PortLedger.BandFirst and <= PortLedger.BandLast;

    /// <summary>Whether a number is one a broker of Parley may listen on.</summary>
    /// <param name="port">The number.</param>
    /// <returns>Whether it is a port no system keeps for itself.</returns>
    public static bool IsPort(int port) => port is >= 1024 and <= 65535;

    // Windows has accounts with a space or an accented letter in them. A space stands only before a letter, a digit or an underscore, never before a hyphen.
    private static bool IsAccount(string? account) => account is not null && AccountName().IsMatch(account);

    private static bool IsAddress(string? address) => address is not null && ComputerAddress().IsMatch(address);

    private static bool IsWhole(IReadOnlyList<Connection> all) => all.Count <= Most && all.All(Usable)
        && all.DistinctBy(one => one.Address, StringComparer.OrdinalIgnoreCase).Count() == all.Count
        && all.SelectMany(one => one.Projects).DistinctBy(project => project.Here).Count() == all.Sum(one => one.Projects.Count);

    private static bool Usable(Connection? one) => one is { Projects: { Count: <= GivenAccess.MostPorts } projects }
        && GivenAccess.IsComputer(one.Computer) && IsAddress(one.Address) && IsAccount(one.Account)
        && projects.All(project => project is not null && ProjectName.IsValid(project.Name) && IsPort(project.There) && IsPort(project.Here))
        && projects.DistinctBy(project => project.Name, StringComparer.Ordinal).Count() == projects.Count;

    [GeneratedRegex(@"\A(?:[A-Za-z0-9_][A-Za-z0-9._-]{0,63}\\)?[\p{L}\p{Nd}_](?:[\p{L}\p{M}\p{Nd}._+@-]| (?=[\p{L}\p{Nd}_])){0,103}\z", RegexOptions.CultureInvariant)]
    private static partial Regex AccountName();

    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9._-]{0,239}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ComputerAddress();
}
