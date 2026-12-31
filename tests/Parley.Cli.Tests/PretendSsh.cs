using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Parley.Setup;

namespace Parley.Cli.Tests;

/// <summary>SSH that is played: it answers as it is told, and an open connection listens on the ports it was given.</summary>
internal sealed class PretendSsh : ISsh
{
    /// <summary>What the other computer's part of <c>connect</c> comes to.</summary>
    public SshSaid Said { get; set; } = new(0, string.Empty, string.Empty);

    private int _made;

    /// <summary>What each connection that is opened ends with at once, or null while it stays open.</summary>
    public SshSaid? Refuses { get; set; }

    /// <summary>What happens while the other computer is asked, as when the password is waited for.</summary>
    public Func<Task> Meanwhile { get; set; } = () => Task.CompletedTask;

    /// <summary>What happens as a connection is about to be opened.</summary>
    public Action Opening { get; set; } = () => { };

    /// <summary>Whether every address shows the same fingerprint.</summary>
    public bool OneComputer { get; set; }

    /// <summary>What was sent to the other computer.</summary>
    public List<string> Sent { get; } = [];

    /// <summary>The connections that were opened.</summary>
    public List<Opened> Tunnels { get; } = [];

    /// <summary>An answer as Parley writes it, after a line that a sign-in prints.</summary>
    public static SshSaid Answer(AccessAnswer answer) =>
        new(0, $"Welcome to devbox\r\n{AccessHere.AnswerMark}{JsonSerializer.Serialize(answer, AccessHere.Shape)}\r\n", string.Empty);

    /// <summary>The closed half of every key it makes, as <c>ssh-keygen</c> writes one as far as Parley reads it.</summary>
    public static string ClosedHalf { get; } =
        $"-----BEGIN OPENSSH PRIVATE KEY-----\n{Convert.ToBase64String([.. "openssh-key-v1\0"u8, 0, 0, 0, 19, .. "ecdsa-sha2-nistp384"u8, 0, 0, 0, 8, .. "nistp384"u8, 0, 0, 0, 97, 4, .. new byte[96], 0, 0, 0, 4, 1, 2, 3, 4])}\n-----END OPENSSH PRIVATE KEY-----\n";

    /// <summary>The open half of every key it makes.</summary>
    public static string OpenHalf { get; } =
        $"ecdsa-sha2-nistp384 {Convert.ToBase64String([0, 0, 0, 19, .. "ecdsa-sha2-nistp384"u8, 0, 0, 0, 8, .. "nistp384"u8, 0, 0, 0, 97, 4, .. new byte[96]])} parley";

    /// <summary>How many keys were made.</summary>
    public int Made => _made;

    public async Task<string?> MakeKeyAsync(string file, CancellationToken cancellationToken)
    {
        _ = Interlocked.Increment(ref _made);
        await Task.Delay(50, cancellationToken);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, ClosedHalf);
        File.WriteAllText(file + ".pub", OpenHalf);

        return null;
    }

    public async Task<SshSaid> AskAsync(string account, string address, string input, TextWriter error, CancellationToken cancellationToken)
    {
        Sent.Add(input);
        await Meanwhile();

        return Said;
    }

    public Task<bool> IsSameAsync(string one, string other, CancellationToken cancellationToken) => Task.FromResult(OneComputer);

    public ITunnel Open(Connection to, string key)
    {
        Opening();
        var opened = new Opened(to, Refuses);

        lock (Tunnels)
        {
            Tunnels.Add(opened);
        }

        return opened;
    }

    internal sealed class Opened : ITunnel
    {
        private readonly TaskCompletionSource<SshSaid> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<TcpListener> _listeners = [];

        public Opened(Connection to, SshSaid? refuses)
        {
            To = to;

            if (refuses is not null)
            {
                _ended.SetResult(refuses);

                return;
            }

            foreach (var project in to.Opened)
            {
                _listeners.Add(new TcpListener(IPAddress.Loopback, project.Here));
                _listeners[^1].Start();
            }
        }

        public Connection To { get; }

        public Task<SshSaid> Ended => _ended.Task;

        public int Process => Environment.ProcessId;

        public void End(string error)
        {
            _listeners.ForEach(one => one.Dispose());
            _ = _ended.TrySetResult(new SshSaid(255, string.Empty, error));
        }

        public ValueTask DisposeAsync()
        {
            End("ended here");

            return ValueTask.CompletedTask;
        }
    }
}
