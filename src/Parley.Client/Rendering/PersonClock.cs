using System.Globalization;

namespace Parley.Client.Rendering;

/// <summary>The time where a person is: how far from UTC at any instant, what that is called, and how they write it.</summary>
/// <remarks>
/// <para>
/// In a terminal it is this machine's. In the web console it is the browser's, which may be in another zone and write
/// dates another way (specs/060-local-time): each request sets its own with <see cref="Use"/>, and whatever is written
/// while it is answered reads <see cref="Here"/>.
/// </para>
/// <para>What is stored, sent to an agent or logged is UTC and never comes through here.</para>
/// </remarks>
public sealed class PersonClock
{
    private static readonly AsyncLocal<PersonClock?> Asked = new();

    private static ClockForm _machineForm = ClockForm.Plain;

    private readonly TimeZoneInfo? _zone;
    private readonly IReadOnlyList<ClockSpan> _spans;

    private PersonClock(TimeZoneInfo? zone, IReadOnlyList<ClockSpan> spans, ClockForm form)
    {
        _zone = zone;
        _spans = spans;
        Form = form;
    }

    /// <summary>UTC, year first.</summary>
    public static PersonClock Utc { get; } = In(TimeZoneInfo.Utc);

    /// <summary>The machine's own.</summary>
    public static PersonClock Machine => new(TimeZoneInfo.Local, [], _machineForm);

    /// <summary>The person's being answered now, or the machine's.</summary>
    public static PersonClock Here => Asked.Value ?? Machine;

    /// <summary>How they write a time.</summary>
    public ClockForm Form { get; }

    /// <summary>A zone this machine knows.</summary>
    /// <param name="zone">The zone.</param>
    /// <param name="form">How times are written in it, or null for year first.</param>
    /// <returns>The clock.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="zone"/> is null.</exception>
    public static PersonClock In(TimeZoneInfo zone, ClockForm? form = null)
    {
        ArgumentNullException.ThrowIfNull(zone);

        return new PersonClock(zone, [], form ?? ClockForm.Plain);
    }

    /// <summary>A zone somebody else described, by when its offset changes.</summary>
    /// <param name="spans">The spans, earliest first. The first also stands for everything before it.</param>
    /// <param name="form">How times are written in it.</param>
    /// <returns>The clock.</returns>
    /// <exception cref="ArgumentException">There is no span, or they are out of order.</exception>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static PersonClock In(IReadOnlyList<ClockSpan> spans, ClockForm form)
    {
        ArgumentNullException.ThrowIfNull(spans);
        ArgumentNullException.ThrowIfNull(form);

        if (spans.Count == 0 || spans.Zip(spans.Skip(1)).Any(pair => pair.First.From >= pair.Second.From))
        {
            throw new ArgumentException("A zone needs at least one span, in order.", nameof(spans));
        }

        return new PersonClock(null, spans, form);
    }

    /// <summary>Answers everything from here on in this flow of work in one person's time.</summary>
    /// <param name="clock">Theirs, or null for the machine's.</param>
    public static void Use(PersonClock? clock) => Asked.Value = clock;

    /// <summary>Writes the machine's times the way its own settings do. Called once, as a tool starts.</summary>
    public static void UseMachineForm() => _machineForm = MachineForm.Read() ?? ClockForm.Plain;

    /// <summary>UTC, written the way this person writes a time.</summary>
    /// <returns>The clock.</returns>
    public PersonClock InUtc() => new(TimeZoneInfo.Utc, [], Form);

    /// <summary>An instant as this person's clock and calendar show it.</summary>
    /// <param name="instant">The instant.</param>
    /// <returns>The same instant, at their offset.</returns>
    public DateTimeOffset At(DateTimeOffset instant)
    {
        if (_zone is not null)
        {
            return TimeZoneInfo.ConvertTime(instant, _zone);
        }

        var offset = SpanAt(instant).Offset;
        var ticks = instant.UtcTicks + offset.Ticks;

        // The first and last hours there are cannot be moved out of time itself.
        return ticks < DateTimeOffset.MinValue.Ticks || ticks > DateTimeOffset.MaxValue.Ticks
            ? instant.ToUniversalTime()
            : instant.ToOffset(offset);
    }

    /// <summary>The person's day an instant falls on.</summary>
    /// <param name="instant">The instant.</param>
    /// <returns>The day.</returns>
    public DateOnly DayOf(DateTimeOffset instant) => DateOnly.FromDateTime(At(instant).DateTime);

    /// <summary>What the zone is called at an instant: <c>Eastern Standard Time (EST, UTC-05:00)</c>.</summary>
    /// <param name="instant">When.</param>
    /// <returns>Its name, its code where it has one, and its offset; <c>UTC</c> alone for UTC.</returns>
    public string Zone(DateTimeOffset instant)
    {
        if (_zone is not null && _zone.Equals(TimeZoneInfo.Utc))
        {
            return "UTC";
        }

        var (name, code) = _zone is null
            ? (SpanAt(instant).Name, SpanAt(instant).Code)
            : ZoneNames.Of(_zone, instant);
        var offset = At(instant).Offset;

        // A browser set to UTC names it in full, and its code and its offset are the same three letters again.
        if (offset == TimeSpan.Zero && string.Equals(code, "UTC", StringComparison.Ordinal))
        {
            return "UTC";
        }

        var away = "UTC" + (offset < TimeSpan.Zero ? "-" : "+") + offset.ToString("hh\\:mm", CultureInfo.InvariantCulture);

        return name.Length == 0
            ? (code.Length == 0 ? away : $"{code} ({away})")
            : code.Length == 0 || string.Equals(code, name, StringComparison.Ordinal) ? $"{name} ({away})" : $"{name} ({code}, {away})";
    }

    /// <summary>The line that says which zone times are in, for a reader who cannot be assumed to know.</summary>
    /// <param name="instants">The times written. More than one zone name is given where they fall on both sides of a clock change.</param>
    /// <returns>The line.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="instants"/> is null.</exception>
    public string Note(params IEnumerable<DateTimeOffset> instants)
    {
        ArgumentNullException.ThrowIfNull(instants);

        var zones = instants.Order().Select(Zone).Distinct(StringComparer.Ordinal).ToList();

        return zones.Count switch
        {
            0 => $"Times are {Zone(DateTimeOffset.UtcNow)}.",
            1 => $"Times are {zones[0]}.",
            _ => $"Times are {string.Join(", ", zones.SkipLast(1))} and {zones[^1]}, each by its own date."
        };
    }

    private ClockSpan SpanAt(DateTimeOffset instant) => _spans.LastOrDefault(span => span.From <= instant) ?? _spans[0];
}

/// <summary>A stretch of time with one offset from UTC.</summary>
/// <param name="From">When it starts.</param>
/// <param name="Offset">How far from UTC.</param>
/// <param name="Name">What the zone is called then, or nothing.</param>
/// <param name="Code">Its code, such as <c>PST</c>, or nothing.</param>
public sealed record ClockSpan(DateTimeOffset From, TimeSpan Offset, string Name, string Code);
