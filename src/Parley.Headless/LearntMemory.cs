using System.Text.Json;
using Parley.Configuration;

namespace Parley.Headless;

/// <summary>What a kind of command was measured to take in one repository.</summary>
/// <param name="Kind">The kind, such as <c>dotnet test</c>. Never a command's own text.</param>
/// <param name="Repository">The repository it ran in.</param>
/// <param name="Runs">The last runs, oldest first, in bytes.</param>
public sealed record MeasuredKind(string Kind, string Repository, IReadOnlyList<long> Runs)
{
    /// <summary>Whether it was measured often enough to go by.</summary>
    public bool Known => Runs.Count >= LearntMemory.RunsNeeded;
}

/// <summary>What each kind of heavy command took on this machine, and so what to set aside for the next (SPEC.md §11.6).</summary>
/// <remarks>
/// <para>
/// <b>The highest of the last runs, not their average.</b> Setting aside too little lets two large builds through together, and too
/// much only makes one wait. So a larger run counts at once, and a smaller one only when the larger has passed out of the list.
/// </para>
/// <para>
/// <b>A kind and a repository, never a command</b>: a command line may hold a password, and this is kept on disk.
/// </para>
/// </remarks>
public sealed class LearntMemory
{
    /// <summary>How many runs of a kind are kept.</summary>
    internal const int RunsKept = 10;

    /// <summary>How many runs it takes before what was measured is used.</summary>
    public const int RunsNeeded = 3;

    /// <summary>How many kinds are kept. The one measured longest ago goes first.</summary>
    internal const int KindsKept = 500;

    /// <summary>The least that is set aside for any command.</summary>
    internal const long Floor = 256L << 20;

    // A PiB, which no command takes: a file changed by hand may say anything.
    private const long Most = 1L << 50;

    private readonly Lock _gate = new();
    private readonly string? _path;

    // In the order they were last measured, so that the first is the one to drop.
    private readonly List<MeasuredKind> _kinds = [];

    /// <summary>Initializes a new instance of the <see cref="LearntMemory"/> class.</summary>
    /// <param name="path">The file it is kept in, or null to keep it only while this runs.</param>
    public LearntMemory(string? path = null)
    {
        _path = path;

        if (path is null || !File.Exists(path))
        {
            return;
        }

        try
        {
            _kinds.AddRange((StrictJson.Parse(StrictJson.ReadFile(path))?.Deserialize<List<MeasuredKind>>() ?? [])
                .Where(one => one is { Kind: not null, Repository: not null, Runs: not null })
                .Select(one => one with { Runs = [.. one.Runs.Where(run => run is > 0 and <= Most).TakeLast(RunsKept)] })
                .Where(one => one.Runs.Count > 0)
                .TakeLast(KindsKept));
        }
        catch (Exception unread) when (unread is IOException or UnauthorizedAccessException or JsonException)
        {
            // Learnt again in a few runs. Until then each kind is given the first guess.
            Problem = $"what commands take in memory could not be read, so it is learnt again: {unread.GetType().Name}";
        }
    }

    /// <summary>What went wrong with the file last, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>Every kind measured, the latest last.</summary>
    public IReadOnlyList<MeasuredKind> Kinds
    {
        get
        {
            lock (_gate)
            {
                return [.. _kinds];
            }
        }
    }

    /// <summary>What to set aside for a command.</summary>
    /// <param name="kind">Its kind, or null when the hook did not say.</param>
    /// <param name="repository">The repository it runs in.</param>
    /// <param name="totalBytes">The most memory this machine can give out.</param>
    /// <returns>What it was measured to take and a tenth more, or the first guess while it is not known.</returns>
    public ExpectedMemory Expected(string? kind, string repository, long totalBytes)
    {
        lock (_gate)
        {
            return kind is not null && Find(kind, repository) is { Known: true } known
                ? ExpectedMemory.Command with
                {
                    Bytes = Math.Clamp(known.Runs.Max() / 10 * 11, Floor, Math.Max(Floor, totalBytes / 4)),
                    Learnt = true,
                }
                : ExpectedMemory.Command;
        }
    }

    /// <summary>Takes in what a run took.</summary>
    /// <param name="kind">Its kind.</param>
    /// <param name="repository">The repository it ran in.</param>
    /// <param name="bytes">The most it had reserved. Nothing is learnt from none.</param>
    public void Ran(string kind, string repository, long bytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(repository);

        if (bytes <= 0)
        {
            return;
        }

        lock (_gate)
        {
            var was = Find(kind, repository);
            _ = was is not null && _kinds.Remove(was);
            _kinds.Add(new MeasuredKind(kind, repository, [.. (was?.Runs ?? []).Append(bytes).TakeLast(RunsKept)]));

            if (_kinds.Count > KindsKept)
            {
                _kinds.RemoveAt(0);
            }

            Keep();
        }
    }

    /// <summary>Forgets a kind, so that the first guess is used until it is measured again.</summary>
    /// <param name="kind">The kind.</param>
    /// <param name="repository">The repository.</param>
    /// <returns>Whether it was known.</returns>
    public bool Forget(string kind, string repository)
    {
        lock (_gate)
        {
            if (Find(kind, repository) is not { } known)
            {
                return false;
            }

            _ = _kinds.Remove(known);
            Keep();

            return true;
        }
    }

    private MeasuredKind? Find(string kind, string repository) =>
        _kinds.Find(one => string.Equals(one.Kind, kind, StringComparison.Ordinal)
            && string.Equals(one.Repository, repository, StringComparison.OrdinalIgnoreCase));

    // Whole to a new file and then in place of the old one, so that a machine that stops half way leaves one that can be read.
    private void Keep()
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            var writing = _path + ".writing";

            // Deleted and made anew, never opened: a link by that name would have what it leads to written over.
            File.Delete(writing);

            using (var file = new FileStream(writing, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, _kinds);
            }

            File.Move(writing, _path, overwrite: true);
            Problem = null;
        }
        catch (Exception unwritten) when (unwritten is IOException or UnauthorizedAccessException)
        {
            // It is still known until this process ends, which is as good as before it was kept at all.
            Problem = $"what commands take in memory could not be kept: {unwritten.GetType().Name}";
        }
    }
}
