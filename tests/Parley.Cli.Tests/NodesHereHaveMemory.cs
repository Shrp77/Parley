using System.Runtime.CompilerServices;

namespace Parley.Cli.Tests;

/// <summary>Keeps a node these tests run from holding its starts because the machine running the suite is short of memory.</summary>
internal static class NodesHereHaveMemory
{
    [ModuleInitializer]
    internal static void Fix() => MemoryGate.ReadByDefault = static () => null;
}
