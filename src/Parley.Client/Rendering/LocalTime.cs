namespace Parley.Client.Rendering;

/// <summary>
/// Every way a surface writes an instant for a person: in their zone, and the way their device writes a time.
/// </summary>
/// <remarks>
/// <para>
/// <b>The one place.</b> A person reads a conversation in Parley without converting anything, whichever machine runs it
/// (specs/060-local-time), and a page or a screen that formats a time itself is where that stops being true.
/// <c>TimesAreWrittenInOnePlaceTests</c> looks for one.
/// </para>
/// <para>
/// <b>The stored value never changes.</b> Everything in the store, sent to an agent or logged is UTC; this is a rendering
/// and nothing reads it back. Each method takes the clock to write in, or null for <see cref="PersonClock.Here"/>.
/// </para>
/// </remarks>
public static class LocalTime
{
    /// <summary>The date in figures and the time to the second.</summary>
    /// <param name="instant">The instant.</param>
    /// <param name="clock">Whose time.</param>
    /// <returns>For example <c>12/14/2026 2:52:10 PM</c>.</returns>
    public static string Write(DateTimeOffset instant, PersonClock? clock = null) =>
        Figures(instant, clock) + " " + Clock(instant, clock);

    /// <summary>The date in figures and the time to the minute.</summary>
    /// <param name="instant">The instant.</param>
    /// <param name="clock">Whose time.</param>
    /// <returns>For example <c>12/14/2026 2:52 PM</c>.</returns>
    public static string Minute(DateTimeOffset instant, PersonClock? clock = null) =>
        Figures(instant, clock) + " " + ShortClock(instant, clock);

    /// <summary><see cref="Write"/>, always as wide, so what stands after it in a list lines up.</summary>
    /// <param name="instant">The instant.</param>
    /// <param name="clock">Whose time.</param>
    /// <returns>The words, padded inside.</returns>
    public static string Column(DateTimeOffset instant, PersonClock? clock = null) =>
        Lined(instant, clock, Clock);

    /// <summary><see cref="Minute"/>, always as wide.</summary>
    /// <param name="instant">The instant.</param>
    /// <param name="clock">Whose time.</param>
    /// <returns>The words, padded inside.</returns>
    public static string MinuteColumn(DateTimeOffset instant, PersonClock? clock = null) =>
        Lined(instant, clock, ShortClock);

    /// <summary>The time of day to the second.</summary>
    /// <param name="instant">The instant.</param>
    /// <param name="clock">Whose time.</param>
    /// <returns>For example <c>2:52:10 PM</c>.</returns>
    public static string Clock(DateTimeOffset instant, PersonClock? clock = null) => Say(instant, clock, form => form.Clock);

    /// <summary>The time of day to the minute.</summary>
    /// <param name="instant">The instant.</param>
    /// <param name="clock">Whose time.</param>
    /// <returns>For example <c>2:52 PM</c>.</returns>
    public static string ShortClock(DateTimeOffset instant, PersonClock? clock = null) => Say(instant, clock, form => form.ShortClock);

    /// <summary>A time that stands under no day: the time alone when it is today's, and its date as well on any other day.</summary>
    /// <param name="instant">The instant.</param>
    /// <param name="clock">Whose time.</param>
    /// <param name="now">Now, or null to ask.</param>
    /// <returns>For example <c>2:52:10 PM</c>, or <c>12/14/2026 2:52:10 PM</c>.</returns>
    public static string Moment(DateTimeOffset instant, PersonClock? clock = null, DateTimeOffset? now = null) =>
        Today(instant, clock, now) ? Clock(instant, clock) : Write(instant, clock);

    /// <summary><see cref="Moment"/>, to the minute.</summary>
    /// <param name="instant">The instant.</param>
    /// <param name="clock">Whose time.</param>
    /// <param name="now">Now, or null to ask.</param>
    /// <returns>For example <c>2:52 PM</c>, or <c>12/14/2026 2:52 PM</c>.</returns>
    public static string ShortMoment(DateTimeOffset instant, PersonClock? clock = null, DateTimeOffset? now = null) =>
        Today(instant, clock, now) ? ShortClock(instant, clock) : Minute(instant, clock);

    /// <summary>The whole day, as a heading says it.</summary>
    /// <param name="instant">The instant.</param>
    /// <param name="clock">Whose time.</param>
    /// <returns>For example <c>Monday, December 14, 2026</c>.</returns>
    public static string Day(DateTimeOffset instant, PersonClock? clock = null) => Say(instant, clock, form => form.Day);

    /// <summary>The day, without its year.</summary>
    /// <param name="instant">The instant.</param>
    /// <param name="clock">Whose time.</param>
    /// <returns>For example <c>Dec 14</c>.</returns>
    public static string DayMonth(DateTimeOffset instant, PersonClock? clock = null) => Say(instant, clock, form => form.DayMonth);

    /// <summary>The day, with its year.</summary>
    /// <param name="instant">The instant.</param>
    /// <param name="clock">Whose time.</param>
    /// <returns>For example <c>Dec 14, 2026</c>.</returns>
    public static string DayMonthYear(DateTimeOffset instant, PersonClock? clock = null) =>
        Say(instant, clock, form => form.DayMonthYear);

    /// <summary>The day and the time, without the year.</summary>
    /// <param name="instant">The instant.</param>
    /// <param name="clock">Whose time.</param>
    /// <returns>For example <c>Dec 14, 2:52 PM</c>.</returns>
    public static string DayMonthTime(DateTimeOffset instant, PersonClock? clock = null) =>
        Say(instant, clock, form => form.DayMonthTime);

    /// <summary>The day, its year and the time.</summary>
    /// <param name="instant">The instant.</param>
    /// <param name="clock">Whose time.</param>
    /// <returns>For example <c>Dec 14, 2026, 2:52 PM</c>.</returns>
    public static string DayMonthYearTime(DateTimeOffset instant, PersonClock? clock = null) =>
        Say(instant, clock, form => form.DayMonthYearTime);

    /// <summary>The day and the time, with the year only when it is not this one.</summary>
    /// <param name="instant">The instant.</param>
    /// <param name="clock">Whose time, and so whose New Year.</param>
    /// <param name="now">Now, or null to ask.</param>
    /// <returns>For example <c>Dec 14, 2:52 PM</c>, or <c>Dec 14, 2025, 2:52 PM</c>.</returns>
    public static string DayTime(DateTimeOffset instant, PersonClock? clock = null, DateTimeOffset? now = null)
    {
        clock ??= PersonClock.Here;

        return clock.At(instant).Year == clock.At(now ?? DateTimeOffset.UtcNow).Year
            ? DayMonthTime(instant, clock)
            : DayMonthYearTime(instant, clock);
    }

    private static bool Today(DateTimeOffset instant, PersonClock? clock, DateTimeOffset? now)
    {
        clock ??= PersonClock.Here;

        return clock.DayOf(instant) == clock.DayOf(now ?? DateTimeOffset.UtcNow);
    }

    private static string Figures(DateTimeOffset instant, PersonClock? clock) => Say(instant, clock, form => form.Figures);

    private static string Say(DateTimeOffset instant, PersonClock? clock, Func<ClockForm, string> pattern)
    {
        clock ??= PersonClock.Here;

        return clock.Form.Write(clock.At(instant), pattern(clock.Form));
    }

    private static string Lined(DateTimeOffset instant, PersonClock? clock, Func<DateTimeOffset, PersonClock?, string> time)
    {
        clock ??= PersonClock.Here;

        // Two figures in every part, in each half of the day: as wide as a date and a time get.
        DateTimeOffset[] widest = [new(2026, 12, 20, 10, 50, 50, TimeSpan.Zero), new(2026, 12, 20, 22, 50, 50, TimeSpan.Zero)];
        var utc = clock.InUtc();

        return Figures(instant, clock).PadLeft(widest.Max(at => Figures(at, utc).Length))
            + " " + time(instant, clock).PadLeft(widest.Max(at => time(at, utc).Length));
    }
}
