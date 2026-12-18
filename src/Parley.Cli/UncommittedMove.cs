using System.ComponentModel;
using System.Diagnostics;
using System.IO.Enumeration;
using Parley.Configuration;

namespace Parley.Cli;

/// <summary>Whether a checkout's last commit would undo its setup (feature 065, SPEC.md §4.1.2).</summary>
/// <remarks>
/// The move to the Agents registry changes <c>.mcp.json</c> and leaves the commit to the person. Until they make it, any
/// checkout or reset brings the old file back, and the agent stops.
/// </remarks>
internal static class UncommittedMove
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    /// <summary>The most of a committed file read: far past any <c>.mcp.json</c>.</summary>
    private const int Most = 1024 * 1024;

    /// <summary>Looks at one folder.</summary>
    /// <param name="folder">The checkout.</param>
    /// <param name="cancellationToken">Cancels the look.</param>
    /// <returns>True when its file is right and the one git holds is from before the registry; false whenever that is not known.</returns>
    public static async Task<bool> InAsync(string folder, CancellationToken cancellationToken) =>
        LaunchConfiguration.TryRead(folder, out var now, out _)
        && now is { IsOld: false, Identity.Known: true }
        && StaysHere(folder)
        && LaunchConfiguration.NamesProjects(await CommittedAsync(folder, cancellationToken).ConfigureAwait(false));

    /// <summary>Whether git, reading this repository, would open nothing outside its own <c>.git</c> folder.</summary>
    /// <param name="folder">The checkout.</param>
    /// <returns>False when something in it leads elsewhere, or that could not be told: then there is no note.</returns>
    /// <remarks>
    /// The agent writes this folder, and git follows what it finds there: a link, a <c>.git</c> file, another repository's
    /// objects, or a configuration file that includes another. Any of them can name a share, where looking offers this
    /// account's sign-in to whoever runs it (<see cref="LocalOpen"/>). A linked worktree has a <c>.git</c> file, so it has no note.
    /// </remarks>
    private static bool StaysHere(string folder)
    {
        var git = Path.Combine(folder, ".git");

        if (LocalOpen.Folder(git) != LocalOpenStatus.Opened)
        {
            return false;
        }

        try
        {
            var links = new FileSystemEnumerable<bool>(
                git,
                static (ref FileSystemEntry _) => true,
                new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false })
            {
                ShouldIncludePredicate = static (ref FileSystemEntry entry) =>
                    (entry.Attributes & FileAttributes.ReparsePoint) != 0
                    || entry.FileName.Equals("commondir", StringComparison.OrdinalIgnoreCase)
                    || entry.FileName.Equals("alternates", StringComparison.OrdinalIgnoreCase),

                // Other repositories' own folders, which git does not read for this one.
                ShouldRecursePredicate = static (ref FileSystemEntry entry) =>
                    (entry.Attributes & FileAttributes.ReparsePoint) == 0
                    && !(entry.Directory.Length == entry.RootDirectory.Length
                        && (entry.FileName.Equals("worktrees", StringComparison.OrdinalIgnoreCase)
                            || entry.FileName.Equals("modules", StringComparison.OrdinalIgnoreCase))),
            };

            return !links.Any()
                && new[] { "config", "config.worktree" }.All(name => NamesNoOther(Path.Combine(git, name)));
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool NamesNoOther(string configuration) =>
        !File.Exists(configuration)
        || (LocalOpen.ReadText(configuration, json: false) is (LocalOpenStatus.Opened, { } text)
            && !text.Contains("include", StringComparison.OrdinalIgnoreCase)
            && !text.Contains("worktree", StringComparison.OrdinalIgnoreCase));

    /// <summary>The file as the last commit holds it, or null when git holds none or did not say.</summary>
    private static async Task<string?> CommittedAsync(string folder, CancellationToken cancellationToken)
    {
        if (Git() is not { } git)
        {
            return null;
        }

        // `cat-file` prints the stored bytes: it runs no filter, hook, pager or file-system monitor a repository could name.
        var start = new ProcessStartInfo(git)
        {
            ArgumentList = { "-C", folder, "--no-pager", "cat-file", "blob", $"HEAD:./{LaunchConfiguration.FileName}" },
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        // A repository this node happens to have been started from is not the one asked about.
        foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _ = start.Environment.Remove(name);
        }

        // Nothing is fetched, written or asked for to answer this.
        // The second is honoured by a git too old to know the first, and refuses every way a repository could name to fetch by.
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        start.Environment["GIT_ALLOW_PROTOCOL"] = "none";
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";

        try
        {
            using var process = Process.Start(start);

            if (process is null)
            {
                return null;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Patience);

            try
            {
                process.StandardInput.Close();

                var errors = process.StandardError.ReadToEndAsync(timeout.Token);
                var buffer = new char[Most];
                var read = await process.StandardOutput.ReadBlockAsync(buffer, timeout.Token).ConfigureAwait(false);

                if (read == Most)
                {
                    process.Kill(entireProcessTree: true);

                    return null;
                }

                _ = await errors.ConfigureAwait(false);
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);

                return process.ExitCode == 0 ? new string(buffer, 0, read) : null;
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);

                return null;
            }
        }
        catch (Exception failure) when (failure is Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    /// <summary>Git's own program, by its full path, so a program of that name in whatever folder this runs in is never started.</summary>
    private static string? Git() =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(Path.IsPathFullyQualified)
            .Select(folder => Path.Combine(folder, OperatingSystem.IsWindows() ? "git.exe" : "git"))
            .FirstOrDefault(File.Exists);
}
