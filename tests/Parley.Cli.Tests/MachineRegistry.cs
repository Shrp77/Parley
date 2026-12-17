using System.Text.Json.Nodes;
using Parley.Core;

namespace Parley.Cli.Tests;

/// <summary>
/// Writes and reads a machine's Agents registry (<c>node.json</c>, SPEC.md §4.1.2) in the shape its reader reads, for
/// tests of what is written into it.
/// </summary>
/// <remarks>
/// Written whole and by hand rather than through Parley.Setup's writer, so a test of that writer cannot pass because the
/// fixture made the same mistake. Linked into Parley.Terminal.Tests, as the other fixtures here are.
/// </remarks>
internal static class MachineRegistry
{
    /// <summary>Enrols one agent in a registry file, keeping any other agents already in it.</summary>
    /// <param name="path">The registry file.</param>
    /// <param name="identity">The agent's identity.</param>
    /// <param name="name">Its role on this machine.</param>
    /// <param name="workspace">The folder holding its <c>.mcp.json</c>.</param>
    /// <param name="projects">Each project it is included in, with its line there or null.</param>
    public static void Enrol(
        string path, AgentIdentity identity, string name, string workspace, params (string Project, string? Owns)[] projects)
    {
        var root = File.Exists(path) ? (JsonObject)JsonNode.Parse(File.ReadAllText(path))! : [];

        if (root["agents"] is not JsonObject agents)
        {
            agents = [];
            root["agents"] = agents;
        }

        var inclusions = new JsonObject();

        foreach (var (project, owns) in projects)
        {
            inclusions[project] = owns is null ? new JsonObject() : new JsonObject { ["owns"] = owns };
        }

        agents[identity.ToString()] = new JsonObject
        {
            ["name"] = name,
            ["command"] = "claude",
            ["workspace"] = workspace,
            ["projects"] = inclusions,
        };

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, root.ToJsonString());
    }

    /// <summary>Includes an enrolled agent in a project, replacing its inclusion there.</summary>
    /// <param name="path">The registry file.</param>
    /// <param name="identity">The agent.</param>
    /// <param name="project">The project.</param>
    /// <param name="broker">Where the project is reached by address, or null for this machine's own project.</param>
    /// <param name="owns">Its line there, or null.</param>
    public static void Include(string path, AgentIdentity identity, string project, string? broker, string? owns = null)
    {
        var root = (JsonObject)JsonNode.Parse(File.ReadAllText(path))!;
        var inclusion = new JsonObject();

        if (owns is not null)
        {
            inclusion["owns"] = owns;
        }

        if (broker is not null)
        {
            inclusion["broker"] = broker;
        }

        root["agents"]![identity.ToString()]!["projects"]![project] = inclusion;
        File.WriteAllText(path, root.ToJsonString());
    }

    /// <summary>The line a registry holds for an agent in one project.</summary>
    /// <param name="path">The registry file.</param>
    /// <param name="identity">The agent.</param>
    /// <param name="project">The project.</param>
    /// <returns>The line, or null when there is none.</returns>
    public static string? OwnsIn(string path, AgentIdentity identity, string project) =>
        Inclusion(path, identity, project)?["owns"]?.GetValue<string>();

    /// <summary>Whether a registry includes an agent in a project.</summary>
    /// <param name="path">The registry file.</param>
    /// <param name="identity">The agent.</param>
    /// <param name="project">The project.</param>
    /// <returns>True when it does.</returns>
    public static bool Includes(string path, AgentIdentity identity, string project) =>
        Inclusion(path, identity, project) is not null;

    private static JsonObject? Inclusion(string path, AgentIdentity identity, string project) =>
        JsonNode.Parse(Read(path))?["agents"]?[identity.ToString()]?["projects"]?[project] as JsonObject;

    // Tests read this while the broker they started writes it, and a read that meets the writer is refused as in use. That says
    // nothing about what is written, so it is tried again; and it shares the file, so that it never refuses the writer.
    private static string Read(string path)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);

        while (true)
        {
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(file);

                return reader.ReadToEnd();
            }
            catch (IOException) when (File.Exists(path) && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(20);
            }
        }
    }
}
