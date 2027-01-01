using System.Text.RegularExpressions;
using Xunit;

namespace Parley.Spec.Tests;

/// <summary>
/// That no test, tool or script here listens on anything but loopback.
/// </summary>
/// <remarks>
/// On Windows, the first time a program listens on any other address, a Windows Security prompt asks the person whether
/// to allow it. It asks again for every new copy of a test program, so one careless listener is a prompt for each
/// worktree. Loopback never asks. An address that is only text, such as one handed to a parser or refused on a command
/// line, opens nothing and is allowed.
/// </remarks>
[Integration]
public sealed partial class NoTestRaisesAFirewallPromptTests
{
    private static readonly string[] Folders = ["tests", "tools", "scripts"];

    private static readonly string[] Kinds = [".cs", ".ps1", ".py", ".js", ".mjs", ".sh"];

    [Fact]
    public void Nothing_that_tests_listens_beyond_loopback()
    {
        var root = Root();
        var built = $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}";
        var made = $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}";

        var files = Folders
            .Select(folder => Path.Combine(root, folder))
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            .Where(file => Kinds.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
            .Where(file => !file.Contains(built, StringComparison.OrdinalIgnoreCase)
                && !file.Contains(made, StringComparison.OrdinalIgnoreCase)
                && !file.EndsWith(nameof(NoTestRaisesAFirewallPromptTests) + ".cs", StringComparison.Ordinal))
            .ToList();

        // A walk that finds nothing would pass for ever.
        Assert.True(files.Count > 100, $"Only {files.Count} files were read under {root}.");

        var open = files
            .SelectMany(file => File.ReadLines(file).Select((line, at) => (file, line, at)))
            .Where(one => ListensEverywhere().IsMatch(one.line))
            .Select(one => $"{Path.GetRelativePath(root, one.file)}:{one.at + 1}: {one.line.Trim()}")
            .ToList();

        Assert.True(
            open.Count == 0,
            "These listen on more than loopback, which makes Windows ask the person to allow the program. Use IPAddress.Loopback:\n"
            + string.Join('\n', open));
    }

    [Theory]
    [InlineData("new TcpListener(IPAddress.Any, 0)")]
    [InlineData("socket.Bind(new IPEndPoint(System.Net.IPAddress.IPv6Any, 0));")]
    [InlineData("$l = [System.Net.Sockets.TcpListener]::new([Net.IPAddress]::Any, 0)")]
    [InlineData("options => options.ListenAnyIP(0)")]
    [InlineData("TcpListener.Create(0)")]
    [InlineData("new TcpListener(0)")]
    [InlineData("new System.Net.Sockets.TcpListener(port)")]
    [InlineData("new UdpClient(0)")]
    [InlineData("new UdpClient(port)")]
    [InlineData("app.UseUrls(\"http://*:0\")")]
    [InlineData("builder.WebHost.UseUrls(\"http://0.0.0.0:0\")")]
    [InlineData("app.Urls.Add(\"http://[::]:0\")")]
    [InlineData("python -m http.server 8000")]
    [InlineData("sock.bind((\"0.0.0.0\", 0))")]
    [InlineData("sock.bind(('', 0))")]
    public void A_listener_open_to_the_network_is_seen(string line) => Assert.Matches(ListensEverywhere(), line);

    [Theory]
    [InlineData("new TcpListener(IPAddress.Loopback, 0)")]
    [InlineData("new TcpListener(System.Net.IPAddress.IPv6Loopback, port)")]
    [InlineData("using var probe = new TcpListener(")]
    [InlineData("builder.WebHost.UseUrls(\"http://127.0.0.1:0\")")]
    [InlineData("[InlineData(\"http://0.0.0.0:19100\")]")]
    [InlineData("python -m http.server 8000 --bind 127.0.0.1")]
    public void Loopback_and_an_address_that_is_only_text_are_left_alone(string line) =>
        Assert.DoesNotMatch(ListensEverywhere(), line);

    [GeneratedRegex(
        """
        \bIPAddress(\.|\]::)(IPv6)?Any\b
        | \bListenAnyIP\b
        | \bTcpListener\.Create\(
        | \bnew\s+([\w.]+\.)?(TcpListener|UdpClient)\(\s*[\w.]+\s*\)
        | \b(UseUrls|Urls\.Add|bind)\(.*(://[*+]|0\.0\.0\.0|\[::\])
        | \.bind\(\(\s*(''|"")
        | \bhttp\.server\b(?!.*127\.0\.0\.1)
        """,
        RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex ListensEverywhere();

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "SPEC.md")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);

        return directory!.FullName;
    }
}
