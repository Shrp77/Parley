using Grpc.Net.Client;
using Parley.Client;
using Parley.Client.Seating;
using Parley.Core;
using Xunit;

namespace Parley.Terminal.Tests;

/// <summary>
/// That starting everything held up from the terminal speaks only of what it could read.
/// </summary>
/// <remarks>
/// With the only project's broker out of reach, Alt+h said "Nothing is held up.": an all-clear about agents it never saw,
/// where the web console's confirm page names the project it could not read (lens 3 on 322cc4c0).
/// </remarks>
[Integration]
public sealed class StartEverythingHeldTests
{
    [Fact]
    public async Task A_project_that_could_not_be_read_is_named_and_no_all_clear_is_given()
    {
        using var driving = Driving.Open();
        using var directory = new BrokerDirectory(
            [new ProjectSettings(ProjectName.Create("alpha"), string.Empty, "http://127.0.0.1:1", null)],
            _ => GrpcChannel.ForAddress("http://127.0.0.1:1"));
        using var seats = new SeatBook(directory.AgentsFor);
        using var shell = TerminalCommand.Build(directory, seats, manifestPath: "nowhere");

        driving.Show(shell);
        await shell.StartEverythingHeld();

        var said = shell.Said ?? string.Empty;

        Assert.DoesNotContain("Nothing is held up.", said, StringComparison.Ordinal);
        Assert.Contains("Nothing is held up in what could be read.", said, StringComparison.Ordinal);
        Assert.Contains("alpha could not be read, so this starts no agent: a freeze there is not known, and it may be on any of them.", said, StringComparison.Ordinal);
    }
}
