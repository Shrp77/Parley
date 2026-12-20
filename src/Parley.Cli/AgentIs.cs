using Parley.Core;

namespace Parley.Cli;

/// <summary>Where an agent this node starts is, and whether it runs (SPEC.md §14).</summary>
/// <param name="Identity">The checkout.</param>
/// <param name="Role">The name its machine has for it.</param>
/// <param name="Folder">Its folder in the Agents registry.</param>
/// <param name="Running">Whether this node has a process of it.</param>
/// <param name="Found">Whether this node has looked for that folder and found it, so a time it was missing is over.</param>
internal sealed record AgentIs(AgentIdentity Identity, string Role, string Folder, bool Running, bool Found);
