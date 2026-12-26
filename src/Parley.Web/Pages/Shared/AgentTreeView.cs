using Parley.Core;

namespace Parley.Web.Pages.Shared;

/// <summary>One agent in the tree of agents.</summary>
/// <param name="Name">Who it is.</param>
/// <param name="State">What it is doing, in words.</param>
public sealed record AgentTreeEntry(AgentName Name, string State);

/// <summary>What the settings page's tree of agents is drawn from: who a new conversation is addressed to.</summary>
/// <remarks>Grouped by machine with the person's own group first, named by role alone since the group says the machine.</remarks>
/// <param name="Entries">The agents.</param>
public sealed record AgentTreeView(IReadOnlyList<AgentTreeEntry> Entries);
