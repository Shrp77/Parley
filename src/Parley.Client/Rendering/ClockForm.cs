using System.Globalization;
using System.Text;

namespace Parley.Client.Rendering;

/// <summary>How one device writes dates and times: its patterns, and the names it uses for months and days.</summary>
/// <remarks>
/// Carried as data because the build is culture-invariant: .NET here knows no culture but the invariant one, so the
/// browser or the operating system says how its person writes a time (specs/060-local-time).
/// </remarks>
public sealed class ClockForm
{
    /// <summary>The longest pattern or name taken from a device.</summary>
    public const int Longest = 64;

    // Persian, Malayalam and Sinhala names of days and months are spelt with one of these inside. They reorder nothing.
    private const int NonJoiner = 0x200C;
    private const int Joiner = 0x200D;

    private readonly DateTimeFormatInfo _names;

    private ClockForm(DateTimeFormatInfo names) => _names = names;

    /// <summary>Year first and a 24-hour clock: what is written when a device does not say how it writes a time.</summary>
    public static ClockForm Plain { get; } = new(DateTimeFormatInfo.InvariantInfo);

    /// <summary>The time of day to the second.</summary>
    public string Clock { get; private init; } = "HH:mm:ss";

    /// <summary>The time of day to the minute.</summary>
    public string ShortClock { get; private init; } = "HH:mm";

    /// <summary>A whole day, as a heading says it.</summary>
    public string Day { get; private init; } = "dddd, d MMMM yyyy";

    /// <summary>A day in this year.</summary>
    public string DayMonth { get; private init; } = "d MMM";

    /// <summary>A day in any year.</summary>
    public string DayMonthYear { get; private init; } = "d MMM yyyy";

    /// <summary>A day in this year and its time.</summary>
    public string DayMonthTime { get; private init; } = "d MMM HH:mm";

    /// <summary>A day in any year and its time.</summary>
    public string DayMonthYearTime { get; private init; } = "d MMM yyyy, HH:mm";

    /// <summary>A date in figures.</summary>
    public string Figures { get; private init; } = "yyyy-MM-dd";

    /// <summary>Builds a form from what a device said, or refuses it whole.</summary>
    /// <param name="said">What it said. Untrusted: a cookie, or an operating system's setting anybody can type into.</param>
    /// <returns>The form, or null when a pattern does not write a time or a name is not plain text.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="said"/> is null.</exception>
    public static ClockForm? From(ClockWords said)
    {
        ArgumentNullException.ThrowIfNull(said);

        string[] patterns =
        [
            said.Clock, said.ShortClock, said.Day, said.DayMonth, said.DayMonthYear, said.DayMonthTime,
            said.DayMonthYearTime, said.Figures
        ];

        var invariant = DateTimeFormatInfo.InvariantInfo;
        var months = said.Months ?? invariant.MonthNames[..12];
        var shortMonths = said.ShortMonths ?? invariant.AbbreviatedMonthNames[..12];
        var days = said.Days ?? invariant.DayNames;
        var morning = said.Morning ?? invariant.AMDesignator;
        var afternoon = said.Afternoon ?? invariant.PMDesignator;

        if (months.Count != 12 || shortMonths.Count != 12 || days.Count != 7
            || patterns.Any(p => !Readable(p, empty: false))
            || months.Concat(shortMonths).Concat(days).Any(n => !Readable(n, empty: false))
            || !Readable(morning, empty: true) || !Readable(afternoon, empty: true))
        {
            return null;
        }

        var names = (DateTimeFormatInfo)invariant.Clone();

        // The array has a thirteenth month, for calendars that have one.
        names.MonthNames = names.MonthGenitiveNames = [.. months, string.Empty];
        names.AbbreviatedMonthNames = names.AbbreviatedMonthGenitiveNames = [.. shortMonths, string.Empty];
        names.DayNames = [.. days];
        names.AMDesignator = morning;
        names.PMDesignator = afternoon;

        var form = new ClockForm(names)
        {
            Clock = Whole(said.Clock),
            ShortClock = Whole(said.ShortClock),
            Day = Whole(said.Day),
            DayMonth = Whole(said.DayMonth),
            DayMonthYear = Whole(said.DayMonthYear),
            DayMonthTime = Whole(said.DayMonthTime),
            DayMonthYearTime = Whole(said.DayMonthYearTime),
            Figures = Whole(said.Figures)
        };

        // An unclosed quote or a stray escape is a pattern .NET refuses only when it is used, which would be in a page. And a
        // single t writes half of a morning's or an afternoon's first character when it is one that takes two.
        try
        {
            foreach (var pattern in patterns)
            {
                if (!Readable(form.Write(DateTimeOffset.UnixEpoch, Whole(pattern)), empty: true, longest: int.MaxValue)
                    || !Readable(form.Write(DateTimeOffset.UnixEpoch.AddHours(12), Whole(pattern)), empty: true, longest: int.MaxValue))
                {
                    return null;
                }
            }
        }
        catch (FormatException)
        {
            return null;
        }

        return form;
    }

    /// <summary>Writes an instant already in the zone it is to be read in.</summary>
    /// <param name="local">The instant.</param>
    /// <param name="pattern">One of this form's patterns.</param>
    /// <returns>The words.</returns>
    internal string Write(DateTimeOffset local, string pattern) => local.ToString(pattern, _names);

    // A pattern of one letter is .NET's name for a standard format, not that letter's part of a date.
    private static string Whole(string pattern) => pattern.Length == 1 ? "%" + pattern : pattern;

    // A control or a direction mark could reorder or break the line a time stands in.
    private static bool Readable(string? text, bool empty, int longest = Longest) =>
        text is not null
        && text.Length <= longest
        && (empty || text.Length > 0)
        && text.EnumerateRunes().All(c => c.Value is Joiner or NonJoiner || (Rune.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
            or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned)
            && c != Rune.ReplacementChar));
}

/// <summary>What a device says of how it writes a time, before any of it is believed.</summary>
/// <param name="Clock">The time of day to the second, as a .NET custom pattern, as are all of these.</param>
/// <param name="ShortClock">The time of day to the minute.</param>
/// <param name="Day">A whole day with its weekday.</param>
/// <param name="DayMonth">A day and month.</param>
/// <param name="DayMonthYear">A day, month and year.</param>
/// <param name="DayMonthTime">A day, month and time.</param>
/// <param name="DayMonthYearTime">A day, month, year and time.</param>
/// <param name="Figures">A date in figures.</param>
/// <param name="Months">The twelve months, or null for English.</param>
/// <param name="ShortMonths">The twelve months cut short, or null for English.</param>
/// <param name="Days">The seven days from Sunday, or null for English.</param>
/// <param name="Morning">What the first half of a 12-hour day is called, or null for AM.</param>
/// <param name="Afternoon">What the second half is called, or null for PM.</param>
public sealed record ClockWords(
    string Clock,
    string ShortClock,
    string Day,
    string DayMonth,
    string DayMonthYear,
    string DayMonthTime,
    string DayMonthYearTime,
    string Figures,
    IReadOnlyList<string>? Months = null,
    IReadOnlyList<string>? ShortMonths = null,
    IReadOnlyList<string>? Days = null,
    string? Morning = null,
    string? Afternoon = null);
