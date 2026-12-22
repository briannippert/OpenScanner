using System.Globalization;

namespace OpenScanner.Server;

/// <summary>Local calendar days and the stored timestamps, which are round-trip ("o") UTC strings.</summary>
internal static class LocalDays
{
    /// <summary>When a local day starts, as a stored timestamp.</summary>
    public static string StartUtc(DateOnly day, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        // Midnight by the offsets in force before and after. The day starts at the first of them that falls in it:
        // where the clocks change at midnight, midnight can come twice or not at all.
        var midnight = DateTime.SpecifyKind(day.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
        var starts = new[] { -1, 1 }
            .Select(d => zone.GetUtcOffset(Shift(midnight, TimeSpan.FromDays(d))))
            .Select(offset => Shift(midnight, -offset)).Order().ToList();
        var start = starts.Find(s => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(s, zone)) >= day);
        return (start == default ? starts[^1] : start).ToString("o", CultureInfo.InvariantCulture);
    }

    /// <summary>Adds without leaving the range a <see cref="DateTime"/> can hold.</summary>
    private static DateTime Shift(DateTime utc, TimeSpan by) =>
        new(Math.Clamp(utc.Ticks + by.Ticks, 0, DateTime.MaxValue.Ticks), DateTimeKind.Utc);

    /// <summary>The local day of a stored timestamp, or null if it isn't one.</summary>
    public static DateOnly? Of(string timestamp, TimeZoneInfo? zone = null) =>
        DateTime.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc)
            ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, zone ?? TimeZoneInfo.Local)) : null;
}
