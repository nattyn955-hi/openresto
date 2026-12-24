using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenRestoApi.Core.Domain;

/// <summary>
/// Resolves a restaurant's opening hours for a given ISO day (1=Monday … 7=Sunday).
/// Per-day overrides are stored as JSON in <see cref="Restaurant.OpenHoursJson"/>
/// (e.g. {"1":{"open":"12:00","close":"22:00"}}); days without an override fall
/// back to the restaurant-wide OpenTime/CloseTime. OpenDays remains the canonical
/// open/closed toggle per day — hours are only consulted for open days.
/// </summary>
public static class OpeningHours
{
    /// <summary>One opening window inside a service day, with its own online last-seating cutoff.</summary>
    public class ServicePeriod
    {
        [JsonPropertyName("open")]
        public string Open { get; set; } = OpeningHourDefaults.Open;

        [JsonPropertyName("close")]
        public string Close { get; set; } = OpeningHourDefaults.Close;

        [JsonPropertyName("lastBooking")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? LastBooking { get; set; }
    }

    public class DayHours
    {
        [JsonPropertyName("open")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Open { get; set; }

        [JsonPropertyName("close")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Close { get; set; }

        /// <summary>
        /// The latest start a booking may have on this day, as HH:mm inside the day's service
        /// window. Null means bookings run up to <see cref="Close"/>.
        /// </summary>
        [JsonPropertyName("lastBooking")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? LastBooking { get; set; }

        /// <summary>
        /// Split opening windows. Null is the legacy single-window form described by
        /// <see cref="Open"/>, <see cref="Close"/> and <see cref="LastBooking"/>.
        /// </summary>
        [JsonPropertyName("periods")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<ServicePeriod>? Periods { get; set; }
    }

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static (string Open, string Close) GetHoursForDay(Restaurant restaurant, int isoDay)
    {
        List<ServicePeriod> periods = GetPeriodsForDay(restaurant, isoDay);
        return (periods[0].Open, periods[0].Close);
    }

    /// <summary>
    /// The day's opening periods, read from either the legacy pair or the <c>periods</c> form.
    /// The restaurant-wide last-booking value is a fallback for a single-period day only; it has
    /// no unambiguous meaning across several windows.
    /// </summary>
    public static List<ServicePeriod> GetPeriodsForDay(Restaurant restaurant, int isoDay)
    {
        Dictionary<int, DayHours>? overrides = Parse(restaurant.OpenHoursJson);
        if (overrides != null && overrides.TryGetValue(isoDay, out DayHours? hours))
        {
            if (TryReadPeriods(hours, out List<ServicePeriod> stored))
            {
                return ApplyRestaurantLastBooking(restaurant, stored);
            }
        }

        var fallback = new ServicePeriod
        {
            Open = restaurant.OpenTime,
            Close = restaurant.CloseTime,
            LastBooking = IsValidTime(restaurant.LastBookingTime) ? restaurant.LastBookingTime : null
        };
        return [fallback];
    }

    /// <summary>Whether any stored weekday uses more than one opening period.</summary>
    public static bool HasSplitHours(Restaurant restaurant)
        => Parse(restaurant.OpenHoursJson)?.Values.Any(d => d.Periods is { Count: > 1 }) == true;

    private static List<ServicePeriod> ApplyRestaurantLastBooking(Restaurant restaurant, List<ServicePeriod> periods)
    {
        if (periods.Count == 1
            && !IsValidTime(periods[0].LastBooking)
            && IsValidTime(restaurant.LastBookingTime))
        {
            periods[0].LastBooking = restaurant.LastBookingTime;
        }

        return periods;
    }

    private static bool TryReadPeriods(DayHours hours, out List<ServicePeriod> periods)
    {
        if (hours.Periods is { Count: > 0 })
        {
            periods = hours.Periods
                .Where(p => p != null && IsValidTime(p.Open) && IsValidTime(p.Close))
                .Select(p => new ServicePeriod { Open = p.Open, Close = p.Close, LastBooking = p.LastBooking })
                .ToList();
            return periods.Count == hours.Periods.Count;
        }

        if (IsValidTime(hours.Open) && IsValidTime(hours.Close))
        {
            periods = [new ServicePeriod { Open = hours.Open!, Close = hours.Close!, LastBooking = hours.LastBooking }];
            return true;
        }

        periods = [];
        return false;
    }

    /// <summary>
    /// The last booking time for <paramref name="isoDay"/>: the day's own override when it
    /// carries one, otherwise <see cref="Restaurant.LastBookingTime"/>, otherwise null, which
    /// means bookings run up to closing time. Whether the value sits inside the day's window is
    /// <c>ServiceWindowHelper</c>'s question; this only answers which value applies.
    /// </summary>
    /// <seealso>OpeningHoursHelperTests.GetLastBookingForDay_UsesTheDaysOverride</seealso>
    /// <seealso>OpeningHoursHelperTests.GetLastBookingForDay_FallsBackToTheRestaurantWideValue</seealso>
    /// <seealso>OpeningHoursHelperTests.GetLastBookingForDay_IsNullWhenNothingIsSet</seealso>
    public static string? GetLastBookingForDay(Restaurant restaurant, int isoDay)
    {
        List<ServicePeriod> periods = GetPeriodsForDay(restaurant, isoDay);
        return IsValidTime(periods[0].LastBooking) ? periods[0].LastBooking : null;
    }

    public static Dictionary<int, DayHours>? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            var raw = JsonSerializer.Deserialize<Dictionary<string, DayHours>>(json, _jsonOptions);
            if (raw == null)
            {
                return null;
            }

            var result = new Dictionary<int, DayHours>();
            foreach ((string key, DayHours value) in raw)
            {
                if (int.TryParse(key, out int day) && day >= 1 && day <= 7 && value != null)
                {
                    result[day] = value;
                }
            }

            return result.Count > 0 ? result : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static bool IsValidTime(string? time) => TryParseTime(time, out _, out _);

    public static bool TryParseTime(string? time, out int hour, out int minute)
    {
        hour = 0;
        minute = 0;
        if (string.IsNullOrEmpty(time))
        {
            return false;
        }

        string[] parts = time.Split(':');
        if (parts.Length < 2)
        {
            return false;
        }

        return int.TryParse(parts[0], out hour)
            && int.TryParse(parts[1], out minute)
            && hour >= 0 && hour <= 23
            && minute >= 0 && minute <= 59;
    }
}
