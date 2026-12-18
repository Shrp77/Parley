using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Parley.Configuration;

namespace Parley.Cli;

/// <summary>One file at the top of a repository, as its current commit holds it, read without running git.</summary>
/// <remarks>
/// <para>
/// <b>Git is not asked, because the agent writes the folder git would read.</b> Git opens what it finds there by path, and a link
/// put in at any moment leads it to a share, where looking offers this account's sign-in to whoever runs it. Checking first
/// leaves a moment to win (review, PR #155). Every file here is opened by <see cref="LocalOpen"/>, which holds each part of the
/// path as it goes, so there is no such moment.
/// </para>
/// <para>
/// It reads what an ordinary repository holds: loose objects, and packs by their version 2 index, deltas included. Anything
/// else (borrowed objects, another object format, a ref store of another kind, a linked worktree) reads as not known.
/// No hash is checked: the folder's owner could commit whatever they liked, and only a note comes of it.
/// </para>
/// </remarks>
internal sealed class CommittedFile
{
    /// <summary>The most of one object read, and of one delta: far past any <c>.mcp.json</c>, or the folder listing beside it.</summary>
    private const int Most = 4 * 1024 * 1024;

    /// <summary>The longest chain of deltas followed: git makes none past 4,095.</summary>
    private const int Deepest = 4096;

    private const int IdBytes = 20;

    private readonly string _objects;
    private readonly CancellationToken _cancellation;
    private IReadOnlyList<string>? _packs;

    private CommittedFile(string objects, CancellationToken cancellation)
    {
        _objects = objects;
        _cancellation = cancellation;
    }

    private enum Kind
    {
        Commit = 1,
        Tree = 2,
        Blob = 3,
        Tag = 4,
    }

    /// <summary>Reads a file as the checkout's current commit holds it.</summary>
    /// <param name="folder">The checkout.</param>
    /// <param name="name">The file, in the checkout's own folder.</param>
    /// <param name="cancellation">Stops the read.</param>
    /// <returns>Its text, or null when the commit holds none or that could not be told.</returns>
    /// <exception cref="OperationCanceledException">It was stopped.</exception>
    public static string? Read(string folder, string name, CancellationToken cancellation)
    {
        var git = Path.Combine(folder, ".git");

        try
        {
            return LocalOpen.Folder(git) == LocalOpenStatus.Opened && Head(git) is { } commit
                ? ReadAt(git, commit, name, cancellation)
                : null;
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Reads a file as one commit holds it.</summary>
    /// <param name="git">The repository's <c>.git</c> folder.</param>
    /// <param name="commit">The commit, in hexadecimal.</param>
    /// <param name="name">The file, at the top of the repository.</param>
    /// <param name="cancellation">Stops the read.</param>
    /// <returns>Its text, or null when the commit does not hold it.</returns>
    /// <exception cref="InvalidDataException">An object is not what git writes.</exception>
    internal static string? ReadAt(string git, string commit, string name, CancellationToken cancellation)
    {
        var from = new CommittedFile(Path.Combine(git, "objects"), cancellation);

        return from.Object(Convert.FromHexString(commit)) is (Kind.Commit, { } said)
            && said.AsSpan().StartsWith("tree "u8) && said.Length > 45
            && Id(Encoding.ASCII.GetString(said, 5, 40)) is { } tree
            && from.Object(Convert.FromHexString(tree)) is (Kind.Tree, { } listing)
            && Entry(listing, Encoding.UTF8.GetBytes(name)) is { } file
            && from.Object(file) is (Kind.Blob, { } bytes)
            ? Encoding.UTF8.GetString(bytes)
            : null;
    }

    /// <summary>The commit a checkout is on, or null when there is none or that could not be told here.</summary>
    private static string? Head(string git)
    {
        if (Text(Path.Combine(git, "HEAD")) is not { } head)
        {
            return null;
        }

        if (!head.StartsWith("ref: ", StringComparison.Ordinal))
        {
            return Id(head);
        }

        // A branch's name becomes a path, so one that is not plainly inside refs/heads is not looked for.
        var branch = head["ref: ".Length..].Trim();

        if (!branch.StartsWith("refs/heads/", StringComparison.Ordinal)
            || branch.Any(c => char.IsControl(c) || c is '\\' or ':')
            || branch.Split('/').Any(part => part.Length == 0 || part[0] == '.'))
        {
            return null;
        }

        if (Text(Path.Combine(git, branch)) is { } loose)
        {
            return Id(loose);
        }

        return Text(Path.Combine(git, "packed-refs"))?
            .Split('\n')
            .Select(line => line.TrimEnd('\r'))
            .Where(line => line.Length == 41 + branch.Length && line.EndsWith(" " + branch, StringComparison.Ordinal))
            .Select(line => Id(line[..40]))
            .FirstOrDefault();
    }

    private static string? Text(string path) => LocalOpen.ReadText(path, json: true).Text;

    private static string? Id(string text) =>
        text.Trim() is { Length: IdBytes * 2 } id && id.All(char.IsAsciiHexDigit) ? id : null;

    /// <summary>An ordinary file's object in a folder listing: <c>mode name\0</c> and twenty bytes, entry after entry.</summary>
    private static byte[]? Entry(ReadOnlySpan<byte> listing, ReadOnlySpan<byte> name)
    {
        while (listing.Length > 0)
        {
            var space = listing.IndexOf((byte)' ');
            var end = listing.IndexOf((byte)0);

            if (space < 0 || end < space || listing.Length < end + 1 + IdBytes)
            {
                throw new InvalidDataException("A folder listing is cut short.");
            }

            if (listing[(space + 1)..end].SequenceEqual(name))
            {
                // Not a link or a folder of that name, whose object is something else.
                return listing[..space].StartsWith("100"u8) ? listing.Slice(end + 1, IdBytes).ToArray() : null;
            }

            listing = listing[(end + 1 + IdBytes)..];
        }

        return null;
    }

    private (Kind Kind, byte[] Bytes)? Object(byte[] id) => Loose(id) ?? Packed(id);

    private static FileStream? Open(string path) =>
        LocalOpen.File(path, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete).Stream;

    private (Kind Kind, byte[] Bytes)? Loose(byte[] id)
    {
        var name = Convert.ToHexStringLower(id);

        using var file = Open(Path.Combine(_objects, name[..2], name[2..]));

        if (file is null)
        {
            return null;
        }

        using var inflated = new ZLibStream(file, CompressionMode.Decompress);
        var header = new List<byte>(32);

        for (var next = inflated.ReadByte(); next != 0; next = inflated.ReadByte())
        {
            if (next < 0 || header.Count == 32)
            {
                throw new InvalidDataException("An object has no header.");
            }

            header.Add((byte)next);
        }

        var parts = Encoding.ASCII.GetString([.. header]).Split(' ');

        if (parts.Length != 2 || !int.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out var size))
        {
            throw new InvalidDataException("An object's header is not one.");
        }

        Kind? kind = parts[0] switch { "commit" => Kind.Commit, "tree" => Kind.Tree, "blob" => Kind.Blob, _ => null };

        return kind is { } known ? (known, Exactly(inflated, size)) : null;
    }

    private (Kind Kind, byte[] Bytes)? Packed(byte[] id)
    {
        _packs ??= [.. LocalOpen.Names(Path.Combine(_objects, "pack"))
            .Where(name => name.EndsWith(".idx", StringComparison.OrdinalIgnoreCase))
            .Select(name => Path.Combine(_objects, "pack", name[..^4]))];

        foreach (var pack in _packs)
        {
            _cancellation.ThrowIfCancellationRequested();

            if (Offset(pack + ".idx", id) is { } offset)
            {
                using var file = Open(pack + ".pack");

                if (file is not null)
                {
                    return At(file, pack + ".idx", offset);
                }
            }
        }

        return null;
    }

    /// <summary>Where a pack holds an object, by its version 2 index; null when it does not.</summary>
    private static long? Offset(string index, byte[] id)
    {
        using var file = Open(index);

        // An index being written, or of version 1, which git has not written since 2007.
        if (file is null || Part(file, 0, 8) is not [0xFF, (byte)'t', (byte)'O', (byte)'c', 0, 0, 0, 2])
        {
            return null;
        }

        const long Names = 8 + (256 * 4);
        long low = id[0] == 0 ? 0 : Number(file, 8 + ((id[0] - 1) * 4L));
        long high = Number(file, 8 + (id[0] * 4L));
        long count = Number(file, 8 + (255 * 4L));

        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            var order = Part(file, Names + (middle * IdBytes), IdBytes).AsSpan().SequenceCompareTo(id);

            if (order == 0)
            {
                // After the names and a checksum each, the offsets; one past two gigabytes points into a table of long ones.
                var offsets = Names + (count * (IdBytes + 4));
                var offset = Number(file, offsets + (middle * 4));

                return (offset & 0x80000000) == 0
                    ? offset
                    : BinaryPrimitives.ReadInt64BigEndian(Part(file, offsets + (count * 4) + ((offset & 0x7FFFFFFF) * 8), 8));
            }

            (low, high) = order < 0 ? (middle + 1, high) : (low, middle);
        }

        return null;
    }

    private static byte[] Part(FileStream file, long position, int count)
    {
        if (position < 0 || position > file.Length - count)
        {
            throw new InvalidDataException("A pack's index points outside itself.");
        }

        file.Position = position;
        var bytes = new byte[count];
        file.ReadExactly(bytes);

        return bytes;
    }

    private static uint Number(FileStream file, long position) => BinaryPrimitives.ReadUInt32BigEndian(Part(file, position, 4));

    /// <summary>The object at one place in a pack: whole, or as deltas from one that is.</summary>
    private (Kind Kind, byte[] Bytes)? At(FileStream pack, string index, long offset)
    {
        var deltas = new Stack<byte[]>();
        (Kind Kind, byte[] Bytes) whole;

        while (true)
        {
            _cancellation.ThrowIfCancellationRequested();

            if (offset < 12 || offset >= pack.Length || deltas.Count > Deepest)
            {
                throw new InvalidDataException("A pack points outside itself.");
            }

            pack.Position = offset;
            var first = Next(pack);
            var type = (first >> 4) & 7;
            long size = first & 0x0F;

            for (int shift = 4, more = first; (more & 0x80) != 0; shift += 7)
            {
                more = Next(pack);
                size |= shift > 32 ? throw new InvalidDataException("An object is too long.") : (long)(more & 0x7F) << shift;
            }

            if (type is >= (int)Kind.Commit and <= (int)Kind.Tag)
            {
                whole = ((Kind)type, Inflated(pack, size));

                break;
            }

            if (type == 6)
            {
                // How far back in this pack the one it is a delta of begins, so a chain always ends.
                var piece = Next(pack);
                long back = piece & 0x7F;

                while ((piece & 0x80) != 0)
                {
                    piece = Next(pack);
                    back = back > (long.MaxValue >> 8)
                        ? throw new InvalidDataException("A delta points outside its pack.")
                        : ((back + 1) << 7) | (long)(piece & 0x7F);
                }

                if (back <= 0)
                {
                    throw new InvalidDataException("A delta is of itself.");
                }

                deltas.Push(Inflated(pack, size));
                offset -= back;

                continue;
            }

            if (type != 7)
            {
                throw new InvalidDataException("A pack holds an object of no known kind.");
            }

            var of = new byte[IdBytes];
            pack.ReadExactly(of);
            deltas.Push(Inflated(pack, size));

            // Counted on, so two that name each other end.
            if (Loose(of) is { } alone)
            {
                whole = alone;
            }
            else if (Offset(index, of) is { } here)
            {
                offset = here;

                continue;
            }
            else
            {
                return null;
            }

            break;
        }

        while (deltas.TryPop(out var delta))
        {
            _cancellation.ThrowIfCancellationRequested();
            whole = (whole.Kind, Applied(whole.Bytes, delta));
        }

        return whole;
    }

    private static int Next(Stream from) =>
        from.ReadByte() is >= 0 and var read ? read : throw new InvalidDataException("A pack is cut short.");

    private static byte[] Inflated(FileStream pack, long size)
    {
        using var inflated = new ZLibStream(pack, CompressionMode.Decompress, leaveOpen: true);

        return Exactly(inflated, size);
    }

    private static byte[] Exactly(Stream from, long size)
    {
        if (size is < 0 or > Most)
        {
            throw new InvalidDataException("An object is too long.");
        }

        var bytes = new byte[size];
        from.ReadExactly(bytes);

        return bytes;
    }

    /// <summary>Rebuilds an object from the one it is a delta of: pieces of that one, and pieces of its own.</summary>
    private static byte[] Applied(byte[] of, byte[] delta)
    {
        var at = 0;

        int Take() => at < delta.Length ? delta[at++] : throw new InvalidDataException("A delta is cut short.");

        long Size()
        {
            long size = 0;

            for (int shift = 0, more = 0x80; (more & 0x80) != 0; shift += 7)
            {
                more = Take();
                size |= shift > 28 ? throw new InvalidDataException("An object is too long.") : (long)(more & 0x7F) << shift;
            }

            return size;
        }

        var from = Size();
        var to = Size();

        if (from != of.Length || to > Most)
        {
            throw new InvalidDataException("A delta is of another object.");
        }

        var made = new byte[to];
        var done = 0;

        while (at < delta.Length)
        {
            var does = Take();
            int start = 0, length = 0;

            if ((does & 0x80) == 0)
            {
                // Its own bytes, as many as this says; none is an instruction git keeps for later.
                length = does;
                Copy(delta, at, length == 0 ? throw new InvalidDataException("A delta says nothing.") : length, made, done);
                at += length;
            }
            else
            {
                for (var bit = 0; bit < 4; bit++)
                {
                    start |= (does & (1 << bit)) != 0 ? Take() << (bit * 8) : 0;
                }

                for (var bit = 0; bit < 3; bit++)
                {
                    length |= (does & (0x10 << bit)) != 0 ? Take() << (bit * 8) : 0;
                }

                length = length == 0 ? 0x10000 : length;
                Copy(of, start, length, made, done);
            }

            done += length;
        }

        return done == made.Length ? made : throw new InvalidDataException("A delta makes another object.");
    }

    private static void Copy(byte[] from, int start, int length, byte[] to, int at)
    {
        if (start < 0 || start > from.Length - length || at > to.Length - length)
        {
            throw new InvalidDataException("A delta points outside its object.");
        }

        Array.Copy(from, start, to, at, length);
    }
}
