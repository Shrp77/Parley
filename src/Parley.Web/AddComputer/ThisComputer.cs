using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Win32;
using Parley.Core;
using Parley.Setup;

namespace Parley.Web.AddComputer;

/// <summary>Whether a computer can be signed in to over SSH.</summary>
public enum SshState
{
    /// <summary>It can.</summary>
    On,

    /// <summary>Nothing answers.</summary>
    Off,

    /// <summary>Something answers, and it may not be this computer's own.</summary>
    Unclear,
}

/// <summary>The computer this console and its brokers run on, as the page for adding another one has to know it (feature 083).</summary>
/// <remarks>A test puts another in its place.</remarks>
public class ThisComputer
{
    private static readonly TimeSpan Within = TimeSpan.FromSeconds(2);

    /// <summary>Its name, as agents' names have it.</summary>
    public virtual string Name => MachineName.Current;

    /// <summary>The account the console runs in, which is the person's.</summary>
    public virtual string Account => Environment.UserName;

    /// <summary>The name other computers of the network find it by. A Mac gives its own with <c>.local</c> after it.</summary>
    public virtual string Host => System == ComputerSystem.Mac && !Environment.MachineName.Contains('.', StringComparison.Ordinal)
        ? Environment.MachineName + ".local"
        : Environment.MachineName;

    /// <summary>Its system.</summary>
    public virtual ComputerSystem System =>
        OperatingSystem.IsWindows() ? ComputerSystem.Windows : OperatingSystem.IsMacOS() ? ComputerSystem.Mac : ComputerSystem.Linux;

    /// <summary>Whether its list of keys is one that only an administrator may change.</summary>
    public virtual bool KeysNeedAdministrator => KeysFile.OfThisAccount().OfAdministrators;

    /// <summary>Looks whether SSH is on. It asks this computer alone, and signs in to nothing.</summary>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>What it found.</returns>
    public virtual async Task<SshState> LookForSshAsync(CancellationToken cancellationToken)
    {
        using var late = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        late.CancelAfter(Within);

        try
        {
            using var client = new TcpClient(AddressFamily.InterNetwork);
            await client.ConnectAsync(IPAddress.Loopback, 22, late.Token).ConfigureAwait(false);

            var begins = new byte[64];
            var read = await client.GetStream().ReadAtLeastAsync(begins, 4, throwOnEndOfStream: false, late.Token).ConfigureAwait(false);
            var said = Encoding.ASCII.GetString(begins, 0, read);

            // A Linux inside Windows may answer at the same address. Windows' own says so, and is a service.
            return !said.StartsWith("SSH-", StringComparison.Ordinal) ? SshState.Unclear
                : !OperatingSystem.IsWindows() || said.Contains("Windows", StringComparison.OrdinalIgnoreCase) || HasService() ? SshState.On
                : SshState.Unclear;
        }
        catch (SocketException)
        {
            return SshState.Off;
        }
        catch (Exception unanswered) when (unanswered is IOException || (unanswered is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return SshState.Unclear;
        }
    }

    [global::System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool HasService()
    {
        using var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\sshd");

        return service is not null;
    }
}
