using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace ClinicQueue.Application.Platform;

/// <summary>A single open day: opens at <see cref="Open"/> and closes at <see cref="Close"/> (clinic-local).</summary>
public sealed record WorkingDay(TimeOnly Open, TimeOnly Close);

/// <summary>Public, PII-free shape of one open day ("HH:mm" strings, clinic-local).</summary>
public sealed record WorkingDayDto(string Open, string Close);

/// <summary>
/// Read-only policy over <c>Clinic.WorkingHoursJson</c>
/// (<c>{"version":1,"days":{"sun":{"open":"09:00","close":"17:00"}}}</c>; a missing day is closed).
/// Null, empty or invalid JSON means "no hours configured": every query allows (backward compatible).
/// All instants/dates are clinic-local; convert from UTC with <c>ClinicClock</c> first.
/// </summary>
public sealed class ClinicWorkingHours
{
    private const int MaxWarnedEntries = 256;
    private static readonly ConcurrentDictionary<string, byte> WarnedInvalid = new();

    private static readonly (string Key, DayOfWeek Day)[] DayKeys =
    [
        ("sun", DayOfWeek.Sunday),
        ("mon", DayOfWeek.Monday),
        ("tue", DayOfWeek.Tuesday),
        ("wed", DayOfWeek.Wednesday),
        ("thu", DayOfWeek.Thursday),
        ("fri", DayOfWeek.Friday),
        ("sat", DayOfWeek.Saturday)
    ];

    private readonly Dictionary<DayOfWeek, WorkingDay> _days;

    private ClinicWorkingHours(Dictionary<DayOfWeek, WorkingDay>? days)
    {
        _days = days ?? [];
        IsConfigured = days is not null;
    }

    public static ClinicWorkingHours Unconfigured { get; } = new(null);

    /// <summary>False when no usable hours are stored; all queries then allow.</summary>
    public bool IsConfigured { get; }

    /// <summary>Open days only (empty when unconfigured).</summary>
    public IReadOnlyDictionary<DayOfWeek, WorkingDay> Days => _days;

    public static ClinicWorkingHours Parse(string? json, ILogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Unconfigured;
        }

        if (TryParseDays(json, out var days))
        {
            return new ClinicWorkingHours(days);
        }

        WarnOnce(json, logger);
        return Unconfigured;
    }

    /// <summary>Open days keyed by "sun".."sat" for API responses; null when no hours are configured.</summary>
    public IReadOnlyDictionary<string, WorkingDayDto>? ToDayMap()
    {
        if (!IsConfigured)
        {
            return null;
        }

        var map = new Dictionary<string, WorkingDayDto>();
        foreach (var (key, dayOfWeek) in DayKeys)
        {
            if (_days.TryGetValue(dayOfWeek, out var day))
            {
                map[key] = new WorkingDayDto(
                    day.Open.ToString("HH:mm", CultureInfo.InvariantCulture),
                    day.Close.ToString("HH:mm", CultureInfo.InvariantCulture));
            }
        }

        return map;
    }

    public bool IsOpenOn(DateOnly localDate) =>
        !IsConfigured || _days.ContainsKey(localDate.DayOfWeek);

    /// <summary>True when the day is open and the time is in [open, close).</summary>
    public bool IsWithinHours(DateTime localDateTime)
    {
        if (!IsConfigured)
        {
            return true;
        }

        if (!_days.TryGetValue(localDateTime.DayOfWeek, out var day))
        {
            return false;
        }

        var time = TimeOnly.FromDateTime(localDateTime);
        return time >= day.Open && time < day.Close;
    }

    /// <summary>True when the day is open but the time is at or after closing (before opening is not "past").</summary>
    public bool IsPastClosing(DateTime localDateTime) =>
        IsConfigured
        && _days.TryGetValue(localDateTime.DayOfWeek, out var day)
        && TimeOnly.FromDateTime(localDateTime) >= day.Close;

    private static bool TryParseDays(string json, out Dictionary<DayOfWeek, WorkingDay> days)
    {
        days = [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("days", out var daysElement)
                || daysElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            foreach (var (key, dayOfWeek) in DayKeys)
            {
                if (!daysElement.TryGetProperty(key, out var entry))
                {
                    continue;
                }

                if (!TryParseDay(entry, out var day))
                {
                    return false;
                }

                days[dayOfWeek] = day;
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParseDay(JsonElement entry, out WorkingDay day)
    {
        day = null!;
        if (entry.ValueKind != JsonValueKind.Object
            || !TryReadTime(entry, "open", out var open)
            || !TryReadTime(entry, "close", out var close)
            || close <= open)
        {
            return false;
        }

        day = new WorkingDay(open, close);
        return true;
    }

    private static bool TryReadTime(JsonElement entry, string name, out TimeOnly time)
    {
        time = default;
        return entry.TryGetProperty(name, out var value)
               && value.ValueKind == JsonValueKind.String
               && TimeOnly.TryParseExact(
                   value.GetString(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
    }

    private static void WarnOnce(string json, ILogger? logger)
    {
        if (logger is null || WarnedInvalid.Count >= MaxWarnedEntries || !WarnedInvalid.TryAdd(json, 0))
        {
            return;
        }

        logger.LogWarning(
            "Clinic WorkingHoursJson is invalid; treating the clinic as having no configured hours.");
    }
}
