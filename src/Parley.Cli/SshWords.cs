namespace Parley.Cli;

/// <summary>Why another computer could not be reached over SSH, and what a person can do (feature 082, Story 3).</summary>
/// <remarks>SSH's own words are matched where it writes them in English on every system. What follows them may be in the person's language.</remarks>
internal static class SshWords
{
    /// <summary>What is said when this computer has no SSH.</summary>
    internal const string NotHere =
        "This computer has no SSH, which Parley connects with. Windows: Settings, System, Optional features, add OpenSSH Client. "
        + "Linux: install the package openssh-client, or openssh on Fedora and Arch. macOS has it.";

    /// <summary>What is said when another program has a port that leads to a computer.</summary>
    /// <param name="address">The computer.</param>
    /// <returns>A sentence or two with the next step.</returns>
    internal static string PortTaken(string address) =>
        $"A port here that leads to {address} is used by another program, or kept by the system. Connect again, and Parley takes another one.";

    /// <summary>Says why a run of SSH that failed did.</summary>
    /// <param name="said">What it came to.</param>
    /// <param name="account">The account there.</param>
    /// <param name="address">The computer.</param>
    /// <param name="byKey">Whether it signed in with Parley's key, and nobody was asked for a password.</param>
    /// <param name="justGiven">Whether that computer had put the key on its list a moment before.</param>
    /// <returns>A sentence or two with the next step.</returns>
    internal static string Why(SshSaid said, string account, string address, bool byKey = false, bool justGiven = false)
    {
        bool Says(string words) => said.Error.Contains(words, StringComparison.OrdinalIgnoreCase);

        // First: on Windows, SSH says "Permission denied" for a port as well.
        if (Says("cannot listen to port") || Says("Address already in use") || Says("Could not request local forwarding"))
        {
            return PortTaken(address);
        }

        if (Says("IDENTIFICATION HAS CHANGED"))
        {
            return $"{address} shows another fingerprint than the one that was accepted before. If it was installed again since then, forget the old one and connect again: "
                + $"ssh-keygen -R {address.ToLowerInvariant()}. If it was not, stop here: another computer may be answering in its place.";
        }

        if (Says("Host key verification failed"))
        {
            return $"The fingerprint of {address} was not accepted, so nothing was sent to it. Connect again when you have compared it with the one {address} shows.";
        }

        if (Says("Could not resolve hostname"))
        {
            return $"No computer called {address} was found on this network. Check the name, or use its IP address: {Typed(account, "<address>")}.";
        }

        if (Says("Permission denied") || Says("Too many authentication failures"))
        {
            if (justGiven)
            {
                return $"{address} gave access, but its SSH server did not let this computer in with the key. On {address}, check that nobody but {account} can change that "
                    + "account's home folder and the folder .ssh in it, and that the settings of the SSH server (sshd_config) neither turn keys off (PubkeyAuthentication no) "
                    + $"nor keep them in another file (AuthorizedKeysFile). After a change to those settings, restart the SSH server of {address}. Then connect again.";
            }

            return byKey
                ? $"{address} no longer accepts this computer. To give it access again: parley connect {Typed(account, address)}"
                : TakesOnlyKeys(said.Error)
                ? $"{address} takes no password, only a key, and it knows none of those that SSH tried here. Give SSH the key you sign in to {address} with, and connect again: "
                    + "ssh-add <the file of the key>\nIf that finds no agent, start one first. Windows, in Terminal (Admin): Set-Service ssh-agent -StartupType Automatic; "
                    + "Start-Service ssh-agent. Linux and macOS, in the same terminal: eval $(ssh-agent)"
                : HadTooManyKeys(said)
                ? $"{address} stopped after too many tries. SSH offers it every key that its agent holds here, before any password. Take those that are not for {address} "
                    + "out of the agent, and connect again: ssh-add -d <the file of the key>"
                : $"{address} did not accept {account} with that password. Use the name and the password you sign in to {address} with. On Windows a PIN does not work.";
        }

        // A shell would split a name at its space, and some take a backslash out.
        static string Typed(string account, string address) =>
            account.AsSpan().ContainsAny(' ', '\\') ? $"\"{account}@{address}\"" : $"{account}@{address}";

        return said.Code == 255
            ? $"Nothing answers for SSH at {address}. Check that it is on, that both computers are on the same network, and that SSH is turned on there."
            : $"{address} ended the connection.";
    }

    /// <summary>Whether a computer gave up on the keys that SSH offered it, before the person could type a password.</summary>
    /// <param name="said">What asking it came to.</param>
    /// <returns>Whether it did. A wrong password is told by SSH's own "please try again".</returns>
    internal static bool HadTooManyKeys(SshSaid said) =>
        said.Code == 255 && said.WithKeys && said.Error.Contains("Too many authentication failures", StringComparison.OrdinalIgnoreCase)
        && !said.Error.Contains("please try again", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a computer that refused takes keys and no password.</summary>
    /// <param name="error">What SSH said. Its last refusal names the ways in, as "Permission denied (publickey,password)."</param>
    /// <returns>Whether it does.</returns>
    internal static bool TakesOnlyKeys(string error)
    {
        const string Refusal = "Permission denied (";
        var from = error.LastIndexOf(Refusal, StringComparison.OrdinalIgnoreCase);

        if (from < 0)
        {
            return false;
        }

        var ways = error[(from + Refusal.Length)..].Split(')')[0].Split(',');

        return ways.Contains("publickey") && !ways.Contains("password") && !ways.Contains("keyboard-interactive");
    }
}
