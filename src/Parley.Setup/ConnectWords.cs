namespace Parley.Setup;

/// <summary>
/// What <c>parley connect</c> says that a page explains as well (feature 083), held once so that the person finds on the page the sentence
/// they see in the terminal.
/// </summary>
public static class ConnectWords
{
    /// <summary>The command that has Parley keep the connections of a computer open, on one with no broker and no projects of its own.</summary>
    public const string KeepCommand = "parley autostart install --agent-only --hidden";

    /// <summary>What is said when Parley runs there already, and starts by itself.</summary>
    public const string Kept = "Parley keeps this open, also after a restart.";

    /// <summary>What is said when Parley runs there already, and does not start by itself.</summary>
    /// <param name="command">The command that has it start by itself.</param>
    /// <returns>The words.</returns>
    public static string KeptWhileItRuns(string command) =>
        $"Parley keeps this open while it runs, but it does not start by itself on this computer. To start it at every sign-in: {command}";

    /// <summary>What is said when it does not.</summary>
    /// <param name="command">The command that starts it.</param>
    /// <returns>The words.</returns>
    public static string NotKept(string command) =>
        $"Parley is not running on this computer yet, and it is what keeps this open. Start it now and at every sign-in: {command}";

    /// <summary>What a person types for an account on a computer.</summary>
    /// <param name="account">The account.</param>
    /// <param name="address">The computer.</param>
    /// <returns>Both, in quotes where a shell would split a name at its space or take a backslash out.</returns>
    public static string Target(string account, string address) =>
        account.AsSpan().ContainsAny(' ', '\\') ? $"\"{account}@{address}\"" : $"{account}@{address}";

    /// <summary>The line above the projects a computer can now reach.</summary>
    /// <param name="computer">The computer they are on.</param>
    /// <returns>The words.</returns>
    public static string Connected(string computer) => $"Connected to {computer}. This computer can reach:";

    /// <summary>Said when the password was wrong.</summary>
    /// <param name="address">The computer.</param>
    /// <param name="account">The account there.</param>
    /// <returns>The words.</returns>
    public static string NotAccepted(string address, string account) =>
        $"{address} did not accept {account} with that password. Use the name and the password you sign in to {address} with. On Windows a PIN does not work.";

    /// <summary>Said when no computer has that name.</summary>
    /// <param name="address">The name.</param>
    /// <param name="account">The account there.</param>
    /// <returns>The words.</returns>
    public static string NotFound(string address, string account) =>
        $"No computer called {address} was found on this network. Check the name, or use its IP address: {Target(account, "<address>")}.";

    /// <summary>Said when nothing answers for SSH.</summary>
    /// <param name="address">The computer.</param>
    /// <returns>The words.</returns>
    public static string NothingAnswers(string address) =>
        $"Nothing answers for SSH at {address}. Check that it is on, that both computers are on the same network, and that SSH is turned on there.";

    /// <summary>Said when it let the person in, and Parley there said nothing.</summary>
    /// <param name="address">The computer.</param>
    /// <param name="account">The account there.</param>
    /// <param name="version">Parley's version here.</param>
    /// <returns>The words.</returns>
    public static string NoAnswer(string address, string account, string version) =>
        $"{address} let {account} in, but Parley there did not answer. Install Parley {version} there for {account}, or bring it up to that version, and connect again. "
        + "If Parley runs there in another account, connect as that one.";

    /// <summary>Said when the two have one name, by which Parley tells computers apart.</summary>
    /// <param name="computer">The name.</param>
    /// <returns>The words.</returns>
    public static string OneName(string computer) =>
        $"Both computers are called {computer}, or they are the same one. Give one of them another name, and connect again.";

    /// <summary>Said when the two speak different protocols.</summary>
    /// <param name="computer">The other computer.</param>
    /// <param name="there">Parley's version there.</param>
    /// <param name="here">Parley's version here.</param>
    /// <returns>The words.</returns>
    public static string TwoVersions(string computer, string there, string here) =>
        $"Parley on {computer} is {there} and here it is {here}, and those two do not understand each other. Bring the older one up to date, and connect again.";
}
