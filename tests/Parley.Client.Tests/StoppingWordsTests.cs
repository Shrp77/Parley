using Parley.Client.Rendering;
using Xunit;

namespace Parley.Client.Tests;

/// <summary>That a person who ends a left process is told truly whether new work starts the agent again (SPEC.md §11.1).</summary>
[Unit]
public sealed class StoppingWordsTests
{
    [Fact]
    public void A_kill_of_a_stopped_agent_never_says_new_work_starts_it_again()
    {
        // After the kill nothing starts it until the person does; the words said the next work would
        // (review, lens 3 run 2 on 6fde4ef3).
        Assert.DoesNotContain("The next work for it starts it again", StoppingWords.Killing("billing@m1", stopped: true), StringComparison.Ordinal);
        Assert.Contains("stays stopped", StoppingWords.Killing("billing@m1", stopped: true), StringComparison.Ordinal);
        Assert.Contains("The next work for it starts it again", StoppingWords.Killing("billing@m1"), StringComparison.Ordinal);
    }
}
