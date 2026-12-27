using System.Text.RegularExpressions;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>That no surface formats a time itself, which is where it stops being the person's (specs/060-local-time).</summary>
/// <remarks>
/// A page that converted a time to this machine's zone showed a tablet in another zone the wrong hour, and one that wrote its
/// own pattern ignored how the device writes dates. Every time a person reads goes through <c>LocalTime</c>.
/// </remarks>
[Integration]
public sealed class TimesAreWrittenInOnePlaceTests
{
    // Converting, one of .NET's own forms, or a pattern with hours, days or years in it. `O` is for programs and stays.
    private static readonly Regex ByHand = new(
        """ToLocalTime\(|\.LocalDateTime|TimeZoneInfo\.(Local|ConvertTime)|\.To(Short|Long)(Date|Time)String\(|DateTime(Offset)?\.Now\.ToString|\b(\w*(Utc|At|Since)|at)\.ToString\((\)|CultureInfo)|\.ToString\(\s*\$?"([ugGtTfFrRsUmMyY]"|[^"]*(HH|h:mm|MMM|d MM|dd/MM|MM/dd|yyyy)[^"]*["])|\{[^{}"]*:[^{}"]*(HH|h:mm|MMM|yyyy)[^{}"]*\}""",
        RegexOptions.None,
        TimeSpan.FromSeconds(5));

    // Names made for a program: a seat's session, a check's conversation. A log, in UTC. And the one place itself.
    private static readonly string[] Allowed =
        ["Participation.cs", "CheckWords.cs", "ProcessWatch.cs", "BrokerWatcher.cs", "PersonClock.cs", "ClockForm.cs", "MachineForm.cs", "ZoneNames.cs"];

    [Fact]
    public void No_surface_writes_a_time_by_hand()
    {
        var files = new[] { "Parley.Web", "Parley.Client", "Parley.Terminal", "Parley.Cli" }
            .SelectMany(project => Directory.GetFiles(Path.Combine(Root(), "src", project), "*.cs*", SearchOption.AllDirectories))
            .Where(file => Path.GetExtension(file) is ".cs" or ".cshtml")
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToList();

        // Non-vacuity: the pages and the exemptions are where they are expected to be, and the pattern finds what it is for.
        Assert.Contains(files, file => file.EndsWith("_Conversation.cshtml", StringComparison.Ordinal));
        Assert.All(Allowed, name => Assert.Contains(files, file => Path.GetFileName(file) == name));
        Assert.All(
            [
                "at.ToString(\"d MMM HH:mm\", culture)", "@refusal.LastUtc.ToString(\"u\")", "$\"{at:HH:mm}\"", "at.ToShortTimeString()",
                "at.ToString(\"g\")", "at.LocalDateTime", "at.ToString(\"dd/MM/yyyy\")"
            ],
            line => Assert.Matches(ByHand, line));

        var found = files
            .Where(file => !Allowed.Contains(Path.GetFileName(file)))
            .SelectMany(file => File.ReadAllLines(file).Select((line, at) => (file, at, line)))
            .Where(entry => ByHand.IsMatch(entry.line))
            .Select(entry => $"{Path.GetFileName(entry.file)}:{entry.at + 1}: {entry.line.Trim()}")
            .ToList();

        Assert.True(found.Count == 0, "these write a time without LocalTime:\n" + string.Join("\n", found));
    }

    private static string Root()
    {
        var directory = AppContext.BaseDirectory;

        while (directory is { Length: > 0 } && !File.Exists(Path.Combine(directory, "Parley.slnx")))
        {
            directory = Path.GetDirectoryName(directory);
        }

        Assert.NotNull(directory);

        return directory;
    }
}
