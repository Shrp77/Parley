namespace Parley.Core;

/// <summary>What a broker said about itself when it was asked what it speaks (SPEC.md §10.2 <c>implements</c>).</summary>
/// <param name="Protocol">The protocol version it speaks.</param>
/// <param name="BrokerVersion">The build serving it, or empty when it did not say.</param>
/// <param name="StoreProblems">How its store differs from the shape that build expects; empty when it matches.</param>
/// <param name="Hosted">The agents that end with its process, whatever project or broker each works for.</param>
/// <remarks>
/// <para>
/// <b>Several things, not one.</b> The protocol says whether a surface and a broker can talk. It cannot say
/// whether the programs on a machine are from one release, or whether the file the broker serves has what that release
/// added to it. A broker that cannot name its build or its store's shape leaves both empty, which reads as
/// "not said" and never as "fine".
/// </para>
/// <para>
/// <b>Who it runs is what its process knows, not what its registry says</b> (SPEC.md §14). The registry forgets a turn when a
/// node joins again, and never lists an agent here that works for a project another broker serves.
/// </para>
/// </remarks>
public sealed record BrokerIdentity(
    string Protocol, string BrokerVersion, IReadOnlyList<string> StoreProblems, IReadOnlyList<HostedAgent> Hosted);
