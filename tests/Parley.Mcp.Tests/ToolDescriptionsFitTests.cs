using System.ComponentModel;
using System.Reflection;
using ModelContextProtocol.Server;
using Xunit;

namespace Parley.Mcp.Tests;

/// <summary>That every tool's description fits the budget a client may show of it.</summary>
/// <remarks>
/// <para>
/// A description is what a model reads to choose a tool and call it right, so one a client cuts loses its last sentences,
/// which are where the rules usually are. <c>parley_result</c> grew to about 2,030 characters with its to-dos (lens 3).
/// </para>
/// <para>
/// <b>2,048 is a safe budget, not a confirmed limit.</b> Claude Code's cut for a tool description could not be confirmed
/// from its documentation; 2,048 is held because it is the length a client is likeliest to choose and leaves every tool
/// room. Raise it only on evidence of what the clients in use show.
/// </para>
/// </remarks>
[Unit]
public sealed class ToolDescriptionsFitTests
{
    private const int Budget = 2048;

    public static TheoryData<string> Tools =>
    [
        .. typeof(ParleyTools).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .SelectMany(method => method.GetCustomAttributes<McpServerToolAttribute>())
            .Select(attribute => attribute.Name!),
    ];

    [Theory]
    [MemberData(nameof(Tools))]
    public void A_tool_description_fits_the_budget(string tool)
    {
        var method = typeof(ParleyTools).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Single(candidate => candidate.GetCustomAttributes<McpServerToolAttribute>().Any(attribute => attribute.Name == tool));
        var description = method.GetCustomAttribute<DescriptionAttribute>()!.Description.ReplaceLineEndings("\r\n");

        Assert.True(description.Length <= Budget, $"{tool}'s description is {description.Length} characters, past {Budget}");
    }
}
