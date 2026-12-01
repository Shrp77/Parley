using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// Every remaining claim about what was written.
/// </summary>
/// <remarks>
/// <para>
/// A surface's report can disagree with the disk, and a fix is a claim about every caller,
/// so this enumerates the eight places any surface asserts what was or was not written and asks
/// whether each is reachable and true.
/// </para>
/// <para>
/// Six are sound by construction. The two worth a probe are the withdrawal
/// — which claims outright that the files could not be withdrawn — and the acquisition order that
/// decides whether that claim can ever be false.
/// </para>
/// </remarks>
[Integration]
public sealed class ProbeThirtyTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "parley-probe30-" + Path.GetRandomFileName());

    public ProbeThirtyTests()
    {
        Directory.CreateDirectory(Workspace);
        Directory.CreateDirectory(Path.Combine(Workspace, ".git"));
    }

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

    private string Workspace => Path.Combine(_root, "orders");

    private string LaunchFile => Path.Combine(Workspace, ".mcp.json");

    private string CataloguePath => Path.Combine(_root, "node.json");

    private Task<Enrolment.Outcome> EnrolAsync() =>
        Enrolment.AddAsync(
            new EnrollmentEntry(Workspace, "orders", "Carts and totals.", Unattended: true)
            {
                Enroll = true,
            },
            "alpha",
            CataloguePath,
            Path.Combine(Workspace, "CLAUDE.md"),
            TestContext.Current.CancellationToken);

    [Fact]
    public async Task An_enrolment_that_cannot_reach_the_catalogue_has_not_touched_anything_either()
    {
        // The mirror, and the reason the order is written down in both halves. A held catalogue must
        // stop the run before the launch configuration is replaced, or `Nothing was written.` is
        // false on the commonest collision there is.
        await File.WriteAllTextAsync(
            CataloguePath, "{ \"agents\": {} }", TestContext.Current.CancellationToken);

        using (new FileStream(CataloguePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var failure = await Record.ExceptionAsync(EnrolAsync);

            Assert.NotNull(failure);
            Assert.IsNotType<InterruptedEnrolment>(failure);
        }

        Assert.False(File.Exists(LaunchFile), "the launch configuration was written anyway");
    }

    [Fact]
    public async Task A_catalogue_that_is_not_a_file_at_all_is_the_one_case_that_gets_past_the_hold()
    {
        // **The control, and the case 2.17 was found through.** `File.Exists` is false for a
        // directory, so the hold declines to take one and the failure lands at the write instead —
        // which is precisely why that path can leave the launch configuration replaced. Asserted
        // here so that a future change making the hold refuse a directory outright does not silently
        // remove the only case the surfaces' new branch is written for.
        Directory.CreateDirectory(CataloguePath);

        var failure = await Record.ExceptionAsync(EnrolAsync);

        var interrupted = Assert.IsType<InterruptedEnrolment>(failure);

        Assert.Contains(LaunchFile, interrupted.Written);
        Assert.True(File.Exists(LaunchFile));
    }

}
