using Parley.Configuration;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// What enrolment writes into a repository's <c>.parley</c> folder, and what it will not write through (spec 072).
/// </summary>
/// <remarks>
/// <para>
/// <b>Both writers.</b> <see cref="Enrolment.AddAsync"/> is the terminal's and the web console's way in, and
/// <see cref="Enrolment.WriteAsync"/> is <c>parley enroll</c>'s; each writes the folder on its own path, so each is asked.
/// </para>
/// <para>
/// <b>The folder is a tracked path</b>, so a clone can ship it as a file or as a link. A write through a link lands wherever
/// it points, so each shape is declined with a sentence and nothing is written through it (FR-011), while the rest of the
/// enrolment carries on, as it does for a linked instructions file.
/// </para>
/// </remarks>
[Integration]
public sealed class TheParleyFolderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("parley-folder-").FullName;

    public TheParleyFolderTests()
    {
        Directory.CreateDirectory(Workspace);
        Directory.CreateDirectory(Path.Combine(Workspace, ".git"));
        Directory.CreateDirectory(Elsewhere);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover temp directory is not worth failing a green run over.
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Workspace => Path.Combine(_root, "orders");

    private string Elsewhere => Path.Combine(_root, "billing");

    private string CatalogueFile => Path.Combine(_root, "node.json");

    private string InstructionsFile => Path.Combine(Workspace, "CLAUDE.md");

    private EnrollmentEntry Entry() => new(Workspace, "orders", null, Unattended: true) { Enroll = true };

    private Task<Enrolment.Outcome> AddAsync() => Enrolment.AddAsync(Entry(), "acme", CatalogueFile, InstructionsFile, Ct);

    private Task<(RepositoryPlan Plan, IReadOnlyList<string> Written, IReadOnlyList<string> Said)> WriteAsync() =>
        Enrolment.WriteAsync(
            (launch, instructions) =>
            {
                var (peers, ignore) = Enrolment.ParleyFilesThere(Workspace);

                return EnrollmentPlan.Describe(Entry(), launch, instructions, false, hasPeersFile: peers, hasFilesIgnore: ignore);
            },
            Workspace,
            InstructionsFile,
            Ct);

    [Fact]
    public async Task Adding_writes_the_pointer_the_peers_file_and_the_files_ignore()
    {
        var outcome = await AddAsync();

        Assert.Equal(EnrollmentPlan.Pointer, await File.ReadAllTextAsync(InstructionsFile, Ct));
        Assert.Equal(EnrollmentPlan.Frame, await File.ReadAllTextAsync(ParleyFolder.PeersOf(Workspace), Ct));
        Assert.Equal("*\n!.gitignore\n", await File.ReadAllTextAsync(ParleyFolder.IgnoreOf(Workspace), Ct));
        Assert.Contains(ParleyFolder.PeersOf(Workspace), outcome.Written);
        Assert.Contains(ParleyFolder.IgnoreOf(Workspace), outcome.Written);
    }

    [Fact]
    public async Task Enrolling_twice_writes_no_repository_file_the_second_time_and_keeps_an_edited_peers_file()
    {
        _ = await WriteAsync();

        const string Edited = "# Peers\n\nOur own line about billing.\n";

        await File.WriteAllTextAsync(ParleyFolder.PeersOf(Workspace), Edited, Ct);
        await File.WriteAllTextAsync(ParleyFolder.IgnoreOf(Workspace), "*.png\n", Ct);

        var (_, written, said) = await WriteAsync();

        Assert.Empty(written);
        Assert.Empty(said);
        Assert.Equal(Edited, await File.ReadAllTextAsync(ParleyFolder.PeersOf(Workspace), Ct));
        Assert.Equal("*.png\n", await File.ReadAllTextAsync(ParleyFolder.IgnoreOf(Workspace), Ct));
    }

    [Fact]
    public async Task A_parley_file_where_the_folder_goes_is_declined_and_left_as_it_is()
    {
        var shipped = ParleyFolder.Of(Workspace);

        await File.WriteAllTextAsync(shipped, "a file of the repository's own", Ct);

        var (_, written, said) = await WriteAsync();

        Assert.Equal("a file of the repository's own", await File.ReadAllTextAsync(shipped, Ct));
        Assert.DoesNotContain(written, path => path.StartsWith(shipped, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(said, line => line.StartsWith(shipped + ": left alone", StringComparison.Ordinal));

        // The rest of the enrolment carried on: the repository is an agent without the folder.
        Assert.Contains(Enrolment.LaunchPath(Workspace), written);
    }

    [Fact]
    public async Task A_parley_folder_that_is_a_link_is_declined_and_nothing_is_written_through_it()
    {
        LinkOrSkip(ParleyFolder.Of(Workspace), Elsewhere);

        var (_, written, said) = await WriteAsync();

        Assert.Empty(Directory.GetFileSystemEntries(Elsewhere));
        Assert.Contains(said, line => line.Contains("is a link", StringComparison.Ordinal));
        Assert.DoesNotContain(written, path => path.Contains(ParleyFolder.Name + Path.DirectorySeparatorChar, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_files_folder_that_is_a_link_is_declined_and_nothing_is_written_through_it()
    {
        Directory.CreateDirectory(ParleyFolder.Of(Workspace));
        LinkOrSkip(ParleyFolder.FilesOf(Workspace), Elsewhere);

        var outcome = await AddAsync();

        Assert.Empty(Directory.GetFileSystemEntries(Elsewhere));
        Assert.Contains(outcome.Notes, line => line.Contains("is a link", StringComparison.Ordinal));
        Assert.DoesNotContain(ParleyFolder.IgnoreOf(Workspace), outcome.Written);
    }

    private static void LinkOrSkip(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Assert.Skip($"this machine will not create a symbolic link for a test ({refused.GetType().Name}).");
        }
    }
}
