using Parley.Client.Rendering;
using Xunit;

namespace Parley.Client.Tests;

/// <summary>That the terminal writes a time as the operating system says its person does (specs/060-local-time).</summary>
[Unit]
public sealed class MachineFormTests
{
    private static readonly DateTimeOffset Sent = new(2026, 12, 14, 17, 5, 7, TimeSpan.Zero);

    private static readonly string[] Months =
        ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];

    private static readonly string[] Days = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];

    [Fact]
    public void Windows_settings_are_followed()
    {
        var clock = On(MachineForm.FromWindows(Windows("dddd, MMMM d, yyyy", "M/d/yyyy", "MMMM d", "h:mm:ss tt", "h:mm tt")));

        Assert.Equal("12/14/2026 5:05:07 PM", LocalTime.Write(Sent, clock));
        Assert.Equal("Dec 14, 2026, 5:05 PM", LocalTime.DayMonthYearTime(Sent, clock));
        // Windows counts its days from Monday.
        Assert.Equal("Monday, December 14, 2026", LocalTime.Day(Sent, clock));
    }

    [Fact]
    public void Day_first_settings_are_followed()
    {
        var clock = On(MachineForm.FromWindows(Windows("dddd, d MMMM yyyy", "dd/MM/yyyy", "d MMMM", "HH:mm:ss", "HH:mm")));

        Assert.Equal("14/12/2026 17:05:07", LocalTime.Write(Sent, clock));
        Assert.Equal("14 Dec, 17:05", LocalTime.DayMonthTime(Sent, clock));
        Assert.Equal("14 Dec 2026", LocalTime.DayMonthYear(Sent, clock));
    }

    [Fact]
    public void A_month_beside_a_day_is_written_as_its_language_writes_it_there()
    {
        var plain = Windows("dddd d. MMMM yyyy", "dd.MM.yyyy", "d. MMMM", "H:mm:ss", "H:mm");
        var clock = On(MachineForm.FromWindows(what => what == (0x10000000 | 0x43) ? "prosince" : plain(what)));

        Assert.Equal("Monday 14. prosince 2026", LocalTime.Day(Sent, clock));
    }

    [Fact]
    public void A_word_for_seconds_goes_with_them()
    {
        var form = MachineForm.FromPosix(
            "%Y/%m/%d", "%H" + (char)0x6642 + "%M" + (char)0x5206 + "%S" + (char)0x79D2, "", Months, [.. Months.Select(m => m[..3])], Days, "AM", "PM");

        Assert.Equal("17" + (char)0x6642 + "05" + (char)0x5206, LocalTime.ShortClock(Sent, On(form)));
    }

    [Fact]
    public void A_setting_that_cannot_be_read_leaves_the_plain_form() =>
        Assert.Null(MachineForm.FromWindows(_ => null));

    [Theory]
    [InlineData("%m/%d/%Y", "%r", "%I:%M:%S %p", "12/14/2026 05:05:07 PM", "Dec 14, 05:05 PM")]
    [InlineData("%d/%m/%y", "%T", "%l:%M:%S %P %Z", "14/12/2026 17:05:07", "14 Dec, 17:05")]
    [InlineData("%-d.%-m.%Y", "%H:%M:%S", "", "14.12.2026 17:05:07", "14 Dec, 17:05")]
    public void A_C_librarys_settings_are_followed(string date, string time, string twelve, string whole, string shorter)
    {
        var clock = On(MachineForm.FromPosix(date, time, twelve, Months, [.. Months.Select(m => m[..3])], Days, "AM", "PM"));

        Assert.Equal(whole, LocalTime.Write(Sent, clock));
        Assert.Equal(shorter, LocalTime.DayMonthTime(Sent, clock));
    }

    [Theory]
    [InlineData("%q", "%T")]
    [InlineData("%", "%T")]
    [InlineData("", "%T")]
    [InlineData("%F", null)]
    public void A_format_this_does_not_know_leaves_the_plain_form(string date, string? time) =>
        Assert.Null(MachineForm.FromPosix(date, time, "", Months, Months, Days, "AM", "PM"));

    [Fact]
    public void This_machine_answers_with_something_that_writes_a_time_or_nothing()
    {
        var form = MachineForm.Read();

        // Windows always has these settings; a build machine elsewhere is often in the C locale, which chooses nothing.
        Assert.True(form is not null || !OperatingSystem.IsWindows());
        Assert.NotEmpty(LocalTime.Write(Sent, PersonClock.In(TimeZoneInfo.Utc, form)));
    }

    private static PersonClock On(ClockForm? form)
    {
        Assert.NotNull(form);

        return PersonClock.In(TimeZoneInfo.Utc, form);
    }

    private static Func<int, string?> Windows(string day, string figures, string monthDay, string clock, string shortClock) => what => what switch
    {
        0x20 => day,
        0x1F => figures,
        0x78 => monthDay,
        0x1003 => clock,
        0x79 => shortClock,
        0x28 => "AM",
        0x29 => "PM",
        >= 0x2A and <= 0x30 => Days[(what - 0x2A + 1) % 7],
        >= 0x38 and <= 0x43 => Months[what - 0x38],
        >= 0x44 and <= 0x4F => Months[what - 0x44][..3],
        _ => null
    };
}
