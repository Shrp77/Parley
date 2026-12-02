using System.Text.Json.Nodes;
using Parley.Configuration;
using Parley.Core;
using Parley.Setup;
using Parley.Store;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// That this machine's registry lock is held while the registry is written and no longer, and that the terminal's create
/// of an empty registry never writes over one another writer made (review, round 18, PR #122).
/// </summary>
[Integration]
public sealed class TheRegistryLockIsHeldOnlyWhileWritingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-lock-held-" + Path.GetRandomFileName());

    public TheRegistryLockIsHeldOnlyWhileWritingTests() => Directory.CreateDirectory(_root);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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

    private string Checkout(string name)
    {
        var path = Path.Combine(_root, name);

        Directory.CreateDirectory(Path.Combine(path, ".git"));

        return path;
    }

    [Fact]
    public async Task Another_writer_takes_the_registry_while_an_enrolment_waits_on_its_starts()
    {
        // The enrolment let go of the registry's file before the starts and kept its lock, so every other writer, Auto
        // Accept included, was refused for up to half a minute an agent. The lock is taken here the moment the starts
        // begin.
        // A broker that answers, as an enrolment into a project asks one before it writes; its seat names the project test.
        using var store = ParleyDatabase.OpenInMemory();
        await using var broker = LoopbackOperator.Start(store);

        var registry = Path.Combine(_root, "node.json");
        var output = new TakesTheLockWhenStartsBegin(registry);
        var error = new StringWriter();

        var code = await EnrollCommand.RunAsync(
            [Checkout("orders"), "--into", "test"],
            selectAll: null,
            new Resolved(registry, ValueSource.Argument),
            output,
            error,
            Ct,
            [new ProjectSettings(ProjectName.Create("test"), Path.Combine(_root, "test.db"), broker.Address, null)]);

        Assert.True(output.Reached, $"the starts never began (exit {code}):\n{output}\n{error}");
        Assert.True(output.Took, $"another writer could not take the registry while the starts ran: {output.Refused}");
    }

    [Fact]
    public async Task Creating_an_empty_registry_never_writes_over_one_another_writer_made()
    {
        // The terminal asks for a registry before its first enrolment. One an enrolment made between its look and its write
        // was written over with an empty one, losing the enrolment, in every round.
        for (var round = 0; round < 40; round++)
        {
            var registry = Path.Combine(_root, $"r{round.ToString(System.Globalization.CultureInfo.InvariantCulture)}", "node.json");
            var checkout = Checkout($"orders-{round.ToString(System.Globalization.CultureInfo.InvariantCulture)}");

            Directory.CreateDirectory(Path.GetDirectoryName(registry)!);

            var enrolling = Task.Run(
                () => Enrolment.AddAsync(
                    new EnrollmentEntry(checkout, "orders", null, Unattended: true) { Enroll = true },
                    "acme",
                    registry,
                    Path.Combine(checkout, "CLAUDE.md"),
                    Ct),
                Ct);

            var creating = Task.Run(
                () => Enrolment.CreateCatalogueAsync(registry, new JsonObject { ["agents"] = new JsonObject() }, Ct), Ct);

            await Task.WhenAll(enrolling, creating);

            Assert.True(LaunchConfiguration.TryRead(checkout, out var declared, out var problem), problem);
            Assert.Equal(["acme"], NodeCatalogue.ReadFrom(registry).ProjectsOf(declared.Identity).Keys);
        }
    }

    [Fact]
    public async Task Creating_a_registry_that_is_there_writes_nothing()
    {
        var registry = Path.Combine(_root, "node.json");

        await File.WriteAllTextAsync(registry, """{ "agents": { } }""", Ct);

        var before = await File.ReadAllBytesAsync(registry, Ct);

        Assert.False(await Enrolment.CreateCatalogueAsync(registry, new JsonObject { ["agents"] = new JsonObject() }, Ct));
        Assert.Equal(before, await File.ReadAllBytesAsync(registry, Ct));
    }

    /// <summary>Takes the registry's lock as another writer would, the moment an enrolment says its starts are beginning.</summary>
    private sealed class TakesTheLockWhenStartsBegin(string registry) : StringWriter(System.Globalization.CultureInfo.InvariantCulture)
    {
        public bool Reached { get; private set; }

        public bool Took { get; private set; }

        public string? Refused { get; private set; }

        public override async Task WriteLineAsync(string? value)
        {
            if (!Reached && value is not null && value.Contains("Starting each one so it registers itself", StringComparison.Ordinal))
            {
                Reached = true;

                try
                {
                    using (await Enrolment.LockAsync(registry, CancellationToken.None))
                    {
                        Took = true;
                    }
                }
                catch (IOException refused)
                {
                    Refused = refused.Message;
                }
            }

            await base.WriteLineAsync(value);
        }
    }
}
