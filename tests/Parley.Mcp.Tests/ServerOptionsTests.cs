using Xunit;

namespace Parley.Mcp.Tests;

/// <summary>
/// Reading what this server is launched with, beyond who it is: the responder, and what it is not given.
/// </summary>
/// <remarks>
/// <para>
/// Worth testing despite being a handful of string reads, because this is the only code in the
/// server that runs before anything can report a problem through the protocol. A mistake here
/// does not surface as a wrong answer; it surfaces as a server the client says nothing about.
/// </para>
/// <para>
/// Who it is comes from the checkout and the registry (<see cref="OneAdapterTests"/>). Here it starts in a folder that
/// does not exist, outside any repository, so it finds no launch configuration, writes nothing and reads no file.
/// </para>
/// </remarks>
[Unit]
public sealed class ServerOptionsTests
{
    private static readonly string Nowhere =
        Path.Combine(Path.GetTempPath(), "parley-nowhere-" + Guid.NewGuid().ToString("N"), "deeper");

    private static Func<string, string?> Env(params (string Name, string Value)[] set)
    {
        var map = set.ToDictionary(e => e.Name, e => e.Value, StringComparer.Ordinal);

        // A root of its own, so no read can reach the machine running the suite.
        map.TryAdd(Parley.Configuration.ProjectManifest.PathVariable, Nowhere);

        return name => map.TryGetValue(name, out var value) ? value : null;
    }

    [Fact]
    public void A_folder_with_no_launch_configuration_starts_with_no_name_and_says_why()
    {
        var options = ServerOptions.Read(Env(), Nowhere);

        Assert.NotNull(options.NotEnrolled);
        Assert.Contains("parley enroll", options.NotEnrolled, StringComparison.Ordinal);
        Assert.Null(options.Workspace);
    }

    [Fact]
    public void The_variables_an_old_entry_set_are_not_read()
    {
        // FR-004: nothing an entry sets can name the agent or say where it connects.
        var options = ServerOptions.Read(
            Env(
                (Parley.Configuration.LaunchConfiguration.OldAgentVariable, "orders"),
                (Parley.Configuration.LaunchConfiguration.OldProjectVariable, "acme"),
                (Parley.Core.BrokerEndpoint.Variable, "http://127.0.0.1:51707"),
                ("PARLEY_WORKSPACE", "/src/o")),
            Nowhere);

        Assert.NotNull(options.NotEnrolled);
        Assert.Null(options.Workspace);
    }

    [Fact]
    public void The_responder_defaults_rather_than_being_required()
    {
        // §11.3 makes attribution a MUST on every message, so there has to be something to
        // record when the launch configuration says nothing.
        var options = ServerOptions.Read(Env(), Nowhere);

        Assert.False(string.IsNullOrWhiteSpace(options.ResponderModel));
    }

    [Fact]
    public void The_responder_is_taken_from_the_environment_when_set()
    {
        var options = ServerOptions.Read(Env((ServerOptions.ResponderVariable, "some-model-9")), Nowhere);

        Assert.Equal("some-model-9", options.ResponderModel);
    }

    [Theory]
    [InlineData("parley:broker")]
    [InlineData("PARLEY:Broker")]
    [InlineData("parley:anything")]
    public void A_responder_claiming_the_reserved_namespace_is_refused(string claimed)
    {
        // §11.3 reserves this namespace and makes refusing an adapter that claims it a MUST,
        // so the broker refuses every message such a server would send. Caught here, the
        // launch fails with the reason; missed here, the server starts perfectly and then
        // fails every operation — reporting a launch-configuration fault to the model, which
        // can do nothing about it.
        var ex = Assert.Throws<InvalidOperationException>(() => ServerOptions.Read(
            Env((ServerOptions.ResponderVariable, claimed)), Nowhere));

        Assert.Contains(ServerOptions.ResponderVariable, ex.Message, StringComparison.Ordinal);
        Assert.Contains("11.3", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_sweep_interval_is_not_the_adapters_to_set()
    {
        // This process does not read the interval, so there is no test of its parsing here.
        //
        // The sweep enforces every deadline in SPEC.md §6, and a deployment that ran twenty of
        // them -- one per adapter, each on its own cadence -- would have twenty answers to "how
        // often are deadlines checked" and no way to see any of them. There is one, in the
        // broker, and the variable is read there.
        Assert.DoesNotContain(
            typeof(ServerOptions).GetProperties(),
            p => p.Name.Contains("Tick", StringComparison.Ordinal));
    }

    [Fact]
    public void The_adapter_names_no_variable_an_old_entry_set()
    {
        // The variables an entry from before the registry set are recognised in a file and refused there
        // (LaunchConfiguration.IsOld). A constant for one here would be documentation that the adapter reads it, and
        // ReadmeTests would then demand every page describe it as a setting.
        var named = typeof(ServerOptions)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToList();

        foreach (var old in new[] { "PARLEY_AGENT", "PARLEY_PROJECT", "PARLEY_BROKER", "PARLEY_WORKSPACE", "PARLEY_OWNS" })
        {
            Assert.DoesNotContain(old, named);
        }
    }
}
