using System.Text.Json;
using Parley.Client.Rendering;
using Parley.Core;
using Parley.Setup;

namespace Parley.Cli;

/// <summary>A project another computer may reach, and the port of its broker here.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Port">Its port.</param>
internal sealed record ProjectHere(string Name, int Port);

/// <summary>What this computer answers one that connects.</summary>
/// <param name="Version">The version of Parley here.</param>
/// <param name="Protocol">The protocol it speaks.</param>
/// <param name="Computer">This computer's name.</param>
/// <param name="Projects">The projects that may be reached now.</param>
/// <param name="Problem">Why no access was given, or null.</param>
internal sealed record AccessAnswer(string Version, string Protocol, string Computer, IReadOnlyList<ProjectHere> Projects, string? Problem = null);

/// <summary>
/// <c>parley connect --accept</c>, <c>--list</c> and <c>--remove</c>, on the computer the projects are on: who may reach them from
/// elsewhere (feature 082).
/// </summary>
/// <remarks>
/// <b><c>--accept</c> is run by the other computer over SSH</b>, signed in as this account with its password, so whoever runs it may do anything
/// the account may. It gives a key far less than that: Parley's own ports. With no project here there is nothing to give, and nothing is written.
/// </remarks>
internal static class AccessHere
{
    /// <summary>Writes the key of the computer that asks, and answers with what it may reach.</summary>
    internal const string AcceptFlag = "--accept";

    /// <summary>Says which computers were given access.</summary>
    internal const string ListFlag = "--list";

    /// <summary>Takes a computer's access back.</summary>
    internal const string RemoveFlag = "--remove";

    /// <summary>The options only <c>parley connect</c> takes.</summary>
    internal static readonly string[] OwnOptions = [AcceptFlag, ListFlag, RemoveFlag];

    /// <summary>What the line of the answer begins with, because a sign-in may print lines of its own before it.</summary>
    internal const string AnswerMark = "parley-connect ";

    /// <summary>The most that is read of what the other computer sends: a name and a key.</summary>
    private const int MostRead = 4096;

    private const int DataError = 65;
    private const int CannotCreate = 73;

    /// <summary>How the answer is written.</summary>
    internal static readonly JsonSerializerOptions Shape = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Gives the computer that asks access to the projects here.</summary>
    /// <param name="input">Its name on one line and the open half of its key on the next.</param>
    /// <param name="keys">Where keys are kept.</param>
    /// <param name="lockFile">What is held while they change.</param>
    /// <param name="projects">The projects this computer describes.</param>
    /// <param name="output">Where the answer goes.</param>
    /// <param name="error">Where to say what is wrong.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The exit code. 0 also when access could not be given: why is in the answer.</returns>
    /// <remarks>With nothing to read it says nothing, because the other computer's words run this twice where it is found twice
    /// (<see cref="Ssh.Accepts"/>).</remarks>
    internal static async Task<int> AcceptAsync(
        TextReader input, KeysFile keys, string lockFile, IReadOnlyList<ProjectSettings> projects, TextWriter output, TextWriter error,
        CancellationToken cancellationToken)
    {
        var read = new char[MostRead];
        var length = await input.ReadBlockAsync(read, cancellationToken).ConfigureAwait(false);

        if (length == 0)
        {
            return 0;
        }

        var lines = new string(read, 0, length).Split('\n');

        if (length == MostRead || lines.Length < 2 || !GivenAccess.IsComputer(lines[0].TrimEnd('\r')) || !GivenAccess.TryReadKey(lines[1], out var key))
        {
            await error.WriteLineAsync("This is run by `parley connect` on another computer. It was not given a computer's name and a key.").ConfigureAwait(false);

            return DataError;
        }

        var (here, from) = (Reachable(projects), lines[0].TrimEnd('\r'));
        string? problem = null;

        if (string.Equals(from, MachineName.Current, StringComparison.OrdinalIgnoreCase))
        {
            // Agents are told apart by their computer's name.
            problem = ConnectWords.OneName(MachineName.Current);
        }
        else if (here.Count > 0)
        {
            problem = await ChangedAsync(
                keys, held => GivenAccess.Give(held, key, from, [.. here.Select(project => project.Port)], DateOnly.FromDateTime(DateTime.Now)),
                lockFile, cancellationToken).ConfigureAwait(false);
        }

        var answer = new AccessAnswer(BuildIdentity.Version, ProtocolVersion.Current, MachineName.Current, problem is null ? here : [], problem);
        await output.WriteLineAsync(AnswerMark + JsonSerializer.Serialize(answer, Shape)).ConfigureAwait(false);

        return 0;
    }

    /// <summary>Says which computers were given access, since when, and to which projects.</summary>
    /// <param name="keys">Where keys are kept.</param>
    /// <param name="projects">The projects this computer describes.</param>
    /// <param name="output">Where to say it.</param>
    /// <param name="error">Where to say what is wrong.</param>
    /// <returns>The exit code.</returns>
    internal static async Task<int> ListAsync(KeysFile keys, IReadOnlyList<ProjectSettings> projects, TextWriter output, TextWriter error)
    {
        IReadOnlyList<AccessGiven> given;

        try
        {
            given = GivenAccess.List(keys.Read());
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync(Refused(keys, refused)).ConfigureAwait(false);

            return CannotCreate;
        }

        if (given.Count == 0)
        {
            await output.WriteLineAsync("No other computer was given access to Parley here.").ConfigureAwait(false);

            return 0;
        }

        var names = Reachable(projects).ToDictionary(project => project.Port, project => project.Name);

        foreach (var one in given)
        {
            var since = one.Since is { } day ? $", since {LocalTime.DayMonthYear(new DateTimeOffset(day.ToDateTime(new TimeOnly(12, 0))))}" : string.Empty;
            var may = one.Ports.Where(names.ContainsKey).Select(port => names[port]).Order(StringComparer.Ordinal).ToList();

            await output.WriteLineAsync($"{one.Computer}{since}: {(may.Count > 0 ? string.Join(", ", may) : "no project that is still here")}").ConfigureAwait(false);
        }

        await output.WriteLineAsync("To take it back: parley connect --remove <computer>").ConfigureAwait(false);

        return 0;
    }

    /// <summary>Takes a computer's access back, once this computer's own connection to it was looked at.</summary>
    /// <param name="ended">What ending that connection came to, or null when there was none.</param>
    /// <param name="typed">What the person typed: its name, or its address.</param>
    /// <param name="keys">Where keys are kept.</param>
    /// <param name="lockFile">What is held while they change.</param>
    /// <param name="output">Where to say it.</param>
    /// <param name="error">Where to say what is wrong.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The exit code. Never 0 while access was found and not taken back, or could not be looked up.</returns>
    /// <remarks>
    /// Two computers may connect to each other. Then both are ended, and each is said. One that fails does not keep the other from it.
    /// <b>Access that cannot be looked up is never taken for none</b>: somebody who lost the other computer would think it shut out.
    /// The command that is said then has its name, because its address leads nowhere once the connection is gone.
    /// </remarks>
    internal static async Task<int> RemoveAsWellAsync(
        EndedConnections? ended, string typed, KeysFile keys, string lockFile, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (ended is null)
        {
            return await RemoveAsync(typed, keys, lockFile, output, error, cancellationToken).ConfigureAwait(false);
        }

        var names = ended.Computers.Append(typed).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var code = ended.Code;

        try
        {
            var given = GivenAccess.List(keys.Read()).Select(one => one.Computer).ToHashSet(StringComparer.OrdinalIgnoreCase);
            names = [.. names.Where(given.Contains)];
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            foreach (var name in ended.Computers.DefaultIfEmpty(typed).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                await error.WriteLineAsync(
                    $"{Inert.Line(name)} may still be able to connect to this computer. {Refused(keys, refused)} "
                    + $"To take its access back: parley connect --remove {Inert.Line(name)}").ConfigureAwait(false);
            }

            return code == 0 ? CannotCreate : code;
        }

        foreach (var name in names)
        {
            var taken = await RemoveAsync(name, keys, lockFile, output, error, cancellationToken).ConfigureAwait(false);
            code = code == 0 ? taken : code;
        }

        return code;
    }

    /// <summary>Takes a computer's access back.</summary>
    /// <param name="computer">Its name.</param>
    /// <param name="keys">Where keys are kept.</param>
    /// <param name="lockFile">What is held while they change.</param>
    /// <param name="output">Where to say it.</param>
    /// <param name="error">Where to say what is wrong.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The exit code: 1 when it had none.</returns>
    /// <remarks>A connection that is open already stays open, because the server looks at a key only as somebody signs in. So it is said. Parley never touches a person's own
    /// keys, and one of those on the other computer opens the whole account here, so that is said too: somebody who lost it would think it shut out.</remarks>
    internal static async Task<int> RemoveAsync(
        string computer, KeysFile keys, string lockFile, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var taken = 0;

        if (await ChangedAsync(keys, held => GivenAccess.Take(held, computer, out taken), lockFile, cancellationToken).ConfigureAwait(false) is { } problem)
        {
            await error.WriteLineAsync(problem).ConfigureAwait(false);

            return CannotCreate;
        }

        if (taken == 0)
        {
            await error.WriteLineAsync($"No computer called {Inert.Line(computer)} has access here. `parley connect --list` says who has.").ConfigureAwait(false);

            return 1;
        }

        await output.WriteLineAsync(
            $"{Inert.Line(computer)} can no longer connect with the key that Parley made. If it is connected now, it stays connected until this computer restarts. "
            + "To end that now, restart this computer.\n"
            + $"Only that key was taken away. Did you lose {Inert.Line(computer)}, and does it have an SSH key of your own that signs in here? Then whoever has it can still sign in "
            + $"as you. Take the line of that key out of {Inert.Line(keys.Path)} too, before you restart.").ConfigureAwait(false);

        return 0;
    }

    /// <summary>The projects that a tunnel to this computer reaches: those whose broker listens on it alone, on a port that the other one takes.</summary>
    /// <param name="projects">What it describes.</param>
    /// <returns>Their names and ports, by name.</returns>
    internal static IReadOnlyList<ProjectHere> Reachable(IReadOnlyList<ProjectSettings> projects) =>
    [
        .. projects
            .Where(project => Uri.TryCreate(project.Endpoint, UriKind.Absolute, out var at) && at.IsLoopback && Connections.IsPort(at.Port))
            .Select(project => new ProjectHere(project.Name.Value, new Uri(project.Endpoint).Port))
            .OrderBy(project => project.Name, StringComparer.Ordinal)
            .Take(GivenAccess.MostPorts),
    ];

    // Why it could not be changed, or null.
    private static async Task<string?> ChangedAsync(
        KeysFile keys, Func<byte[], byte[]> change, string lockFile, CancellationToken cancellationToken)
    {
        try
        {
            await keys.ChangeAsync(change, lockFile, cancellationToken).ConfigureAwait(false);

            return null;
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            return Refused(keys, refused);
        }
    }

    private static string Refused(KeysFile keys, Exception refused) => keys.OfAdministrators && refused is UnauthorizedAccessException
        ? "Only an administrator can see or change who may connect here. Open Terminal (Admin) and run this again."
        : $"The file that says who may connect here cannot be used: {Inert.Line(refused.Message)}";
}
