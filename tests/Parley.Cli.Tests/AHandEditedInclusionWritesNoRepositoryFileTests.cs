using Parley.Configuration;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// An inclusion somebody edited by hand into something that is not an object stops an enrolment into that project before
/// any file in the repository is written (review, lens 3, round 2, PR #122).
/// </summary>
/// <remarks>
/// <c>AgentsRegistry.IncludeRefusal</c> is asked where each enrolment decides a repository's files, so a refusal leaves
/// the repository exactly as it was. Both callers are held: the command line's bulk path and the surfaces' one-repository
/// path. The checkout's <c>.mcp.json</c> lacks its entry, so an enrolment that went ahead would write it.
/// </remarks>
[Integration]
public sealed class AHandEditedInclusionWritesNoRepositoryFileTests : IAsyncDisposable
{
    private const string OrdersId = "c41e8b07-52da-4f19-83b6-9e2740ac1d5f";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-hand-edit-" + Path.GetRandomFileName());

    private readonly ServedProject _alpha;

    public AHandEditedInclusionWritesNoRepositoryFileTests()
    {
        Directory.CreateDirectory(Path.Combine(Checkout, ".git"));
        File.WriteAllText(Path.Combine(Checkout, LaunchConfiguration.FileName), $$"""{ "parleyAgentId": "{{OrdersId}}" }""");
        File.WriteAllText(Registry, $$"""
            { "agents": { "{{OrdersId}}": { "name": "orders", "command": "claude", "workspace": {{System.Text.Json.Nodes.JsonValue.Create(Checkout).ToJsonString()}}, "projects": { "alpha": "hand edited" } } } }
            """);

        // Listening, because enrolling into a project asks its broker first.
        _alpha = ServedProject.Start("alpha", Path.Combine(_root, "alpha.db"), Registry);
        ProjectManifest.Write(_root, [_alpha.Settings]);
    }

    private string Checkout => Path.Combine(_root, "checkouts", "orders");

    private string Registry => Path.Combine(_root, NodeCatalogue.DefaultFileName);

    public async ValueTask DisposeAsync()
    {
        await _alpha.DisposeAsync();

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private Dictionary<string, string> Files() =>
        Directory.EnumerateFiles(Checkout, "*", SearchOption.TopDirectoryOnly)
            .ToDictionary(path => path, path => Convert.ToBase64String(File.ReadAllBytes(path)), StringComparer.Ordinal);

    [Fact]
    public async Task The_command_line_refuses_it_and_writes_nothing_in_the_repository()
    {
        var before = Files();
        var registry = await File.ReadAllBytesAsync(Registry, TestContext.Current.CancellationToken);
        var error = new StringWriter();

        var code = await EnrollCommand.RunAsync(
            [Checkout, "--into", "alpha"],
            selectAll: null,
            new Resolved(Registry, ValueSource.Argument),
            new StringWriter(),
            error,
            TestContext.Current.CancellationToken,
            [_alpha.Settings],
            _root);

        Assert.Equal(78, code);
        Assert.Contains("its inclusion in 'alpha' in this machine's registry is not an object", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(before, Files());
        Assert.Equal(registry, await File.ReadAllBytesAsync(Registry, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_surface_adding_it_refuses_it_and_writes_nothing_in_the_repository()
    {
        var before = Files();

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => Enrolment.AddAsync(
            new EnrollmentEntry(Checkout, "orders", null, Unattended: true) { Enroll = true },
            "alpha",
            Registry,
            Path.Combine(Checkout, "CLAUDE.md"),
            TestContext.Current.CancellationToken,
            _root));

        Assert.Contains("is not an object", refused.Message, StringComparison.Ordinal);
        Assert.Equal(before, Files());
    }
}
