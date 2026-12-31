using System.Text.Json;
using System.Text.RegularExpressions;
using Parley.Configuration;
using Parley.Core;
using Parley.Setup;

namespace Parley.Cli;

/// <summary>What ending this computer's own connections came to.</summary>
/// <param name="Code">The exit code.</param>
/// <param name="Computers">The names of the computers they led to. A person may have given an address, and access is kept by name.</param>
internal sealed record EndedConnections(int Code, IReadOnlyList<string> Computers);

/// <summary><c>parley connect you@devbox</c>: this computer reaches the projects of another one from now on (feature 082).</summary>
/// <param name="ssh">This computer's SSH, or null when it has none.</param>
/// <param name="registry">This machine's Agents registry, beside which connections are kept.</param>
/// <param name="projects">Reads the projects this machine describes. One may be made while a password is waited for.</param>
/// <param name="output">Where to report.</param>
/// <param name="error">Where to say what is wrong.</param>
/// <remarks>
/// <b>Nothing is recorded before every step has worked</b>: the other computer has given access, and a project of it has answered through a connection
/// made with Parley's own key. The node keeps the connection open afterwards (<see cref="ConnectionKeeper"/>); this command does not stay.
/// </remarks>
internal sealed partial class ConnectCommand(
    ISsh? ssh, string registry, Func<IReadOnlyList<ProjectSettings>> projects, TextWriter output, TextWriter error)
{
    internal const string Grammar =
        "parley connect <account>@<computer>\n"
        + "       parley connect --list\n"
        + "       parley connect --remove <computer>";

    private const int Usage = 64, NoHost = 68, Unavailable = 69, CannotCreate = 73;

    private readonly string _file = Connections.Beside(registry);

    /// <summary>Whether a project answers at an address: why it does not, or null.</summary>
    internal Func<string, string, CancellationToken, Task<string?>> Answers { get; init; } = Connections.UnreachableAsync;

    /// <summary>Whether SSH of this machine's node runs for a key.</summary>
    internal Func<string, bool> Holds { get; init; } = ConnectionKeeper.IsHeld;

    /// <summary>What starts Parley when the person signs in to this computer.</summary>
    internal Func<LogonEntry> EntryHere { get; init; } = AutostartCommand.EntryHere;

    /// <summary>How long a new connection has to open.</summary>
    internal TimeSpan OpensWithin { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>How long the node has to let go of a connection that is no longer recorded.</summary>
    internal TimeSpan LetsGoWithin { get; init; } = 3 * ServeCommand.WatchInterval;

    /// <summary>How long a Ctrl+C has to arrive here before a failure is explained (<see cref="Interruption"/>).</summary>
    internal TimeSpan InterruptedWithin { get; init; } = Interruption.Late;

    /// <summary>How long the node has to open it once it is recorded.</summary>
    internal TimeSpan KeptWithin { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Connects to a computer, or brings what is known of it up to date.</summary>
    /// <param name="typed">The account and the computer, as typed.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>The exit code.</returns>
    public async Task<int> ConnectAsync(string typed, CancellationToken cancellationToken)
    {
        if (!Connections.TryReadTarget(typed, out var account, out var address))
        {
            return await FailAsync(
                Usage, $"'{Inert.Line(typed)}' does not say an account and a computer. For example: parley connect you@devbox").ConfigureAwait(false);
        }

        if (ssh is null)
        {
            return await FailAsync(Unavailable, SshWords.NotHere).ConfigureAwait(false);
        }

        if (!Connections.TryRead(_file, out var known, out var unread))
        {
            return await FailAsync(CannotCreate, Inert.Line(unread)).ConfigureAwait(false);
        }

        // Another account has other projects, and the agents here would lose the ones they are in.
        if (known.FirstOrDefault(one => Same(one, address) && !IsAs(one, account)) is { } other)
        {
            return await FailAsync(Unavailable, OtherAccount(other)).ConfigureAwait(false);
        }

        var key = Connections.KeyOf(_file, address);
        var (open, made, unmade) = await KeyAsync(key, cancellationToken).ConfigureAwait(false);

        if (unmade is not null)
        {
            return await FailUnlessInterruptedAsync(CannotCreate, $"The key for {address} cannot be used: {Inert.Line(unmade)}", cancellationToken).ConfigureAwait(false);
        }

        await output.WriteLineAsync($"Asking {address} for access. It may ask for {account}'s password there, which Parley does not see.").ConfigureAwait(false);

        var said = await ssh.AskAsync(account, address, $"{MachineName.Current}\n{open}\n", error, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryReadAnswer(said.Output, out var answer))
        {
            // Nobody was let in, so nothing there can hold the key. A mistyped name would leave one here each time.
            if (made && said.Code == 255)
            {
                try
                {
                    using var held = await Connections.HoldAsync(_file, cancellationToken).ConfigureAwait(false);

                    // Another connect may have been let in with it meanwhile.
                    if (Connections.TryRead(_file, out var now, out _) && !now.Any(one => Same(one, address)) && IsStill(key, open))
                    {
                        DeleteKey(key);
                    }
                }
                catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
                {
                    // It opens nothing, and the next try uses it.
                }
            }

            return await FailUnlessInterruptedAsync(
                said.Code == 255 ? NoHost : Unavailable,
                said.Code == 255
                    ? SshWords.Why(said, account, address)
                    : ConnectWords.NoAnswer(address, account, BuildIdentity.Version),
                cancellationToken).ConfigureAwait(false);
        }

        if (answer.Problem is { } problem)
        {
            return await FailAsync(CannotCreate, $"{address} gave no access. {Inert.Line(problem)}").ConfigureAwait(false);
        }

        if (answer.Protocol != ProtocolVersion.Current)
        {
            return await FailAsync(
                Unavailable,
                ConnectWords.TwoVersions(answer.Computer, answer.Version, BuildIdentity.Version)).ConfigureAwait(false);
        }

        // Parley there refuses this by itself; one that does not would be recorded under the name of this computer.
        if (string.Equals(answer.Computer, MachineName.Current, StringComparison.OrdinalIgnoreCase))
        {
            return await FailAsync(CannotCreate, ConnectWords.OneName(MachineName.Current)).ConfigureAwait(false);
        }

        if (answer.Projects.Count == 0)
        {
            return await FailAsync(Unavailable, $"Parley has no project on {answer.Computer} in the account {account}. Projects belong to the account that Parley runs in there. "
                + $"If that is another one, connect as that one: parley connect <account>@{address}. If there is no project yet, make one there, and connect again.").ConfigureAwait(false);
        }

        // The same computer at a new address: its ports here come along, because the agents here know it by them.
        var old = known.FirstOrDefault(one => !Same(one, address) && IsCalled(one, answer.Computer));
        var moves = old is not null && !known.Any(one => Same(one, address)) && await ssh.IsSameAsync(old.Address, address, cancellationToken).ConfigureAwait(false);

        Connection? Before(IEnumerable<Connection> all) => all.FirstOrDefault(one => Same(one, address) || (moves && Same(one, old!.Address)));

        if (old is not null && (!moves || !IsAs(old, account)))
        {
            return await FailUnlessInterruptedAsync(Unavailable, moves ? OtherAccount(old) : Namesake(old), cancellationToken).ConfigureAwait(false);
        }

        var spoken = known.SelectMany(one => one.Projects).Select(project => project.Here).Concat(Connections.PortsToldOf(registry).Select(one => one.Port)).ToHashSet();
        var trial = new Connection(answer.Computer, address, account, [.. answer.Projects.Select(project =>
        {
            var port = Connections.FreePort(spoken);
            _ = spoken.Add(port);

            return new ConnectedProject(project.Name, project.Port, port);
        })]);
        var (failed, silent) = await CheckAsync(trial, key, cancellationToken).ConfigureAwait(false);

        if (failed is not null)
        {
            return await FailUnlessInterruptedAsync(Unavailable, failed, cancellationToken).ConfigureAwait(false);
        }

        var lost = await LostAsync(Before(known), silent, cancellationToken).ConfigureAwait(false);
        Connection? connection = null, before = null, namesake = null;
        var taken = false;
        string? stayed = null;
        List<Connection> others = [];

        try
        {
            // Chosen from what the file holds now. A password may have been waited for since it was read, and another connection made meanwhile.
            await Connections.ChangeAsync(
                _file,
                now =>
                {
                    before = Before(now);
                    others = [.. now.Where(one => one != before)];
                    namesake = others.FirstOrDefault(one => IsCalled(one, answer.Computer)) ?? (before is null || IsAs(before, account) ? null : before);

                    // A removal, or a connect that was refused, may have deleted it since it was tried.
                    taken = !IsStill(key, open);

                    if (namesake is not null || taken)
                    {
                        return now;
                    }

                    connection = new Connection(answer.Computer, address, account, Ports(answer.Projects, before, others, lost));

                    return [.. others, connection];
                },
                cancellationToken,
                all => stayed = DeleteUnused(before, all)).ConfigureAwait(false);
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            return await FailAsync(CannotCreate, $"The connection could not be kept: {Inert.Line(refused.Message)}").ConfigureAwait(false);
        }

        if (namesake is null && taken)
        {
            return await FailAsync(Unavailable, $"The key for {address} was deleted while this connected, by another `parley connect`. Connect again.").ConfigureAwait(false);
        }

        if (connection is null)
        {
            return await FailAsync(Unavailable, namesake == before ? OtherAccount(namesake!) : Namesake(namesake!)).ConfigureAwait(false);
        }

        if (before is not null && !Same(before, address))
        {
            _ = await ConnectionKeeper.LetGoAsync(Connections.KeyOf(_file, before.Address), LetsGoWithin, cancellationToken).ConfigureAwait(false);
            await SayStayedAsync(stayed).ConfigureAwait(false);
        }

        await SayAsync(connection, before, others, answer.Projects, key, cancellationToken).ConfigureAwait(false);

        return 0;
    }

    /// <summary>Says which computers this one connects to.</summary>
    /// <returns>Whether there is any.</returns>
    public async Task<bool> ListAsync()
    {
        if (!Connections.TryRead(_file, out var known, out var unread))
        {
            await error.WriteLineAsync(Inert.Line(unread)).ConfigureAwait(false);
        }

        foreach (var one in known)
        {
            await output.WriteLineAsync(
                $"This computer connects to {one.Computer}, as {one.Account}@{one.Address}: {string.Join(", ", one.Projects.Select(project => project.Name))}").ConfigureAwait(false);
        }

        return known.Count > 0;
    }

    /// <summary>Ends a connection from here.</summary>
    /// <param name="computer">The computer's name or address.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>What it came to, or null when this computer does not connect to it.</returns>
    public async Task<EndedConnections?> RemoveAsync(string computer, CancellationToken cancellationToken)
    {
        List<Connection> gone = [];
        List<string?> stayed = [];

        try
        {
            if (!Connections.TryRead(_file, out var known, out var unread))
            {
                return new EndedConnections(await FailAsync(CannotCreate, Inert.Line(unread)).ConfigureAwait(false), []);
            }

            bool Named(Connection one) => Same(one, computer) || string.Equals(one.Computer, computer, StringComparison.OrdinalIgnoreCase);

            gone = [.. known.Where(Named)];

            if (gone.Count == 0)
            {
                return null;
            }

            await Connections.ChangeAsync(
                _file,
                now =>
                {
                    gone = [.. now.Where(Named)];

                    return [.. now.Where(one => !Named(one))];
                },
                cancellationToken,
                all => stayed = [.. gone.Select(one => DeleteUnused(one, all))]).ConfigureAwait(false);
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            return new EndedConnections(
                await FailAsync(CannotCreate, $"The connection could not be ended: {Inert.Line(refused.Message)}").ConfigureAwait(false), Names(gone));
        }

        // Another removal was first.
        if (gone.Count == 0)
        {
            return null;
        }

        foreach (var one in gone)
        {
            var closed = await ConnectionKeeper.LetGoAsync(Connections.KeyOf(_file, one.Address), LetsGoWithin, cancellationToken).ConfigureAwait(false);

            await output.WriteLineAsync(
                $"This computer no longer connects to {one.Computer}. Agents here can no longer reach its projects. If you connect again, add each of them again.\n"
                + $"{one.Computer} still has the key on its list. To take it off, run this on {one.Computer}: parley connect --remove {MachineName.Current}").ConfigureAwait(false);

            if (!closed)
            {
                await output.WriteLineAsync($"Parley on this computer has not closed the connection to {one.Computer} yet. It does so as soon as it can.")
                    .ConfigureAwait(false);
            }
        }

        foreach (var key in stayed)
        {
            await SayStayedAsync(key).ConfigureAwait(false);
        }

        return new EndedConnections(0, Names(gone));
    }

    private static IReadOnlyList<string> Names(IEnumerable<Connection> connections) => [.. connections.Select(one => one.Computer)];

    // One connect at a time makes or judges a key. Two that made one at the same moment could leave halves that do not fit.
    private async Task<(string Open, bool Made, string? Problem)> KeyAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            using var held = await Connections.HoldAsync(_file, cancellationToken).ConfigureAwait(false);

            if (File.Exists(key) && File.Exists(key + ".pub"))
            {
                var open = await File.ReadAllTextAsync(key + ".pub", cancellationToken).ConfigureAwait(false);

                // A full disk or a crash can leave half of one, which would be refused there each time.
                if (GivenAccess.IsPair(await File.ReadAllTextAsync(key, cancellationToken).ConfigureAwait(false), open))
                {
                    return (open.Trim(), false, null);
                }
            }

            DeleteKey(key);

            return await ssh!.MakeKeyAsync(key, cancellationToken).ConfigureAwait(false) is { } unmade
                ? (string.Empty, false, unmade)
                : ((await File.ReadAllTextAsync(key + ".pub", cancellationToken).ConfigureAwait(false)).Trim(), true, null);
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            return (string.Empty, false, refused.Message);
        }
    }

    /// <summary>Reads what the other computer answered.</summary>
    /// <param name="said">What it printed. A sign-in may print lines of its own first, and one without an end stands before the answer.</param>
    /// <param name="answer">The answer.</param>
    /// <returns>Whether there is one, and every value in it can be one.</returns>
    internal static bool TryReadAnswer(string said, out AccessAnswer answer)
    {
        answer = null!;

        if (said.Length >= Ssh.MostRead)
        {
            return false;
        }

        // From the end, because a sign-in prints first. A line may hold words of its own around the answer.
        foreach (var line in said.Split('\n').Reverse())
        {
            var end = line.LastIndexOf('}') + 1;

            for (var at = line.LastIndexOf(Begins, StringComparison.Ordinal); at >= 0; at = at == 0 ? -1 : line.LastIndexOf(Begins, at - 1, StringComparison.Ordinal))
            {
                if (at + AccessHere.AnswerMark.Length < end && TryParse(line[(at + AccessHere.AnswerMark.Length)..end], out answer))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private const string Begins = AccessHere.AnswerMark + "{";

    private static bool TryParse(string json, out AccessAnswer answer)
    {
        answer = null!;

        try
        {
            var read = StrictJson.Parse(json).Deserialize<AccessAnswer>(AccessHere.Shape);

            if (read is not { Version: not null, Protocol: not null, Projects: { Count: <= GivenAccess.MostPorts } all }
                || !Numbers().IsMatch(read.Version) || !Numbers().IsMatch(read.Protocol) || !GivenAccess.IsComputer(read.Computer)
                || read.Problem?.Length > 1000
                || all.Any(project => project is null || !ProjectName.IsValid(project.Name) || !Connections.IsPort(project.Port))
                || all.DistinctBy(project => project.Name, StringComparer.Ordinal).Count() != all.Count)
            {
                return false;
            }

            answer = read;

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // The port it had here, for the agents that were told of it. Then the one it has there, which is easier to follow,
    // when it is one of Parley's: the other computer does not choose what answers here at any other address. Then any. A project that is not there now keeps its place after the others: it may be back, and its agents here know it by that port.
    private List<ConnectedProject> Ports(
        IReadOnlyList<ProjectHere> there, Connection? before, IReadOnlyList<Connection> others, IReadOnlySet<int> lost)
    {
        var had = (before?.Projects ?? []).ToDictionary(project => project.Name, project => project.Here, StringComparer.Ordinal);
        var own = projects().Select(project => Uri.TryCreate(project.Endpoint, UriKind.Absolute, out var at) ? at.Port : 0).ToHashSet();

        // Agents here look at the last of them for a project of theirs, also after its connection was removed.
        var taken = others.SelectMany(one => one.Projects).Select(project => project.Here).Concat(had.Values).Concat(own)
            .Concat(Connections.PortsToldOf(registry).Select(one => one.Port)).ToHashSet();
        List<ConnectedProject> given = [];

        // A project of this computer has it, whose agents would be told of the other one's.
        bool IsLost(int port) => lost.Contains(port) || own.Contains(port);

        foreach (var project in there)
        {
            var here = had.TryGetValue(project.Name, out var kept) && !IsLost(kept) ? kept
                : Connections.IsOfParley(project.Port) && !taken.Contains(project.Port) && Connections.IsFree(project.Port) ? project.Port
                : Connections.FreePort(taken);

            _ = taken.Add(here);
            given.Add(new ConnectedProject(project.Name, project.Port, here));
        }

        foreach (var project in Away(before, there).Take(GivenAccess.MostPorts - given.Count))
        {
            var here = IsLost(project.Here) ? Connections.FreePort(taken) : project.Here;

            _ = taken.Add(here);
            given.Add(project with { Here = here });
        }

        return given;
    }

    // The ports here that another program, or the system, has taken since. A port is another program's when it is in use, the project does not answer there though it
    // does through the trial, and it is not the node's own SSH that holds it, which may be slow to see that it was cut off.
    private async Task<HashSet<int>> LostAsync(Connection? before, IReadOnlyList<string> silent, CancellationToken cancellationToken)
    {
        HashSet<int> lost = [];

        if (before is null)
        {
            return lost;
        }

        var held = Holds(Connections.KeyOf(_file, before.Address)) ? before.Opened.ToHashSet() : [];

        foreach (var project in before.Projects.Where(project => !silent.Contains(project.Name) && !held.Contains(project)))
        {
            if (Connections.IsReserved(project.Here)
                || (Connections.IsListening(project.Here) && await Answers(project.Address, project.Name, cancellationToken).ConfigureAwait(false) is not null))
            {
                _ = lost.Add(project.Here);
            }
        }

        return lost;
    }

    private static IEnumerable<ConnectedProject> Away(Connection? before, IReadOnlyList<ProjectHere> there) =>
        (before?.Projects ?? []).ExceptBy(there.Select(project => project.Name), project => project.Name, StringComparer.Ordinal);

    private static bool IsAs(Connection one, string account) => string.Equals(one.Account, account, StringComparison.OrdinalIgnoreCase);

    private static string OtherAccount(Connection one) =>
        $"This computer connects to {one.Computer} as {one.Account} already, and to one account of a computer at a time. To use another one, run "
        + $"`parley connect --remove {one.Address}`, connect again, and add the agents here again.";

    private static string Namesake(Connection one) =>
        $"This computer connects to one called {one.Computer} already, as {one.Account}@{one.Address}, and this one shows another fingerprint. If it is another computer, give "
        + $"one of them another name. If it is the same one, installed again, run `parley connect --remove {one.Address}`, connect again, and add its agents here again.";

    // Only with the lock held, or a connect could record a connection whose key goes the next moment.
    // Gives the file of a key that could not be deleted. The record is gone by then, so that is said and nothing is undone.
    private string? DeleteUnused(Connection? one, IReadOnlyList<Connection> all)
    {
        if (one is null || all.Any(other => Same(other, one.Address)))
        {
            return null;
        }

        var key = Connections.KeyOf(_file, one.Address);

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                DeleteKey(key);

                return null;
            }
            catch (Exception busy) when (busy is IOException or UnauthorizedAccessException)
            {
                // Windows refuses it while SSH reads the file to sign in, which takes a moment.
                if (attempt == 20)
                {
                    return File.Exists(key) ? key : key + ".pub";
                }

                Thread.Sleep(50);
            }
        }
    }

    private async Task SayStayedAsync(string? key)
    {
        if (key is not null)
        {
            await error.WriteLineAsync($"The old key could not be deleted, because another program uses it. Nothing here uses it any more. Delete it yourself: {key}")
                .ConfigureAwait(false);
        }
    }

    private static bool IsStill(string key, string open) =>
        File.Exists(key) && File.Exists(key + ".pub") && File.ReadAllText(key + ".pub").Trim() == open;

    // Why it does not work, or the projects that do not answer now. The ports are for this alone, because the node may hold the recorded ones already.
    private async Task<(string? Problem, IReadOnlyList<string> Silent)> CheckAsync(Connection connection, string key, CancellationToken cancellationToken)
    {
        var tunnel = ssh!.Open(connection, key);
        await using var ends = tunnel.ConfigureAwait(false);
        using var late = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        late.CancelAfter(OpensWithin);

        try
        {
            while (!tunnel.Ended.IsCompleted && !Connections.IsListening(connection.Projects[0].Here))
            {
                await Task.Delay(100, late.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ($"{connection.Computer} gave access, but the connection did not open. Connect again.", []);
        }

        if (tunnel.Ended.IsCompleted)
        {
            return (SshWords.Why(await tunnel.Ended.ConfigureAwait(false), connection.Account, connection.Address, byKey: true, justGiven: true), []);
        }

        var answered = await Task.WhenAll(connection.Projects.Select(async project =>
            (project.Name, Problem: await Answers(project.Address, project.Name, cancellationToken).ConfigureAwait(false)))).ConfigureAwait(false);
        var silent = answered.Where(one => one.Problem is not null).Select(one => one.Name).ToList();

        if (silent.Count == answered.Length)
        {
            return ($"{connection.Computer} gave access, but none of its projects answers. If Parley is not running on {connection.Computer}, start it there with `parley broker start`. "
                + $"If it is, the SSH server of {connection.Computer} may refuse to pass connections on: its settings (sshd_config) must not say AllowTcpForwarding no. "
                + $"After a change to them, restart that server. Then connect again.", []);
        }

        if (silent.Count > 0)
        {
            await output.WriteLineAsync($"Not answering now: {string.Join(", ", silent)}. It is connected all the same.").ConfigureAwait(false);
        }

        return (null, silent);
    }

    private async Task SayAsync(
        Connection connection, Connection? before, IReadOnlyList<Connection> others, IReadOnlyList<ProjectHere> there, string key,
        CancellationToken cancellationToken)
    {
        Connection? Doubled(string name) => others.FirstOrDefault(one => one.Projects.Any(theirs => theirs.Name == name));

        // A name that two connections reach is refused until an address says which.
        string Enroll(string name) => $"parley enroll <folder> --into {name}"
            + (Doubled(name) is null ? string.Empty : $" --broker {connection.Projects.First(one => one.Name == name).Address}");

        // A node joins a project name at one address (MachineNode), so agents here cannot be in both.
        var told = Connections.PortsToldOf(registry);
        string Which(string name) =>
            others.FirstOrDefault(one => one.Projects.Any(theirs => theirs.Name == name && told.Contains((name, theirs.Here)))) is { } holder
                ? $": agents here are in the project of that name on {holder.Computer}, and all agents of this computer must be in the same one of the two. "
                    + $"To move them to this one, run this for each of them: {Enroll(name)}"
                : Doubled(name) is { } other
                    ? $": {other.Computer} has a project of that name too. Agents here can be in one of the two, not in both. To add one to this one: {Enroll(name)}"
                    : string.Empty;

        await output.WriteLineAsync(ConnectWords.Connected(connection.Computer)).ConfigureAwait(false);

        foreach (var project in there)
        {
            var clash = projects().Any(one => one.Name.Value == project.Name) ? ": agents here cannot join it, because this computer has a project of that name"
                : Which(project.Name);
            var added = before is not null && !before.Projects.Any(one => one.Name == project.Name);

            await output.WriteLineAsync(
                $"  {project.Name}{(added ? ", new" : string.Empty)}{clash}").ConfigureAwait(false);
        }

        if (Away(before, there).Select(project => project.Name).ToList() is { Count: > 0 } away)
        {
            await output.WriteLineAsync(
                $"{connection.Computer} does not have these now: {string.Join(", ", away)}. Agents here that are in one reach it again when it is back and you have connected again.")
                .ConfigureAwait(false);
        }

        foreach (var project in connection.Projects
            .Where(project => before?.Projects.FirstOrDefault(one => one.Name == project.Name) is { } had && had.Here != project.Here).Select(project => project.Name)
            .Where(project => !projects().Any(one => one.Name.Value == project)))
        {
            await output.WriteLineAsync(
                $"The port that led to {project} is no longer free, so it has a new one. Add each agent here that is in it again: {Enroll(project)}")
                .ConfigureAwait(false);
        }

        // One of the same name may be another computer's, so whose agents they are is the person's to say.
        foreach (var project in connection.Projects
            .Where(project => there.Any(one => one.Name == project.Name) && before?.Projects.Any(one => one.Name == project.Name && one.Here != project.Here) is not true)
            .Where(project => !projects().Any(one => one.Name.Value == project.Name))
            .Where(project => told.Any(one => one.Project == project.Name && one.Port != project.Here
                && !others.Any(other => other.Projects.Any(theirs => theirs.Here == one.Port)))).Select(project => project.Name))
        {
            await output.WriteLineAsync(
                $"Agents here look for a project called {project} at another port. If this is the one they are in, add each of them again: "
                + Enroll(project)).ConfigureAwait(false);
        }

        using var late = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        late.CancelAfter(KeptWithin);

        try
        {
            while (!ConnectionKeeper.IsKept(key) || !Connections.IsListening(connection.Projects[0].Here))
            {
                await Task.Delay(200, late.Token).ConfigureAwait(false);
            }

            await output.WriteLineAsync(EntryHere() is not LogonEntry.None ? ConnectWords.Kept : ConnectWords.KeptWhileItRuns(ToStart(LogonEntry.None)))
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && ConnectionKeeper.IsKept(key))
        {
            await output.WriteLineAsync("Parley on this computer is opening it now. That can take half a minute.").ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await output.WriteLineAsync(ConnectWords.NotKept(ToStart(EntryHere()))).ConfigureAwait(false);
        }
    }

    /// <summary>The command that has Parley run here, now and at every sign-in.</summary>
    /// <param name="entry">What starts it at sign-in now.</param>
    /// <returns>The command.</returns>
    /// <remarks><b>Never one entry beside the other</b>: the broker runs a node, and a computer has one (SPEC.md 4.1.2). Two would each be told to start the same agents.</remarks>
    private string ToStart(LogonEntry entry) => entry switch
    {
        LogonEntry.Broker => "parley broker start",
        LogonEntry.None when projects().Count > 0 => "parley autostart install --hidden",
        _ => ConnectWords.KeepCommand,
    };

    // For what SSH or one of its programs said: the Ctrl+C that ended it is not a failure to explain.
    private async Task<int> FailUnlessInterruptedAsync(int code, string why, CancellationToken cancellationToken)
    {
        await Task.Delay(InterruptedWithin, cancellationToken).ConfigureAwait(false);

        return await FailAsync(code, why).ConfigureAwait(false);
    }

    private async Task<int> FailAsync(int code, string why)
    {
        await error.WriteLineAsync(why).ConfigureAwait(false);

        return code;
    }

    private static void DeleteKey(string key)
    {
        foreach (var half in new[] { key, key + ".pub" }.Where(File.Exists))
        {
            File.Delete(half);
        }
    }

    private static bool IsCalled(Connection one, string computer) => string.Equals(one.Computer, computer, StringComparison.OrdinalIgnoreCase);

    private static bool Same(Connection one, string address) => string.Equals(one.Address, address, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\A[0-9]{1,6}(?:\.[0-9]{1,6}){1,3}(?:[-+][A-Za-z0-9.+-]{1,60})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Numbers();
}
