using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Parley.Client.Rendering;

/// <summary>How this machine's person writes dates and times, asked of the operating system.</summary>
/// <remarks>
/// Asked directly because the build is culture-invariant, so .NET would answer for nobody. Anything that cannot be read or
/// understood gives null, and times are then written year first.
/// </remarks>
public static partial class MachineForm
{
    /// <summary>Reads the form.</summary>
    /// <returns>The form, or null when the machine does not say one that can be used.</returns>
    public static ClockForm? Read()
    {
        try
        {
            return OperatingSystem.IsWindows() ? FromWindows(AskWindows) : Posix.Read();
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            // A C library without these calls. Times year first are readable; a tool that does not start is not.
            return null;
        }
    }

    /// <summary>Builds the form from Windows' regional settings, whose patterns are written as .NET's are.</summary>
    /// <param name="ask">Reads one <c>LCTYPE</c>, or gives null.</param>
    /// <returns>The form, or null.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="ask"/> is null.</exception>
    public static ClockForm? FromWindows(Func<int, string?> ask)
    {
        ArgumentNullException.ThrowIfNull(ask);

        const int LongDate = 0x20, ShortDate = 0x1F, MonthDay = 0x78, Time = 0x1003, ShortTime = 0x79;
        const int FirstDay = 0x2A, FirstMonth = 0x38, FirstShortMonth = 0x44, Morning = 0x28, Afternoon = 0x29;

        if (ask(LongDate) is not { } day || ask(ShortDate) is not { } figures || ask(MonthDay) is not { } monthDay
            || ask(Time) is not { } clock || ask(ShortTime) is not { } shortClock)
        {
            return null;
        }

        string[] Names(int first, int count) => [.. Enumerable.Range(first, count).Select(at => ask(at) ?? string.Empty)];

        // Beside a day, some languages write the month another way ("3. ledna"), and Windows gives that only when asked for it.
        const int BesideADay = 0x10000000;
        string[] months = [.. Enumerable.Range(FirstMonth, 12).Select(at => ask(at | BesideADay) ?? ask(at) ?? string.Empty)];

        // Windows counts days from Monday and .NET from Sunday.
        var days = Names(FirstDay, 7);

        return Build(
            clock, shortClock, day, Short(monthDay), Short(Weekday().Replace(day, string.Empty).Trim()), figures,
            months, Names(FirstShortMonth, 12), [days[6], .. days[..6]], ask(Morning), ask(Afternoon));
    }

    /// <summary>Builds the form from what <c>nl_langinfo</c> says, whose patterns are <c>strftime</c>'s.</summary>
    /// <param name="date">The locale's <c>D_FMT</c>.</param>
    /// <param name="time">Its <c>T_FMT</c>.</param>
    /// <param name="twelve">Its <c>T_FMT_AMPM</c>, which <c>%r</c> stands for.</param>
    /// <param name="months">Its months.</param>
    /// <param name="shortMonths">Its months, short.</param>
    /// <param name="days">Its days, from Sunday.</param>
    /// <param name="morning">Its word for the morning.</param>
    /// <param name="afternoon">Its word for the afternoon.</param>
    /// <returns>The form, or null when a pattern holds something this does not know.</returns>
    public static ClockForm? FromPosix(
        string? date,
        string? time,
        string? twelve,
        IReadOnlyList<string> months,
        IReadOnlyList<string> shortMonths,
        IReadOnlyList<string> days,
        string? morning,
        string? afternoon)
    {
        if (Pattern(date, null) is not { } figures || Pattern(time, twelve) is not { } clock)
        {
            return null;
        }

        // The order is the locale's own; there is no long form to ask for that every C library gives.
        var monthFirst = figures.IndexOf('M', StringComparison.Ordinal) < figures.IndexOf('d', StringComparison.Ordinal);
        var dayMonth = monthFirst ? "MMM d" : "d MMM";

        return Build(
            clock, Seconds().Replace(clock, string.Empty), monthFirst ? "dddd, MMMM d, yyyy" : "dddd, d MMMM yyyy", dayMonth,
            monthFirst ? "MMM d, yyyy" : "d MMM yyyy", figures, months, shortMonths, days, morning, afternoon);
    }

    private static ClockForm? Build(
        string clock,
        string shortClock,
        string day,
        string dayMonth,
        string dayMonthYear,
        string figures,
        IReadOnlyList<string> months,
        IReadOnlyList<string> shortMonths,
        IReadOnlyList<string> days,
        string? morning,
        string? afternoon)
    {
        var plainClock = Spaced(clock);
        var plainShort = Spaced(shortClock);

        return ClockForm.From(new ClockWords(
            plainClock, plainShort, Spaced(day), Spaced(dayMonth), Spaced(dayMonthYear),
            $"{Spaced(dayMonth)}, {plainShort}", $"{Spaced(dayMonthYear)}, {plainShort}", Spaced(figures),
            [.. months.Select(Spaced)], [.. shortMonths.Select(Spaced)], [.. days.Select(Spaced)],
            Spaced(morning ?? string.Empty), Spaced(afternoon ?? string.Empty)));
    }

    // A narrow or a no-break space is one column in some terminals and a box in others.
    private static string Spaced(string text) =>
        text.Replace((char)0x202F, ' ').Replace((char)0x00A0, ' ')
            .Replace(((char)0x200E).ToString(), string.Empty, StringComparison.Ordinal)
            .Replace(((char)0x200F).ToString(), string.Empty, StringComparison.Ordinal);

    private static string Short(string pattern) => pattern.Replace("MMMM", "MMM", StringComparison.Ordinal);

    private static string? Pattern(string? format, string? twelve)
    {
        if (string.IsNullOrEmpty(format))
        {
            return null;
        }

        var pattern = new StringBuilder();

        for (var at = 0; at < format.Length; at++)
        {
            if (format[at] != '%')
            {
                _ = char.IsLetter(format[at]) || format[at] is '\'' or '"' or '\\'
                    ? pattern.Append('\\').Append(format[at])
                    : pattern.Append(format[at]);

                continue;
            }

            at++;

            // glibc's modifiers: no padding, and the locale's other digits or era.
            var bare = false;

            while (at < format.Length && format[at] is '-' or 'O' or 'E')
            {
                bare |= format[at] == '-';
                at++;
            }

            if (at >= format.Length)
            {
                return null;
            }

            var part = format[at] switch
            {
                'd' => bare ? "d" : "dd",
                'e' => "d",
                'm' => bare ? "M" : "MM",
                // Two figures of a year beside two of a month and a day are read as either.
                'Y' or 'y' => "yyyy",
                'b' or 'h' => "MMM",
                'B' => "MMMM",
                'H' => bare ? "H" : "HH",
                'k' => "H",
                'I' => bare ? "h" : "hh",
                'l' => "h",
                'M' => "mm",
                'S' => "ss",
                'p' => "tt",
                'T' => "HH:mm:ss",
                'R' => "HH:mm",
                'F' => "yyyy-MM-dd",
                'D' => "MM/dd/yyyy",
                'r' => twelve is null ? null : Pattern(twelve.Length > 0 ? twelve : "%I:%M:%S %p", null),
                'Z' or 'z' => string.Empty,
                _ => null
            };

            if (part is null)
            {
                return null;
            }

            pattern.Append(part);
        }

        return pattern.ToString().Trim();
    }

    private static string? AskWindows(int what)
    {
        var said = new char[ClockForm.Longest + 16];
        var length = GetLocaleInfoEx(null, what, said, said.Length);

        // The count includes the closing null.
        return length > 1 ? new string(said, 0, length - 1) : null;
    }

    [GeneratedRegex(@"[\s,]*d{3,4}[\s,.]*", RegexOptions.CultureInvariant)]
    private static partial Regex Weekday();

    // With the word for seconds after it, where a locale writes one, as Japanese does.
    [GeneratedRegex(@"[:.\s]?ss(\\\p{L})*", RegexOptions.CultureInvariant)]
    private static partial Regex Seconds();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetLocaleInfoEx(string? locale, int what, [Out] char[] said, int size);

    private static class Posix
    {
        public static ClockForm? Read()
        {
            // The locale's own rule for which of the three is asked. C is no choice anybody made about dates.
            var chosen = new[] { "LC_ALL", "LC_TIME", "LANG" }
                .Select(Environment.GetEnvironmentVariable)
                .FirstOrDefault(value => !string.IsNullOrEmpty(value));

            if (chosen is null or "C" or "POSIX" || chosen.StartsWith("C.", StringComparison.Ordinal))
            {
                return null;
            }

            // The numbers are each C library's own: glibc and musl share theirs, macOS has another set.
            var mac = OperatingSystem.IsMacOS();

            if (!mac && !OperatingSystem.IsLinux())
            {
                return null;
            }

            var (mask, date, time, twelve, morning, afternoon, day, month, shortMonth) = mac
                ? (1 << 5, 2, 3, 4, 5, 6, 7, 21, 33)
                : (1 << 2, 0x20029, 0x2002A, 0x2002B, 0x20026, 0x20027, 0x20007, 0x2001A, 0x2000E);

            var locale = newlocale(mask, chosen, IntPtr.Zero);

            if (locale == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                string Say(int what) => Marshal.PtrToStringUTF8(nl_langinfo_l(what, locale)) ?? string.Empty;
                string[] Names(int first, int count) => [.. Enumerable.Range(first, count).Select(Say)];

                return FromPosix(
                    Say(date), Say(time), Say(twelve), Names(month, 12), Names(shortMonth, 12), Names(day, 7), Say(morning), Say(afternoon));
            }
            finally
            {
                freelocale(locale);
            }
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        [DllImport("libc", BestFitMapping = false, ThrowOnUnmappableChar = true)]
        private static extern IntPtr newlocale(int mask, [MarshalAs(UnmanagedType.LPUTF8Str)] string locale, IntPtr start);

        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        [DllImport("libc")]
        private static extern IntPtr nl_langinfo_l(int what, IntPtr locale);

        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        [DllImport("libc")]
        private static extern void freelocale(IntPtr locale);
    }
}
