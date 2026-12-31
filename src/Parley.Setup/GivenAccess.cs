using System.Buffers.Binary;
using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Parley.Setup;

/// <summary>One computer that was given access to this one's projects.</summary>
/// <param name="Computer">Its name.</param>
/// <param name="Since">The day it was given access, or null when the line does not say.</param>
/// <param name="Ports">The ports of Parley it may reach.</param>
public sealed record AccessGiven(string Computer, DateOnly? Since, IReadOnlyList<int> Ports);

/// <summary>The lines of an SSH file of keys that let another computer reach Parley here (feature 082).</summary>
/// <remarks>
/// <para>
/// <b>The key is for reaching Parley's ports.</b> <c>restrict</c> refuses a terminal and the forwarding of keys and
/// windows, and still lets a command run, so a fixed one takes its place. <c>permitopen</c> names each port. <c>permitlisten</c>
/// allows only port 1, which on Linux only an administrator may open: with no word on it the key could open any port here that leads back to
/// the other computer. No option here refuses a socket file that leads back; only the SSH server's <c>AllowStreamLocalForwarding</c> does.
/// </para>
/// <para>
/// <b>Only Parley's own lines are touched</b>, known by the mark at their end. The rest of the file is a person's, and comes back byte
/// for byte, whatever its encoding or line ends.
/// </para>
/// </remarks>
public static partial class GivenAccess
{
    /// <summary>The most ports one line names.</summary>
    public const int MostPorts = 100;

    /// <summary>What <c>ssh-keygen</c> is told, to make a key as Parley uses one. With <see cref="KeyType"/> and <see cref="KeyStart"/> the one place that says which.</summary>
    /// <remarks>P-384, because NIST disallows Ed25519 and P-256 after 2027, and the post-quantum types came with OpenSSH 10.6, which few computers have
    /// yet. <c>-o</c> has an OpenSSH before 7.8 write the form that <see cref="IsPair"/> reads, and a newer one always does.</remarks>
    public static IReadOnlyList<string> KeyOptions { get; } = ["-t", "ecdsa", "-b", "384", "-o"];

    private const string KeyType = "ecdsa-sha2-nistp384";
    private const string Mark = "parley:";

    // What each key begins with, as RFC 5656 writes it: the type, the curve, and a point of 97 bytes that is written out whole (4).
    private static readonly byte[] KeyStart = [0, 0, 0, 19, .. "ecdsa-sha2-nistp384"u8, 0, 0, 0, 8, .. "nistp384"u8, 0, 0, 0, 97, 4];

    // The start, and the two numbers of 48 bytes that say where the point is.
    private static readonly int KeyBytes = KeyStart.Length + 48 + 48;

    /// <summary>Whether text is the open half of a key as Parley makes one.</summary>
    /// <param name="text">What was sent, with or without a comment.</param>
    /// <param name="key">The type and the key, with nothing after them.</param>
    /// <returns>Whether it is. Anything else is refused whole, because it becomes a line that decides who may sign in.</returns>
    public static bool TryReadKey(string? text, out string key)
    {
        key = string.Empty;

        var line = text?.TrimEnd('\r', '\n') ?? string.Empty;

        if (line.Length > 1024 || line.AsSpan().ContainsAnyExceptInRange(' ', '~'))
        {
            return false;
        }

        var words = line.Split(' ');

        if (words.Length < 2 || words[0] != KeyType || !Base64.IsValid(words[1], out var length) || length != KeyBytes)
        {
            return false;
        }

        var bytes = Convert.FromBase64String(words[1]);

        // One key has one spelling, or the same key could stand in two lines.
        if (!bytes.AsSpan().StartsWith(KeyStart)
            || Convert.ToBase64String(bytes) != words[1])
        {
            return false;
        }

        key = $"{words[0]} {words[1]}";

        return true;
    }

    /// <summary>Whether two halves are of one key, as <c>ssh-keygen</c> writes them.</summary>
    /// <param name="closed">The half that is kept. It says its open half too, in the clear.</param>
    /// <param name="open">The open half.</param>
    /// <returns>Whether they are. Halves that do not fit would be given access and then be refused, each time.</returns>
    public static bool IsPair(string? closed, string? open)
    {
        if (closed is null || !TryReadKey(open, out var key))
        {
            return false;
        }

        var body = string.Concat(closed.Split('\n').Select(line => line.Trim()).Where(line => !line.StartsWith('-')));

        if (!Base64.IsValid(body))
        {
            return false;
        }

        var bytes = Convert.FromBase64String(body).AsSpan();
        var half = Convert.FromBase64String(key[(KeyType.Length + 1)..]);

        // After the open half stand the length of the rest and the rest, so one that was cut short does not end where it should.
        return bytes.StartsWith("openssh-key-v1\0"u8)
            && bytes.IndexOf(half) is >= 0 and var at
            && bytes[(at + half.Length)..] is { Length: >= 4 } rest
            && BinaryPrimitives.ReadUInt32BigEndian(rest) == rest.Length - 4;
    }

    /// <summary>Whether a name can stand for a computer here.</summary>
    /// <param name="name">The name.</param>
    /// <returns>Whether it is letters, digits, dots, hyphens and underscores, and does not begin with a hyphen or a dot.</returns>
    public static bool IsComputer(string? name) => name is not null && ComputerName().IsMatch(name);

    /// <summary>Gives a computer access to ports, or changes which it may reach.</summary>
    /// <param name="file">What the file holds.</param>
    /// <param name="key">The open half of its key, as <see cref="TryReadKey"/> gives it.</param>
    /// <param name="computer">Its name.</param>
    /// <param name="ports">Parley's ports here.</param>
    /// <param name="today">The day, for a computer that is new.</param>
    /// <returns>What the file should hold.</returns>
    /// <exception cref="ArgumentException">A value cannot be used.</exception>
    public static byte[] Give(byte[] file, string key, string computer, IReadOnlyCollection<int> ports, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(ports);

        if (!TryReadKey(key, out var open) || open != key)
        {
            throw new ArgumentException("That is not a key Parley makes.", nameof(key));
        }

        if (!IsComputer(computer))
        {
            throw new ArgumentException("That is not a computer's name.", nameof(computer));
        }

        if (ports.Count is 0 or > MostPorts || ports.Any(port => port is < 1 or > 65535))
        {
            throw new ArgumentException("Those are not ports.", nameof(ports));
        }

        var lines = Lines(file);
        var at = lines.FindIndex(line => Read(line) is not null && line.Contains($" {key} ", StringComparison.Ordinal));
        var since = (at < 0 ? null : Read(lines[at])!.Since) ?? today;
        var opens = string.Concat(ports.Distinct().Order().Select(port => string.Create(
            CultureInfo.InvariantCulture, $"permitopen=\"127.0.0.1:{port}\",")));
        var line = string.Create(
            CultureInfo.InvariantCulture,
            $"restrict,port-forwarding,{opens}permitlisten=\"127.0.0.1:1\",command=\"exit\" {key} {Mark}{computer} {since:yyyy-MM-dd}");
        var end = lines.FirstOrDefault(one => one.EndsWith('\n'))?.EndsWith("\r\n", StringComparison.Ordinal) == true ? "\r\n" : "\n";

        if (at >= 0)
        {
            lines[at] = line + end;
        }
        else
        {
            if (lines.Count > 0 && !lines[^1].EndsWith('\n'))
            {
                lines[^1] += end;
            }

            lines.Add(line + end);
        }

        return Bytes(lines);
    }

    /// <summary>The computers a file gives access to.</summary>
    /// <param name="file">What the file holds.</param>
    /// <returns>One for each of Parley's lines, in the file's order.</returns>
    public static IReadOnlyList<AccessGiven> List(byte[] file)
    {
        ArgumentNullException.ThrowIfNull(file);

        return [.. Lines(file).Select(Read).OfType<AccessGiven>()];
    }

    /// <summary>Takes a computer's access back.</summary>
    /// <param name="file">What the file holds.</param>
    /// <param name="computer">Its name, in any case.</param>
    /// <param name="taken">How many of its keys were there.</param>
    /// <returns>What the file should hold.</returns>
    public static byte[] Take(byte[] file, string computer, out int taken)
    {
        ArgumentNullException.ThrowIfNull(file);

        var lines = Lines(file);
        taken = lines.RemoveAll(line => string.Equals(Read(line)?.Computer, computer, StringComparison.OrdinalIgnoreCase));

        return Bytes(lines);
    }

    // Latin-1 gives every byte one character and back, so what is not Parley's is never changed by being read.
    private static List<string> Lines(byte[] file) => [.. LineOf().Matches(Encoding.Latin1.GetString(file)).Select(match => match.Value)];

    private static byte[] Bytes(List<string> lines) => Encoding.Latin1.GetBytes(string.Concat(lines));

    private static AccessGiven? Read(string line)
    {
        if (OwnLine().Match(line) is not { Success: true } own)
        {
            return null;
        }

        return new AccessGiven(
            own.Groups["computer"].Value,
            DateOnly.TryParseExact(own.Groups["since"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var since) ? since : null,
            [.. own.Groups["port"].Captures.Select(port => int.Parse(port.Value, CultureInfo.InvariantCulture))]);
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ComputerName();

    [GeneratedRegex(@"[^\n]*\n|[^\n]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex LineOf();

    // Of any type of key, so that access given with a type Parley no longer makes is still listed and taken back.
    [GeneratedRegex(
        """\Arestrict,port-forwarding,(?:permitopen="127\.0\.0\.1:(?<port>[0-9]{1,5})",)+permitlisten="127\.0\.0\.1:1",command="exit" [a-z0-9@.-]+ [A-Za-z0-9+/=]+ parley:(?<computer>[A-Za-z0-9_][A-Za-z0-9._-]{0,63})(?: (?<since>[0-9-]{10}))?\r?\n?\z""",
        RegexOptions.CultureInvariant)]
    private static partial Regex OwnLine();
}
