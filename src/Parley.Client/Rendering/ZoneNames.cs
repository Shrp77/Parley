namespace Parley.Client.Rendering;

/// <summary>What a zone this machine knows is called, and its code.</summary>
/// <remarks>
/// .NET has no codes. These are the ones in everyday use for zones whose names Windows gives in English; any other zone
/// is named without one, because a code made from initials is sometimes another zone's (CEST for Central European Standard).
/// Off Windows the name is the code already.
/// </remarks>
internal static class ZoneNames
{
    private static readonly Dictionary<string, (string Name, string Code)> Known = new(StringComparer.Ordinal)
    {
        ["Newfoundland Standard Time"] = ("Newfoundland Standard Time", "NST"),
        ["Newfoundland Daylight Time"] = ("Newfoundland Daylight Time", "NDT"),
        ["Atlantic Standard Time"] = ("Atlantic Standard Time", "AST"),
        ["Atlantic Daylight Time"] = ("Atlantic Daylight Time", "ADT"),
        ["Eastern Standard Time"] = ("Eastern Standard Time", "EST"),
        ["Eastern Daylight Time"] = ("Eastern Daylight Time", "EDT"),
        ["Central Standard Time"] = ("Central Standard Time", "CST"),
        ["Central Daylight Time"] = ("Central Daylight Time", "CDT"),
        ["Mountain Standard Time"] = ("Mountain Standard Time", "MST"),
        ["Mountain Daylight Time"] = ("Mountain Daylight Time", "MDT"),
        ["US Mountain Standard Time"] = ("Mountain Standard Time", "MST"),
        ["Pacific Standard Time"] = ("Pacific Standard Time", "PST"),
        ["Pacific Daylight Time"] = ("Pacific Daylight Time", "PDT"),
        ["Alaskan Standard Time"] = ("Alaska Standard Time", "AKST"),
        ["Alaskan Daylight Time"] = ("Alaska Daylight Time", "AKDT"),
        ["Hawaiian Standard Time"] = ("Hawaii Standard Time", "HST"),
        ["GMT Standard Time"] = ("Greenwich Mean Time", "GMT"),
        ["GMT Daylight Time"] = ("British Summer Time", "BST")
    };

    /// <summary>Names a zone at an instant.</summary>
    /// <param name="zone">The zone.</param>
    /// <param name="instant">When: a zone has another name in summer.</param>
    /// <returns>The name, and the code or nothing.</returns>
    internal static (string Name, string Code) Of(TimeZoneInfo zone, DateTimeOffset instant)
    {
        var name = zone.IsDaylightSavingTime(instant) ? zone.DaylightName : zone.StandardName;

        return Known.TryGetValue(name, out var known) ? known : (name, string.Empty);
    }
}
