using System.ComponentModel;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Text.Json;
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
        && LaunchConfiguration.NamesProjects(await CommittedAsync(folder, cancellationToken).ConfigureAwait(false));

    /// <summary>The commit a checkout is on, read from its own files.</summary>
    /// <param name="git">Its <c>.git</c> folder.</param>
    /// <returns>The commit, or null when there is none or that could not be told here.</returns>
    private static string? Head(string git)
    {
        if (Text(Path.Combine(git, "HEAD")) is not { } head)
        {
            return null;
        }

        if (!head.StartsWith("ref: ", StringComparison.Ordinal))
        {
            return Commit(head);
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
            return Commit(loose);
        }

        return Text(Path.Combine(git, "packed-refs"))?
            .Split('\n')
            .Select(line => line.TrimEnd('\r'))
            .Where(line => line.EndsWith(" " + branch, StringComparison.Ordinal) && line.Length == 41 + branch.Length)
            .Select(line => Commit(line[..40]))
            .FirstOrDefault();
    }

    private static string? Text(string path) => LocalOpen.ReadText(path, json: true).Text;

    private static string? Commit(string text) =>
        text.Trim() is { Length: 40 } id && id.All(char.IsAsciiHexDigit) ? id : null;

    /// <summary>Whether a repository's objects are all its own: no link among them, and none borrowed.</summary>
    private static bool Own(string objects, CancellationToken cancellationToken)
    {
        if (LocalOpen.Folder(objects) != LocalOpenStatus.Opened)
        {
            return false;
        }

        foreach (var leads in new FileSystemEnumerable<bool>(
            objects,
            static (ref FileSystemEntry entry) =>
                (entry.Attributes & FileAttributes.ReparsePoint) != 0
                || entry.FileName.Equals("alternates", StringComparison.OrdinalIgnoreCase),
            new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false })
        {
            ShouldRecursePredicate = static (ref FileSystemEntry entry) => (entry.Attributes & FileAttributes.ReparsePoint) == 0,
        })
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (leads)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The file as the last commit holds it, or null when git holds none or did not say.</summary>
    /// <remarks>
    /// <b>Git is never shown the repository, only its objects.</b> The agent writes that folder, and git, finding a repository
    /// for itself, follows what it finds: a <c>.git</c> file, a bare repository in the folder or above it, a configuration that
    /// includes another. Any of them can name a share, where looking offers this account's sign-in to whoever runs it
    /// (<see cref="LocalOpen"/>). So this reads which commit it is, and git reads that commit through an empty repository made
    /// here, with the two indexes that can name other files turned off.
    /// </remarks>
    private static async Task<string?> CommittedAsync(string folder, CancellationToken cancellationToken)
    {
        if (Git() is not { } git)
        {
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Patience);

        DirectoryInfo? empty = null;

        try
        {
            var its = Path.Combine(folder, ".git");
            var objects = Path.Combine(its, "objects");

            // Off the caller's thread: a start waits for this call to return, and a repository can hold very many objects.
            var commit = await Task.Run(
                () => LocalOpen.Folder(its) == LocalOpenStatus.Opened && Head(its) is { } head && Own(objects, timeout.Token) ? head : null,
                timeout.Token).ConfigureAwait(false);

            if (commit is null)
            {
                return null;
            }

            empty = Directory.CreateTempSubdirectory("parley-git-");
            _ = empty.CreateSubdirectory("objects");
            _ = empty.CreateSubdirectory("refs");
            await File.WriteAllTextAsync(Path.Combine(empty.FullName, "HEAD"), "ref: refs/heads/none\n", timeout.Token).ConfigureAwait(false);

            return await PrintedAsync(git, empty.FullName, objects, commit, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is Win32Exception or InvalidOperationException or IOException
            or UnauthorizedAccessException or OperationCanceledException or JsonException or ArgumentException)
        {
            return null;
        }
        finally
        {
            try
            {
                empty?.Delete(recursive: true);
            }
            catch (Exception held) when (held is IOException or UnauthorizedAccessException)
            {
                // Three empty entries in the temporary folder, and nothing of the repository's.
            }
        }
    }

    /// <summary>What git prints of the file in one commit, or null when it is not there.</summary>
    private static async Task<string?> PrintedAsync(
        string git, string repository, string objects, string commit, CancellationToken cancellationToken)
    {

        // `cat-file` prints the stored bytes: it runs no filter, hook, pager or file-system monitor a repository could name.
        var start = new ProcessStartInfo(git)
        {
            ArgumentList =
            {
                "--no-pager", "--git-dir", repository, "-c", "core.multiPackIndex=false", "-c", "core.commitGraph=false",
                "cat-file", "blob", $"{commit}:{LaunchConfiguration.FileName}",
            },
            WorkingDirectory = repository,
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
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        start.Environment["GIT_ALLOW_PROTOCOL"] = "none";
        start.Environment["GIT_OBJECT_DIRECTORY"] = objects;
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";

        using var process = Process.Start(start);

        if (process is null)
        {
            return null;
        }

        try
        {
            process.StandardInput.Close();

            var errors = process.StandardError.ReadToEndAsync(cancellationToken);
            var buffer = new char[Most];
            var read = await process.StandardOutput.ReadBlockAsync(buffer, cancellationToken).ConfigureAwait(false);

            if (read == Most)
            {
                process.Kill(entireProcessTree: true);

                return null;
            }

            _ = await errors.ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            return process.ExitCode == 0 ? new string(buffer, 0, read) : null;
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);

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
