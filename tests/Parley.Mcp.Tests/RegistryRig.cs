using System.Text.Json.Nodes;
using Parley.Configuration;
using Parley.Core;

namespace Parley.Mcp.Tests;

/// <summary>
/// A machine's root in a temporary folder: its Agents registry and the checkouts it names (SPEC.md §4.1.2).
/// </summary>
/// <remarks>
/// <para>
/// The registry is written whole from what the test holds, in the shape the reader reads, rather than through
/// Parley.Setup's writer, which this project may not reference, as the adapter may not.
/// </para>
/// <para>
/// <see cref="Variables"/> names this root and nothing else, so nothing here can read the registry of the machine running
/// the suite. A child process is given the same two variables and has every other <c>PARLEY_</c> variable cleared.
/// </para>
/// </remarks>
internal sealed class RegistryRig : IDisposable
{
    private readonly JsonObject _agents = [];

    /// <summary>The machine's root.</summary>
    public string Root { get; } =
        Path.Combine(Path.GetTempPath(), "parley-rig-" + Guid.NewGuid().ToString("N"));

    /// <summary>The registry file.</summary>
    public string Registry => Path.Combine(Root, NodeCatalogue.DefaultFileName);

    /// <summary>The variables an adapter on this machine reads.</summary>
    public Func<string, string?> Variables => name => name switch
    {
        NodeCatalogue.PathVariable => Registry,
        ProjectManifest.PathVariable => Root,
        _ => null,
    };

    public RegistryRig() => Directory.CreateDirectory(Root);

    /// <summary>Makes a checkout: a repository folder holding a one-entry <c>.mcp.json</c> with a new identity.</summary>
    /// <param name="folder">Its folder's name under the root.</param>
    /// <param name="entry">The <c>mcpServers</c> object, when a test wants another shape.</param>
    /// <returns>Its folder and identity.</returns>
    public (string Folder, AgentIdentity Identity) Checkout(string folder, string? entry = null)
    {
        var path = Path.Combine(Root, "checkouts", folder);
        var identity = AgentIdentity.Mint();

        Directory.CreateDirectory(Path.Combine(path, ".git"));
        File.WriteAllText(
            Path.Combine(path, LaunchConfiguration.FileName),
            $$"""{ "mcpServers": {{entry ?? """{ "parley": { "command": "parley-mcp" } }"""}}, "{{LaunchConfiguration.IdentityMember}}": "{{identity}}" }""");

        return (path, identity);
    }

    /// <summary>Enrols a checkout under a name, in no project yet.</summary>
    /// <param name="identity">Its identity.</param>
    /// <param name="name">Its role.</param>
    /// <param name="workspace">The folder the registry says it is in.</param>
    public void Enrol(AgentIdentity identity, string name, string workspace)
    {
        _agents[identity.ToString()] = new JsonObject
        {
            ["name"] = name,
            ["command"] = "claude",
            ["workspace"] = workspace,
            ["projects"] = new JsonObject(),
        };

        Save();
    }

    /// <summary>Includes an enrolled agent in a project, or changes its inclusion there.</summary>
    /// <param name="identity">Which agent.</param>
    /// <param name="project">The project.</param>
    /// <param name="broker">Its address, or null for this machine's own project file to say.</param>
    /// <param name="owns">The agent's line there, or null.</param>
    public void Include(AgentIdentity identity, string project, string? broker, string? owns = null)
    {
        var inclusion = new JsonObject();

        if (owns is not null)
        {
            inclusion["owns"] = owns;
        }

        if (broker is not null)
        {
            inclusion["broker"] = broker;
        }

        Projects(identity)[project] = inclusion;
        Save();
    }

    /// <summary>Gives an enrolled agent a new name, keeping its inclusions.</summary>
    /// <param name="identity">Which agent.</param>
    /// <param name="name">Its new role.</param>
    public void Rename(AgentIdentity identity, string name)
    {
        ((JsonObject)_agents[identity.ToString()]!)["name"] = name;
        Save();
    }

    /// <summary>Says an enrolled agent is in another folder, as <c>parley enroll .</c> does there, keeping its inclusions.</summary>
    /// <param name="identity">Which agent.</param>
    /// <param name="workspace">Its new folder.</param>
    public void Move(AgentIdentity identity, string workspace)
    {
        ((JsonObject)_agents[identity.ToString()]!)["workspace"] = workspace;
        Save();
    }

    /// <summary>Withdraws an agent from one project on this machine.</summary>
    /// <param name="identity">Which agent.</param>
    /// <param name="project">The project.</param>
    public void Withdraw(AgentIdentity identity, string project)
    {
        Projects(identity).Remove(project);
        Save();
    }

    /// <summary>Names a project on this machine, with its broker's address, as <c>project.json</c> holds it.</summary>
    /// <param name="project">The project.</param>
    /// <param name="endpoint">Its broker's address.</param>
    public void Name(string project, string endpoint)
    {
        var name = ProjectName.Create(project);

        ProjectFolder.Write(Root, new ProjectSettings(name, ProjectFolder.StoreFor(Root, name), endpoint, null));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Under the temporary path and named for a GUID.
        }
    }

    private JsonObject Projects(AgentIdentity identity) =>
        (JsonObject)((JsonObject)_agents[identity.ToString()]!)["projects"]!;

    private void Save()
    {
        var written = new JsonObject { ["agents"] = _agents.DeepClone() }.ToJsonString();
        var staged = Registry + ".new";

        // Renamed into place, as the registry's own writer does, so a watcher never reads half a file.
        File.WriteAllText(staged, written);
        File.Move(staged, Registry, overwrite: true);
    }
}
