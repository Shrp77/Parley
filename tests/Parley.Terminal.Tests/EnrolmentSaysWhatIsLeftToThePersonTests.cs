using Grpc.Net.Client;
using Parley.Client;
using Parley.Configuration;
using Parley.Core;
using Parley.Setup;
using Xunit;

namespace Parley.Terminal.Tests;

/// <summary>
/// That enrolling or including from the terminal says, on the message line, what is left to the person in the repository:
/// an older Peers section for <c>/parley:write-peers</c> to move, and a <c>.parley</c> that was left alone.
/// </summary>
/// <remarks>
/// <para>
/// <b>Found in review of feature 072.</b> Spec FR-006 has enrolment say to run the command when it leaves an older section,
/// and SPEC.md §4.1.2 gives a declined <c>.parley</c> write a sentence. <c>parley enroll</c> printed both to standard output,
/// which this surface throws away, so Alt+f and Alt+a enrolled such a repository and said nothing.
/// </para>
/// <para>
/// <b>Through the command and onto a drawn message line.</b> The enrolment is the real one, into a registry in a temp folder
/// passed in rather than read from the environment, and what it hands back is set on a shown <see cref="Shell"/> as the
/// surface sets it; the assertion reads what the line draws.
/// </para>
/// </remarks>
[Integration]
public sealed class EnrolmentSaysWhatIsLeftToThePersonTests : IDisposable
{
    private const string OlderSection = "# Orders\n\n## Peers\n\n- `billing` says it owns invoices.\n";

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "parley-left-to-the-person-" + Path.GetRandomFileName());

    public EnrolmentSaysWhatIsLeftToThePersonTests() => Directory.CreateDirectory(Path.Combine(Workspace, ".git"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Workspace => Path.Combine(_root, "checkouts", "orders");

    private string Registry => Path.Combine(_root, NodeCatalogue.DefaultFileName);

    // No broker named, so nothing is started and nothing is dialled: what is held here is the writing, not the start.
    private static ProjectSettings Alpha => new(ProjectName.Create("alpha"), "alpha.db", string.Empty, null);

    private EnrollmentEntry Orders => new(Workspace, "orders", null, Unattended: true) { Enroll = true };

    [Fact]
    public async Task Registering_a_repository_with_an_older_peers_section_says_to_run_write_peers()
    {
        File.WriteAllText(Path.Combine(Workspace, "CLAUDE.md"), OlderSection);

        var line = Drawn(await RegisterAsync());

        Assert.Contains(EnrollmentPlan.OlderPeersNote, line, StringComparison.Ordinal);
        Assert.Contains("run /parley:write-peers", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Registering_a_repository_whose_parley_is_a_file_says_it_was_left_alone()
    {
        File.WriteAllText(Path.Combine(Workspace, ".parley"), "not a folder");

        var line = Drawn(await RegisterAsync());

        Assert.Contains(".parley: left alone,", line, StringComparison.Ordinal);
        Assert.Contains("is not a folder Parley can open", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Including_a_repository_with_an_older_peers_section_says_to_run_write_peers()
    {
        File.WriteAllText(Path.Combine(Workspace, "CLAUDE.md"), OlderSection);

        var line = Drawn(await IncludeAsync());

        Assert.Contains("Added 'orders' to 'alpha'.", line, StringComparison.Ordinal);
        Assert.Contains(EnrollmentPlan.OlderPeersNote, line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Including_a_repository_whose_parley_is_a_file_says_it_was_left_alone()
    {
        File.WriteAllText(Path.Combine(Workspace, ".parley"), "not a folder");

        var line = Drawn(await IncludeAsync());

        Assert.Contains("Added 'orders' to 'alpha'.", line, StringComparison.Ordinal);
        Assert.Contains(".parley: left alone,", line, StringComparison.Ordinal);
        Assert.Contains("is not a folder Parley can open", line, StringComparison.Ordinal);
    }

    /// <summary>Alt+f's run, as its confirmation queues it.</summary>
    private async Task<string> RegisterAsync()
    {
        var said = string.Empty;

        await Onboarding.RunAsync(
            [Orders],
            Alpha,
            new Resolved(Registry, ValueSource.Argument),
            _root,
            done => Task.FromResult(said = done),
            saying: null,
            Ct);

        return said;
    }

    /// <summary>Alt+a's include of an agent this machine already has, as its confirmation queues it.</summary>
    private async Task<string> IncludeAsync()
    {
        // Enrolled in no project first, so it is a row in this machine's registry to pick, as the dialog offers it.
        var first = await EnrollCommand.EnrolAsync(
            [Orders],
            describe: false,
            new Resolved(Registry, ValueSource.Argument),
            TextWriter.Null,
            TextWriter.Null,
            manifestPath: _root,
            cancellationToken: Ct);

        Assert.Equal(0, first);

        var picked = Assert.Single(EnrollCommand.Registered(Registry), agent => agent.Row is not null);
        var said = string.Empty;

        await Adding.IncludeAsync(
            Alpha,
            new Catalogue(_root, Registry),
            [picked],
            done => Task.FromResult(said = done),
            enrolling: null,
            Ct);

        return said;
    }

    /// <summary>The message line as drawn, after the surface is told what the enrolment said.</summary>
    private static string Drawn(string said)
    {
        using var driving = Driving.Open();
        using var directory = new BrokerDirectory(
            [new ProjectSettings(ProjectName.Create("alpha"), "a.db", "http://127.0.0.1:1", null)],
            _ => GrpcChannel.ForAddress("http://127.0.0.1:1"));
        using var shell = new Shell(directory);

        driving.Show(shell);
        shell.Report(said);

        return string.Join(' ', shell.Shown.Select(row => row.Trim()));
    }
}
