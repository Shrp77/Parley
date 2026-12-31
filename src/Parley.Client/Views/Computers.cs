using System.Globalization;
using Parley.Client.Rendering;
using Parley.Core;

namespace Parley.Client.Views;

/// <summary>A piece of work that waits for memory on a computer.</summary>
/// <param name="Waiter">What its node said of it.</param>
/// <param name="Project">The project it is of, or null when no project this surface can read has it.</param>
/// <param name="Agent">The agent it is of, or null as well.</param>
public sealed record WorkWaiting(MemoryWaiter Waiter, string? Project, AgentName? Agent);

/// <summary>A computer that agents run on, and how its memory stands (SPEC.md §11.6).</summary>
/// <param name="Name">What agents' names call it.</param>
/// <param name="Projects">The projects with an agent there, in order.</param>
/// <param name="Report">What its node said, or null when none answered.</param>
/// <param name="Waiting">What waits there, in the order it is looked at: a small one may go before a large one that has no room.</param>
public sealed record Computer(string Name, IReadOnlyList<string> Projects, MemoryReport? Report, IReadOnlyList<WorkWaiting> Waiting)
{
    /// <summary>What it is, how much is left and who waits, in a few words: <c>Windows, 2 waiting</c>.</summary>
    public string Standing => Report switch
    {
        null => "not connected",
        { Count: MemoryCount.NotRead } => "memory not read",
        var said => $"{System(said)}, {(Waiting.Count > 0 ? $"{Waiting.Count} waiting" : Room(said) ? "room for new work" : "short of memory")}",
    };

    /// <summary>Whether work that starts now would not wait.</summary>
    /// <param name="report">The reading.</param>
    /// <returns>True also where nothing is ever held.</returns>
    public static bool Room(MemoryReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        return report.LeftBytes >= report.HoldBelowBytes;
    }

    /// <summary>The system, which follows from how it counts.</summary>
    /// <param name="report">The reading.</param>
    /// <returns>Its name.</returns>
    public static string System(MemoryReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        return report.Count == MemoryCount.Promised ? "Windows" : "Linux";
    }
}

/// <summary>The computers a surface can tell the person about.</summary>
public static class Computers
{
    /// <summary>Asks every project which computers its agents are on, and each of those how its memory stands.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="over">How far back the readings go.</param>
    /// <param name="cancellationToken">Cancels the calls.</param>
    /// <returns>The computers by name, and the projects that could not be read.</returns>
    /// <remarks>Several projects may reach one computer. Its node tells each the same, but whose work waits and what a repository's work takes only of that project's own.</remarks>
    public static async Task<(IReadOnlyList<Computer> All, IReadOnlyList<string> Unread)> ReadMemoryAsync(
        BrokerDirectory directory, TimeSpan over, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(directory);

        var asked = await Task.WhenAll(directory.Projects.Select(async project =>
        {
            var read = await BrokerDirectory.ReadAsync(async () =>
            {
                var broker = new BrokerClient(directory.ClientFor(project));
                var registry = await broker.RegistryAsync(cancellationToken).ConfigureAwait(false);
                var machines = registry
                    .Where(agent => !agent.Facilitator && agent.Status != AgentStatus.Retired && !PersonSeat.Is(agent.Name))
                    .Select(agent => agent.Name.Machine)
                    .Distinct(StringComparer.OrdinalIgnoreCase);

                return await Task.WhenAll(machines.Select(async machine => new Said(
                    machine, project.Name.Value, await broker.DescribeMemoryAsync(machine, over, cancellationToken).ConfigureAwait(false))))
                    .ConfigureAwait(false);
            }).ConfigureAwait(false);

            return (Project: project.Name.Value, read.Value, Failed: read.Problem is not null);
        })).ConfigureAwait(false);

        return (
            [
                .. asked.SelectMany(project => project.Value ?? [])
                    .GroupBy(said => said.Machine, StringComparer.OrdinalIgnoreCase)
                    .Select(Together)
                    .OrderBy(computer => computer.Name, StringComparer.OrdinalIgnoreCase),
            ],
            [.. asked.Where(project => project.Failed).Select(project => project.Project)]);
    }

    /// <summary>Has a computer forget what it measured of one kind of work.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="computer">The computer's name.</param>
    /// <param name="kind">The kind.</param>
    /// <param name="cancellationToken">Cancels the calls.</param>
    /// <returns>What came of it, for the person.</returns>
    public static async Task<string> ForgetKindAsync(
        BrokerDirectory directory, string computer, MemoryKind kind, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(kind);

        var (forgot, denied, silent) = (false, false, false);

        // Every project that reaches the computer reaches the same node, which forgets only what is of the project that asks.
        foreach (var project in directory.Projects)
        {
            var read = await BrokerDirectory.ReadAsync(() => new BrokerClient(directory.ClientFor(project))
                .ForgetMemoryAsync(computer, kind, cancellationToken)).ConfigureAwait(false);

            if (forgot = read.Value is true)
            {
                break;
            }

            denied |= read.Value is false;
            silent |= read.Value is null;
        }

        return (forgot, denied, silent) switch
        {
            (true, _, _) => $"{computer} forgot what {kind.Kind} takes in {kind.Repository}. It measures it again from the next run.",
            (_, true, false) => $"{computer} had already forgotten that.",

            // The one that said no may not have the repository, and the one that has it may be silent.
            (_, true, true) => $"{computer} forgot nothing. It may have forgotten that already, or the project of {kind.Repository} did not answer. If the kind is still listed, try again.",
            _ => $"{computer} did not answer. If the kind is still listed, try again when Parley runs there.",
        };
    }

    /// <summary>The computer to show first.</summary>
    /// <param name="all">The computers.</param>
    /// <param name="named">The one the person asked for, if any.</param>
    /// <param name="here">The one this surface runs on.</param>
    /// <returns>The one asked for, else where work has waited longest, else this one, else the first; null when there is none.</returns>
    public static Computer? Shown(IReadOnlyList<Computer> all, string? named, string here)
    {
        ArgumentNullException.ThrowIfNull(all);

        Computer? Called(string? name) => all.FirstOrDefault(one => string.Equals(one.Name, name, StringComparison.OrdinalIgnoreCase));

        return Called(named)
            ?? all.Where(one => one.Waiting.Count > 0).MinBy(one => one.Waiting.Min(work => work.Waiter.Since))
            ?? Called(here)
            ?? all.FirstOrDefault();
    }

    private static Computer Together(IGrouping<string, Said> of)
    {
        var reports = of.Select(said => said.Report).OfType<MemoryReport>().OrderByDescending(report => report.At).ToList();

        // Each project is told only of its own repositories, and one repository may be in several.
        var latest = reports.Count == 0 ? null : reports[0] with
        {
            Kinds =
            [
                .. reports.SelectMany(report => report.Kinds)
                    .DistinctBy(kind => (kind.Kind, kind.Repository))
                    .OrderByDescending(kind => kind.Known)
                    .ThenByDescending(kind => kind.SetsAsideBytes)
                    .ThenBy(kind => kind.Kind, StringComparer.Ordinal),
            ],
        };
        var whose = of
            .SelectMany(said => said.Report?.Waiting.Select(waiter => (said.Project, Waiter: waiter)) ?? [])
            .Where(said => said.Waiter.Agent.Length > 0)
            .ToList();

        return new Computer(
            of.Key,
            [.. of.Select(said => said.Project).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            latest,
            [
                .. (latest?.Waiting ?? []).Select(waiter =>
                {
                    var its = whose.FirstOrDefault(one => one.Waiter.Since == waiter.Since && one.Waiter.Kind == waiter.Kind && one.Waiter.Command == waiter.Command);

                    return new WorkWaiting(waiter, its.Project, AgentName.TryCreate(its.Waiter?.Agent, out var agent) ? agent : null);
                }),
            ]);
    }

    private sealed record Said(string Machine, string Project, MemoryReport? Report);
}

/// <summary>How a part of a computer's memory is drawn.</summary>
public enum MemoryPartKind
{
    /// <summary>Programs are working with it.</summary>
    InUse,

    /// <summary>Promised to programs that do not use it.</summary>
    Reserved,

    /// <summary>Counted as gone for work that has just started.</summary>
    SetAside,

    /// <summary>RAM that can be given out.</summary>
    Available,

    /// <summary>What new work can still get, or free swap.</summary>
    Left,
}

/// <summary>One part of a computer's memory.</summary>
/// <param name="Kind">How it is drawn.</param>
/// <param name="Name">What it is called.</param>
/// <param name="Says">What it is, in a sentence.</param>
/// <param name="Tenths">How much, in tenths of a GB, so that the parts add up to what is said of the whole.</param>
public sealed record MemoryPart(MemoryPartKind Kind, string Name, string Says, long Tenths)
{
    /// <summary>How much, as it is read.</summary>
    public string Amount => MemoryWords.Gb(Tenths);
}

/// <summary>A program, or several that are one thing to a person, and what they have reserved.</summary>
/// <param name="Name">What a person calls it.</param>
/// <param name="Says">What it is for.</param>
/// <param name="Bytes">What it has reserved.</param>
public sealed record ProgramShown(string Name, string Says, long Bytes);

/// <summary>What every surface says about a computer's memory.</summary>
public static class MemoryWords
{
    private const double TenthOfAGigabyte = (1L << 30) / 10.0;

    /// <summary>How many programs are shown.</summary>
    public const int ProgramsShown = 5;

    /// <summary>An amount with its unit.</summary>
    /// <param name="bytes">The amount.</param>
    /// <returns><c>7.6 GB</c></returns>
    public static string Amount(long bytes) => $"{MemoryHolds.Gigabytes(bytes)} GB";

    /// <summary>What the large number and its sentence leave out: what waits, and when it goes on.</summary>
    /// <param name="computer">The computer.</param>
    /// <returns>One or two sentences.</returns>
    public static string Lead(Computer computer)
    {
        ArgumentNullException.ThrowIfNull(computer);

        if (computer.Report is not { } report)
        {
            return $"{computer.Name} is not connected, so its memory can’t be read. Start Parley there.";
        }

        if (report.Count == MemoryCount.NotRead)
        {
            return "New work starts at once, even when memory is short.";
        }

        if (computer.Waiting.Count > 0)
        {
            var needs = computer.Waiting[0].Waiter.NeedsBytes;
            var waits = computer.Waiting.Count == 1 ? "1 piece of work waits. It" : $"{computer.Waiting.Count} pieces of work wait. The first";

            return report.LeftBytes >= needs
                ? $"{waits} goes on in a moment."
                : $"{waits} goes on by itself when {Amount(needs)} is left.";
        }

        return Computer.Room(report)
            ? "Nothing waits. New work starts at once."
            : $"Nothing waits, but new work would: less than {Amount(report.HoldBelowBytes)} is left.";
    }

    /// <summary>What was set aside for work just let through, or null when nothing was.</summary>
    /// <param name="report">The reading.</param>
    /// <returns>A sentence.</returns>
    public static string? SetAside(MemoryReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        return Tenths(report.SetAsideBytes) > 0
            ? $"{Amount(report.SetAsideBytes)} is set aside for work that has just started, until Parley has seen what it takes."
            : null;
    }

    /// <summary>The state, for the tag beside the number.</summary>
    /// <param name="computer">The computer.</param>
    /// <returns>A few words.</returns>
    public static string State(Computer computer)
    {
        ArgumentNullException.ThrowIfNull(computer);

        return computer.Waiting.Count > 0 ? $"{computer.Waiting.Count} waiting"
            : computer.Report is { Count: not MemoryCount.NotRead, HoldBelowBytes: > 0 } report ? Computer.Room(report) ? "Room for new work" : "New work waits"
            : "Work is never held here";
    }

    /// <summary>Whether what Task Manager calls available is what is reserved and unused together with what is left.</summary>
    /// <param name="report">The reading.</param>
    /// <returns>True on Windows with no page file to speak of: only then is there as much to promise as there is RAM.</returns>
    public static bool AddsUpToAvailable(MemoryReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        return LimitIsRam(report) && report.SetAsideBytes == 0 && report.AvailableBytes >= report.LeftBytes;
    }

    /// <summary>Whether this is Windows with no page file to speak of.</summary>
    /// <param name="report">The reading.</param>
    /// <returns>True when there is as much to promise as there is RAM.</returns>
    public static bool LimitIsRam(MemoryReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        return report.Count == MemoryCount.Promised && Math.Abs(report.LimitBytes - report.RamBytes) <= report.LimitBytes / 100;
    }

    /// <summary>The parts of the whole, in the order they are drawn.</summary>
    /// <param name="report">The reading.</param>
    /// <returns>The parts, none of them empty, which add up to the whole.</returns>
    public static IReadOnlyList<MemoryPart> Parts(MemoryReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (report.Count == MemoryCount.NotRead)
        {
            return [];
        }

        var aside = Tenths(report.SetAsideBytes);
        var left = Tenths(report.LeftBytes);
        List<MemoryPart> parts;

        if (report.Count == MemoryCount.Promised)
        {
            var reserved = Math.Max(0, Tenths(report.LimitBytes) - left - aside);
            var used = AddsUpToAvailable(report)
                ? Tenths(report.LimitBytes) - Tenths(report.AvailableBytes)
                : Tenths(report.RamBytes - report.AvailableBytes);

            used = Math.Clamp(used, 0, reserved);
            parts =
            [
                new(MemoryPartKind.InUse, "In use", "Programs are working with it now.", used),
                new(MemoryPartKind.Reserved, "Reserved, not in use", "Already promised to programs.", reserved - used),
                new(MemoryPartKind.SetAside, "Set aside", "For work that has just started.", aside),
                new(MemoryPartKind.Left, "Left to reserve", "What new work can still get.", left),
            ];
        }
        else
        {
            var available = Math.Min(Tenths(report.AvailableBytes), left + aside);
            var swap = left + aside - available;
            var fromSwap = Math.Max(0, aside - available);

            parts =
            [
                new(MemoryPartKind.InUse, "In use", "Programs are working with it now.", Math.Max(0, Tenths(report.RamBytes) - available)),
                new(MemoryPartKind.SetAside, "Set aside", "For work that has just started.", aside),
                new(MemoryPartKind.Available, "Available", "Memory that Linux can give out now.", available - (aside - fromSwap)),
                new(MemoryPartKind.Left, "Free swap", "Room on the disk that Linux can use as memory. It is slow.", swap - fromSwap),
            ];
        }

        return [.. parts.Where(part => part.Tenths > 0)];
    }

    /// <summary>Why the system's own tools show another number.</summary>
    /// <param name="report">The reading.</param>
    /// <returns>A heading and the sentences after it; null where nothing is read.</returns>
    public static (string Head, string Says)? Differs(MemoryReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var limit = Tenths(report.LimitBytes);
        var committed = Math.Max(0, limit - Tenths(report.LeftBytes) - Tenths(report.SetAsideBytes));

        return report.Count switch
        {
            MemoryCount.Promised => (
                "Why Task Manager looks different.",
                $"It shows {Amount(report.AvailableBytes)} as Available, but programs reserve memory before they use it, and Windows never promises more "
                + $"than it has. To check, open Task Manager, Performance, Memory, and look at Committed: {Plain(committed)}/{Plain(limit)} GB."),
            MemoryCount.AvailableAndSwap => (
                "How this is counted.",
                "Linux lets programs reserve more than there is, so Parley goes by what is available plus free swap: "
                + $"{Plain(Tenths(report.AvailableBytes))} + {Plain(Math.Max(0, Tenths(report.LeftBytes) + Tenths(report.SetAsideBytes) - Tenths(report.AvailableBytes)))} GB."),
            _ => null,
        };
    }

    /// <summary>What kind of work waits.</summary>
    /// <param name="waiter">The work.</param>
    /// <returns>The words, and whether they are a command to be drawn as one.</returns>
    public static (string Words, bool Command) Kind(MemoryWaiter waiter)
    {
        ArgumentNullException.ThrowIfNull(waiter);

        return !waiter.Command ? ("the agent itself, to start or go on", false)
            : waiter.Kind.Length > 0 ? (waiter.Kind, true)

            // Nothing names a container or a helper agent to the node, because it measures neither.
            : ("a container, a helper agent or a heavy command", false);
    }

    /// <summary>How a computer's memory stands, for a surface that has only words.</summary>
    /// <param name="computer">The computer.</param>
    /// <param name="now">Now, or null for the system's.</param>
    /// <param name="clock">The zone, or null for this machine's.</param>
    /// <returns>A line each, the most needed first.</returns>
    public static IReadOnlyList<string> Lines(Computer computer, DateTimeOffset? now = null, PersonClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(computer);

        List<string> lines = [];

        if (computer.Report is { Count: not MemoryCount.NotRead } report)
        {
            lines.Add($"{Amount(report.LeftBytes)} is left for new work, of {Amount(report.LimitBytes)}.");
            lines.Add(Lead(computer));
            lines.AddRange(SetAside(report) is { } aside ? [aside] : []);
            lines.AddRange(report.HoldBelowBytes > 0 ? [$"New work waits when less than {Amount(report.HoldBelowBytes)} is left. Work that Parley has measured can wait at another amount."] : ["Work is never held here."]);
            lines.Add(string.Join("; ", Parts(report).Select(part => $"{part.Name.ToLowerInvariant()} {part.Amount}")) is { Length: > 0 } parts
                ? char.ToUpperInvariant(parts[0]) + parts[1..] + "."
                : string.Empty);
        }
        else
        {
            lines.Add(Lead(computer));
        }

        for (var at = 0; at < computer.Waiting.Count; at++)
        {
            var (waiter, project, agent) = computer.Waiting[at];
            var who = agent is { } known ? $"{known.Role} in {project}" : "Work of a project not known here";

            lines.Add($"{at + 1}. {who}: {Kind(waiter).Words}, since {LocalTime.ShortMoment(waiter.Since, clock, now)}. {Expects(waiter)}.");
        }

        return lines;
    }

    /// <summary>What a kind of work usually takes, for a surface that has only words.</summary>
    /// <param name="kind">The kind.</param>
    /// <param name="needed">How many times it must be measured.</param>
    /// <returns>One line.</returns>
    public static string Takes(MemoryKind kind, int needed)
    {
        ArgumentNullException.ThrowIfNull(kind);

        return $"{kind.Kind} in {kind.Repository}: {(kind.Known ? string.Empty : "a guess, ")}{Amount(kind.SetsAsideBytes)}. {Measured(kind, needed)}.";
    }

    /// <summary>What a piece of waiting work is expected to take.</summary>
    /// <param name="waiter">The work.</param>
    /// <returns>A sentence with no full stop.</returns>
    public static string Expects(MemoryWaiter waiter)
    {
        ArgumentNullException.ThrowIfNull(waiter);

        return waiter.Learnt ? $"Usually takes {Amount(waiter.ExpectsBytes)}" : $"{Amount(waiter.ExpectsBytes)} is set aside for it, a guess";
    }

    /// <summary>How often a kind was measured.</summary>
    /// <param name="kind">The kind.</param>
    /// <param name="needed">How many times it takes.</param>
    /// <returns><c>Measured in its last 10 runs</c>, or <c>Measured 2 of 3 times</c> while it is a guess.</returns>
    public static string Measured(MemoryKind kind, int needed)
    {
        ArgumentNullException.ThrowIfNull(kind);

        return kind.Known ? $"Measured in its last {kind.Runs} runs" : $"Measured {kind.Runs} of {needed} times";
    }

    /// <summary>The programs that have reserved the most, as a person knows them.</summary>
    /// <param name="holders">What the node said.</param>
    /// <returns>At most <see cref="ProgramsShown"/>, the largest first.</returns>
    public static IReadOnlyList<ProgramShown> Programs(IReadOnlyList<MemoryHolder> holders)
    {
        ArgumentNullException.ThrowIfNull(holders);

        return
        [
            .. holders
                .Select(holder => (Holder: holder, As: Known(holder.Program)))
                .GroupBy(one => one.As.Name, StringComparer.OrdinalIgnoreCase)
                .Select(group => new ProgramShown(
                    group.Key,
                    group.All(one => one.Holder.OfAnAgent) ? "Started by Parley’s agents"
                        : group.Any(one => one.Holder.OfAnAgent) ? "Some started by Parley’s agents"
                        : group.First().As.Says,
                    group.Sum(one => one.Holder.Bytes)))
                .OrderByDescending(program => program.Bytes)
                .Take(ProgramsShown),
        ];
    }

    /// <summary>What is reserved by everything that is not shown.</summary>
    /// <param name="report">The reading.</param>
    /// <param name="shown">The programs shown.</param>
    /// <returns>A sentence, or null when it cannot be told.</returns>
    public static string? Others(MemoryReport report, IReadOnlyList<ProgramShown> shown)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(shown);

        var rest = report.LimitBytes - report.LeftBytes - report.SetAsideBytes - shown.Sum(program => program.Bytes);

        return report.Count == MemoryCount.Promised && Tenths(rest) > 0
            ? $"The other {Amount(rest)} is Windows itself and many smaller programs. Closing a program gives back what it reserved."
            : null;
    }

    /// <summary>Tenths of a GB as they are read.</summary>
    /// <param name="tenths">The amount.</param>
    /// <returns><c>7.6 GB</c></returns>
    internal static string Gb(long tenths) => $"{Plain(tenths)} GB";

    /// <summary>An amount in whole tenths of a GB.</summary>
    /// <param name="bytes">The amount.</param>
    /// <returns>The tenths.</returns>
    public static long Tenths(long bytes) => (long)Math.Round(bytes / TenthOfAGigabyte, MidpointRounding.AwayFromZero);

    private static string Plain(long tenths) => (tenths / 10.0).ToString("0.0", CultureInfo.InvariantCulture);

    // By file name, because that is all a node sends. One not here is shown by its own name.
    private static (string Name, string Says) Known(string program) => program.ToUpperInvariant() switch
    {
        "VMMEMWSL" or "VMMEM" or "WSLSERVICE" => ("Linux on Windows (WSL)", "Containers and Linux programs"),
        "PODMAN" or "DOCKER" or "DOCKERD" or "COM.DOCKER.BACKEND" => ("Containers", "Podman or Docker"),
        "MSMPENG" => ("Antivirus", "Checks files for viruses"),
        "OPERA" => ("Opera", "Web browser"),
        "CHROME" => ("Chrome", "Web browser"),
        "MSEDGE" => ("Edge", "Web browser"),
        "FIREFOX" => ("Firefox", "Web browser"),
        "BRAVE" => ("Brave", "Web browser"),
        "MSEDGEWEBVIEW2" => ("Edge WebView", "Web pages inside other programs"),
        "CLAUDE" => ("Claude", "Sessions somebody opened"),
        "DOTNET" or "MSBUILD" or "VBCSCOMPILER" or "TESTHOST" => (".NET build tools", "They can stay ready after a build"),
        "DEVENV" => ("Visual Studio", "Code editor"),
        "CODE" => ("Visual Studio Code", "Code editor"),
        "NODE" => ("Node.js", "Runs JavaScript programs"),
        "EXPLORER" => ("Windows Explorer", "The desktop and folders"),
        _ => (program, "Program"),
    };
}
