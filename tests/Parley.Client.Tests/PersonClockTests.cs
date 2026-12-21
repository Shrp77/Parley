using Parley.Client.Rendering;
using Xunit;

namespace Parley.Client.Tests;

/// <summary>That a time is written where the person is, the way their device writes it (specs/060-local-time).</summary>
[Unit]
public sealed class PersonClockTests
{
    private static readonly DateTimeOffset Sent = new(2026, 12, 15, 0, 20, 27, TimeSpan.Zero);

    [Fact]
    public void Every_form_is_the_devices()
    {
        var clock = Clocks.LosAngeles;

        Assert.Equal("4:20:27 PM", LocalTime.Clock(Sent, clock));
        Assert.Equal("4:20 PM", LocalTime.ShortClock(Sent, clock));
        Assert.Equal("Monday, December 14, 2026", LocalTime.Day(Sent, clock));
        Assert.Equal("Dec 14", LocalTime.DayMonth(Sent, clock));
        Assert.Equal("Dec 14, 2026", LocalTime.DayMonthYear(Sent, clock));
        Assert.Equal("Dec 14, 4:20 PM", LocalTime.DayMonthTime(Sent, clock));
        Assert.Equal("Dec 14, 2026, 4:20 PM", LocalTime.DayMonthYearTime(Sent, clock));
        Assert.Equal("12/14/2026 4:20:27 PM", LocalTime.Write(Sent, clock));
        Assert.Equal("12/14/2026 4:20 PM", LocalTime.Minute(Sent, clock));
    }

    [Fact]
    public void The_day_is_the_persons_day()
    {
        Assert.Equal(new DateOnly(2026, 12, 14), Clocks.LosAngeles.DayOf(Sent));
        Assert.Equal(new DateOnly(2026, 12, 15), PersonClock.Utc.DayOf(Sent));
    }

    [Fact]
    public void An_offset_changes_at_its_instant()
    {
        var change = new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

        Assert.Equal("1:59:59 AM", LocalTime.Clock(change.AddSeconds(-1), Clocks.LosAngeles));
        Assert.Equal("1:00:00 AM", LocalTime.Clock(change, Clocks.LosAngeles));
    }

    [Fact]
    public void A_time_under_no_day_carries_its_date_unless_it_is_todays()
    {
        var evening = new DateTimeOffset(2026, 12, 15, 0, 20, 27, TimeSpan.Zero);

        // Already the 15th in UTC, and still the 14th where the person is.
        Assert.Equal("4:20:27 PM", LocalTime.Moment(evening, Clocks.LosAngeles, evening.AddHours(7)));
        Assert.Equal("12/14/2026 4:20:27 PM", LocalTime.Moment(evening, Clocks.LosAngeles, evening.AddHours(8)));
        Assert.Equal("4:20 PM", LocalTime.ShortMoment(evening, Clocks.LosAngeles, evening));
        Assert.Equal("12/14/2026 4:20 PM", LocalTime.ShortMoment(evening, Clocks.LosAngeles, evening.AddHours(8)));
    }

    [Fact]
    public void A_time_before_the_first_span_or_at_the_ends_of_time_is_still_written()
    {
        Assert.Equal("12/31/1959 4:00:00 PM", LocalTime.Write(new DateTimeOffset(1960, 1, 1, 0, 0, 0, TimeSpan.Zero), Clocks.LosAngeles));
        Assert.NotEmpty(LocalTime.Write(DateTimeOffset.MinValue, Clocks.LosAngeles));
        Assert.NotEmpty(LocalTime.Write(DateTimeOffset.MaxValue, Clocks.LosAngeles));
    }

    [Fact]
    public void A_column_is_as_wide_whatever_the_time()
    {
        Assert.Equal("  1/2/2026  9:05:12 AM", LocalTime.Column(new DateTimeOffset(2026, 1, 2, 17, 5, 12, TimeSpan.Zero), Clocks.LosAngeles));
        Assert.Equal("12/14/2026  4:20:27 PM", LocalTime.Column(Sent, Clocks.LosAngeles));
        Assert.Equal("12/14/2026 11:18 PM", LocalTime.MinuteColumn(new DateTimeOffset(2026, 12, 15, 7, 18, 0, TimeSpan.Zero), Clocks.LosAngeles));
        Assert.Equal("2026-12-15 00:20:27", LocalTime.Column(Sent, PersonClock.Utc));
    }

    [Theory]
    [InlineData("Eastern Standard Time", "Eastern Daylight Time", "Eastern Standard Time (EST, UTC-05:00)")]
    [InlineData("GMT Standard Time", "GMT Daylight Time", "Greenwich Mean Time (GMT, UTC-05:00)")]
    // Made from initials this would be CEST, which is that zone's summer time.
    [InlineData("Central European Standard Time", "Central European Daylight Time", "Central European Standard Time (UTC-05:00)")]
    // Off Windows .NET gives the code as the name.
    [InlineData("EST", "EDT", "EST (UTC-05:00)")]
    public void This_machines_zone_is_named_with_its_code(string standard, string daylight, string said)
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(-5), standard, standard, daylight, []);

        Assert.Equal(said, PersonClock.In(zone).Zone(Sent));
    }

    [Fact]
    public void A_zone_with_no_name_is_its_offset()
    {
        var clock = PersonClock.In([new ClockSpan(DateTimeOffset.UnixEpoch, new TimeSpan(5, 45, 0), "", "")], ClockForm.Plain);

        Assert.Equal("Times are UTC+05:45.", clock.Note(Sent));
    }

    [Fact]
    public void A_browser_set_to_utc_reads_utc()
    {
        var clock = PersonClock.In(
            [new ClockSpan(DateTimeOffset.UnixEpoch, TimeSpan.Zero, "Coordinated Universal Time", "UTC")], ClockForm.Plain);

        Assert.Equal("Times are UTC.", clock.Note(Sent));
    }

    [Fact]
    public async Task One_persons_clock_never_reaches_another()
    {
        async Task<string> Answer(PersonClock clock)
        {
            PersonClock.Use(clock);
            await Task.Yield();

            return LocalTime.Clock(Sent);
        }

        var both = await Task.WhenAll(Answer(Clocks.LosAngeles), Answer(PersonClock.Utc));

        Assert.Equal(["4:20:27 PM", "00:20:27"], both);
        Assert.Equal(LocalTime.Clock(Sent, PersonClock.Machine), LocalTime.Clock(Sent));
    }

    [Theory]
    [InlineData("h:mm 'unclosed")]
    [InlineData("")]
    [InlineData("yyyy\n")]
    [InlineData("\u202Eyyyy")]
    [InlineData("yyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyy")]
    public void A_pattern_that_is_not_one_refuses_the_whole_form(string pattern) =>
        Assert.Null(ClockForm.From(Clocks.American with { Figures = pattern }));

    [Fact]
    public void A_pattern_that_would_cut_a_character_in_half_refuses_the_whole_form()
    {
        var said = Clocks.American with { Afternoon = char.ConvertFromUtf32(0x1F600) };

        Assert.NotNull(ClockForm.From(said));
        Assert.Null(ClockForm.From(said with { Clock = "h:mm:ss t" }));
    }

    [Fact]
    public void Names_are_checked_as_patterns_are()
    {
        Assert.Null(ClockForm.From(Clocks.American with { Months = ["January"] }));
        Assert.Null(ClockForm.From(Clocks.American with { Days = ["a", "b", "c", "d", "e", "f", "\u001b[31m"] }));
        Assert.Null(ClockForm.From(Clocks.American with { Morning = "AM\n" }));
    }

    [Fact]
    public void Another_language_writes_its_own_names()
    {
        var form = ClockForm.From(new ClockWords(
            "HH:mm:ss", "HH:mm", "dddd d MMMM yyyy", "d MMM", "d MMM yyyy", "d MMM, HH:mm", "d MMM yyyy, HH:mm", "dd/MM/yyyy",
            ["janvier", "février", "mars", "avril", "mai", "juin", "juillet", "août", "septembre", "octobre", "novembre", "décembre"],
            ["janv.", "févr.", "mars", "avr.", "mai", "juin", "juil.", "août", "sept.", "oct.", "nov.", "déc."],
            ["dimanche", "lundi", "mardi", "mercredi", "jeudi", "vendredi", "samedi"]))!;
        var paris = PersonClock.In([new ClockSpan(DateTimeOffset.UnixEpoch, TimeSpan.FromHours(1), "", "")], form);

        Assert.Equal("mardi 15 décembre 2026", LocalTime.Day(Sent, paris));
        Assert.Equal("15 déc., 01:20", LocalTime.DayMonthTime(Sent, paris));
    }
}
