namespace Parley.Cli;

/// <summary>What starts Parley when the person signs in to this computer.</summary>
internal enum LogonEntry
{
    /// <summary>Nothing does.</summary>
    None,

    /// <summary>The broker's entry, which runs this machine's node too.</summary>
    Broker,

    /// <summary>The entry of the node alone, on a machine with no projects of its own.</summary>
    Node,
}
