using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Parley.Client.Rendering;
using Parley.Configuration;

namespace Parley.Web;

/// <summary>The time where the browser is, as its own cookie says it (specs/060-local-time).</summary>
/// <remarks>
/// <para>
/// The script in <c>Shared/_BrowserClock.cshtml</c> writes the cookie: the offsets of the browser's zone, what the zone is
/// called, and how the browser writes a date. The console could look none of that up: it is built culture-invariant, where
/// .NET on Windows knows no IANA zone and no culture.
/// </para>
/// <para>
/// <b>Untrusted.</b> A cookie on a loopback name is shared by every port, so any local page can write this one. It is
/// bounded, read strictly and refused whole when anything in it is wrong, and it only ever becomes text a page encodes.
/// </para>
/// </remarks>
public static class BrowserClock
{
    /// <summary>The cookie's name, which the script writes.</summary>
    public const string Cookie = "parley.clock";

    // Twelve months in a script of two or three bytes a letter, each byte three characters once encoded, is about 3 KB.
    private const int LongestCookie = 4096;

    // Eight years with two changes each, and room for a zone that changes its mind.
    private const int MostSpans = 40;

    private static readonly JsonSerializerOptions Strict = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 4
    };

    // One person has one or two browsers, so the last cookie read is nearly always this one. One object, replaced whole: two
    // browsers asking at once must never find one's cookie beside the other's clock.
    private static volatile Kept? _last;

    /// <summary>The clock a request's browser says it reads.</summary>
    /// <param name="context">The request.</param>
    /// <returns>The clock, or null when it says none that can be used.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
    public static PersonClock? Of(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Request.Cookies[Cookie] is not { Length: > 0 and <= LongestCookie } cookie)
        {
            return null;
        }

        if (_last is { } last && string.Equals(last.Cookie, cookie, StringComparison.Ordinal))
        {
            return last.Clock;
        }

        var clock = Read(cookie);
        _last = new Kept(cookie, clock);

        return clock;
    }

    private sealed record Kept(string Cookie, PersonClock? Clock);

    /// <summary>Whether a request's browser said its time.</summary>
    /// <param name="context">The request.</param>
    /// <returns>False when the page is written in this machine's time instead, which it must then say.</returns>
    public static bool Known(HttpContext context) => Of(context) is not null;

    /// <summary>Reads a cookie's value.</summary>
    /// <param name="cookie">The value, with its percent-encoding taken off.</param>
    /// <returns>The clock, or null.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cookie"/> is null.</exception>
    public static PersonClock? Read(string cookie)
    {
        ArgumentNullException.ThrowIfNull(cookie);

        Said? said;

        try
        {
            said = StrictJson.Parse(cookie)?.Deserialize<Said>(Strict);
        }
        catch (JsonException)
        {
            return null;
        }

        if (said is not { Version: 1, Spans: { Count: > 0 and <= MostSpans } spans, Names: { Count: > 0 and <= MostSpans } names }
            || said.Patterns is not { Count: 8 } patterns
            || ClockForm.From(new ClockWords(
                patterns[0], patterns[1], patterns[2], patterns[3], patterns[4], patterns[5], patterns[6], patterns[7],
                said.Months, said.ShortMonths, said.Days, said.Morning, said.Afternoon)) is not { } form
            || names.Any(name => name is not { Count: 2 } || !name.All(Plain)))
        {
            return null;
        }

        var read = new List<ClockSpan>(spans.Count);

        foreach (var span in spans)
        {
            // Minutes since 1970, minutes from UTC, and which name. The widest offsets there are run from -12 to +14 hours.
            if (span is not [>= -100_000_000 and <= 100_000_000, >= -14 * 60 and <= 14 * 60, >= 0] || span[2] >= names.Count)
            {
                return null;
            }

            var from = DateTimeOffset.UnixEpoch.AddMinutes(span[0]);

            if (read.Count > 0 && read[^1].From >= from)
            {
                return null;
            }

            var name = names[(int)span[2]];
            read.Add(new ClockSpan(from, TimeSpan.FromMinutes(span[1]), name[0], name[1]));
        }

        return PersonClock.In(read, form);
    }

    // What a zone's name or code is made of, in any script. It stands in a heading of an exported file.
    private static bool Plain(string? text) =>
        text is { Length: <= ClockForm.Longest }
        && text.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '+' or ':' or '.' or '\'' or '&' or '/' or (char)0x2019
            || char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark);

    private sealed record Said(
        [property: JsonPropertyName("v")] int Version,
        [property: JsonPropertyName("t")] IReadOnlyList<IReadOnlyList<long>>? Spans,
        [property: JsonPropertyName("n")] IReadOnlyList<IReadOnlyList<string>>? Names,
        [property: JsonPropertyName("f")] IReadOnlyList<string>? Patterns,
        [property: JsonPropertyName("M")] IReadOnlyList<string>? Months = null,
        [property: JsonPropertyName("m")] IReadOnlyList<string>? ShortMonths = null,
        [property: JsonPropertyName("D")] IReadOnlyList<string>? Days = null,
        [property: JsonPropertyName("a")] string? Morning = null,
        [property: JsonPropertyName("p")] string? Afternoon = null);
}
