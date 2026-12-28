using System.Text.Json;
using Parley.Configuration;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>That why a settings file cannot be read says where, and never what is written there.</summary>
/// <remarks>
/// The reason is shown on the person's screens, on another machine's too, and such a file holds other servers' API keys. The
/// runtime's own message quotes the file from a word that is not a literal (review, lens 2, PR #179).
/// </remarks>
[Integration]
public sealed class ABrokenFileIsNeverQuotedTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("parley-never-quoted").FullName;

    public static TheoryData<string> Broken =>
    [
        """{ "mcpServers": { "other": { "env": { "KEY": tok_hunter2 } } } }""",
        """{ "mcpServers": { "other": { "disabled": tru, "env": { "KEY": "hunter2" } } } }""",
        """{ "mcpServers": { "other": { "disabled": falsehunter2 } } }""",
        """{ "mcpServers": { "other": { "env": { "KEY": nhunter2 } } } }""",
        """{ "mcpServers": { "other": { "env": { "KEY": hunter2 } } } }""",
        """{ "mcpServers": { "other": { "env": { "KEY": 'hunter2' } } } }""",
        """{ "mcpServers": { "other": { "env": { "KEY": "hunter2 } } } }""",
        """{ "mcpServers": { "other": { "env": { "KEY": 1hunter2 } } } }""",
        """{ "mcpServers": { "other": { "env": { "hunter2": 1, "hunter2": 2 } } } }""",
        """{ "mcpServers": {} } hunter2""",
    ];

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Theory]
    [MemberData(nameof(Broken))]
    public void Neither_way_of_parsing_quotes_the_file(string text)
    {
        foreach (var parse in new Action[] { () => _ = StrictJson.Parse(text), () => StrictJson.Document(text).Dispose() })
        {
            var refused = Assert.Throws<JsonException>(parse);

            Assert.DoesNotContain("hunter2", refused.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Where_it_went_wrong_is_said_as_an_editor_counts_it()
    {
        var refused = Assert.Throws<JsonException>(() => StrictJson.Parse("{\n  \"a\": tru\n}"));

        Assert.Equal(StrictJson.NotJsonAt(2, 11), refused.Message);
        Assert.DoesNotContain("tru", refused.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Broken))]
    public void A_runners_own_file_is_said_to_be_unreadable_without_a_word_of_it(string text)
    {
        var file = Path.Combine(_root, "mcp_config.json");

        File.WriteAllText(file, text);

        var problem = RunnerServers.Problem(file);

        Assert.NotNull(problem);
        Assert.DoesNotContain("hunter2", problem.Detail ?? string.Empty, StringComparison.Ordinal);
    }
}
